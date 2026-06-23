using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.SleepGuard.Controllers;
using MediaBrowser.Controller.Session;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.SleepGuard.Services;

/// <summary>
/// Prevents the host machine from sleeping while active playback is in progress.
/// </summary>
public sealed class SleepGuardHostedService : IHostedService, IDisposable
{
    private readonly ILogger<SleepGuardHostedService> _logger;
    private readonly ISessionManager _sessionManager;
    private readonly ISleepPreventer _sleepPreventer;
    private readonly Timer _timer;
    private bool _preventingSleep;
    private bool _isRunning;
    private int _lastPlaybackCandidateCount;
    private DateTime _lastActivityTime = DateTime.MinValue;
    private DateTime _lastStatusChangeTime = DateTime.MinValue;
    private DateTime _playbackStoppedAt = DateTime.MinValue;
    private readonly List<ActivityEntry> _activityLog = new(100);
    private readonly object _activityLock = new();
    private readonly Dictionary<string, SessionPlaybackState> _sessionPlaybackStates = new();

    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PlaybackActivityWindow = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Initializes a new instance of the <see cref="SleepGuardHostedService"/> class.
    /// </summary>
    public SleepGuardHostedService(
        ILogger<SleepGuardHostedService> logger,
        ISessionManager sessionManager,
        ISleepPreventer sleepPreventer)
    {
        _logger = logger;
        _sessionManager = sessionManager;
        _sleepPreventer = sleepPreventer;
        _timer = new Timer(OnTimer, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>
    /// Gets a value indicating whether the service is currently running.
    /// </summary>
    public bool IsRunning => _isRunning;

    /// <summary>
    /// Gets the last activity time.
    /// </summary>
    public DateTime LastActivityTime => _lastActivityTime;

    /// <summary>
    /// Gets the last status change time.
    /// </summary>
    public DateTime LastStatusChangeTime => _lastStatusChangeTime;

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var configuration = Plugin.Instance?.Configuration;
        if (configuration is null || !configuration.Enabled || !configuration.PreventSleepDuringPlayback)
        {
            _logger.LogInformation("Sleep Guard is disabled in configuration.");
            AddActivityLog("Sleep Guard is disabled in configuration.", "Info");
            return Task.CompletedTask;
        }

        _isRunning = true;
        _lastActivityTime = DateTime.UtcNow;
        _lastStatusChangeTime = DateTime.UtcNow;
        _playbackStoppedAt = DateTime.MinValue;
        _logger.LogInformation("Sleep Guard started and checking active playback every {Seconds}s.", RefreshInterval.TotalSeconds);
        AddActivityLog("Sleep Guard started.", "Info");
        _timer.Change(TimeSpan.Zero, RefreshInterval);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        _isRunning = false;
        _playbackStoppedAt = DateTime.MinValue;
        _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        SetSleepState(shouldPreventSleep: false);
        AddActivityLog("Sleep Guard stopped.", "Info");
        return Task.CompletedTask;
    }

    private void OnTimer(object? state)
    {
        try
        {
            var configuration = Plugin.Instance?.Configuration;
            if (configuration is null || !configuration.Enabled || !configuration.PreventSleepDuringPlayback)
            {
                _logger.LogInformation(
                    "SleepGuard tick: disabled or misconfigured (configExists={ConfigExists}, enabled={Enabled}, preventDuringPlayback={PreventDuringPlayback}).",
                    configuration is not null,
                    configuration?.Enabled,
                    configuration?.PreventSleepDuringPlayback);
                SetSleepState(shouldPreventSleep: false);
                return;
            }

            var active = HasActivePlayback();
            _logger.LogInformation(
                "SleepGuard tick: active={Active}, candidates={CandidateCount}, preventingSleep={PreventingSleep}, trackedSessions={TrackedSessions}, idleTimeBeforeSleepMinutes={IdleMinutes}",
                active,
                _lastPlaybackCandidateCount,
                _preventingSleep,
                _sessionPlaybackStates.Count,
                configuration.IdleTimeBeforeSleep);

            if (active)
            {
                _playbackStoppedAt = DateTime.MinValue;
                if (!_preventingSleep)
                {
                    // Transitioning to active — log the state change.
                    SetSleepState(shouldPreventSleep: true);
                }
                else
                {
                    // Already preventing sleep — renew the OS-level request every tick.
                    // Required because SetThreadExecutionState without ES_CONTINUOUS only
                    // resets the idle timer once; we must keep calling it periodically.
                    var renewed = _sleepPreventer.PreventSleep();
                    _logger.LogInformation("SleepGuard tick: renewed sleep prevention request (success={Success}).", renewed);
                }
                return;
            }

            if (!_preventingSleep)
            {
                _logger.LogInformation("SleepGuard tick: no active playback and sleep prevention already disabled.");
                _playbackStoppedAt = DateTime.MinValue;
                return;
            }

            if (configuration is null)
            {
                SetSleepState(shouldPreventSleep: false);
                return;
            }

            if (configuration.IdleTimeBeforeSleep <= 0)
            {
                _logger.LogInformation("SleepGuard tick: no active playback and no idle delay configured, releasing sleep immediately.");
                _playbackStoppedAt = DateTime.MinValue;
                SetSleepState(shouldPreventSleep: false);
                return;
            }

            if (_lastPlaybackCandidateCount == 0)
            {
                _logger.LogInformation("SleepGuard tick: no playback candidates remain (stopped/paused), releasing sleep immediately.");
                _playbackStoppedAt = DateTime.MinValue;
                SetSleepState(shouldPreventSleep: false);
                return;
            }

            _playbackStoppedAt = _playbackStoppedAt == DateTime.MinValue
                ? DateTime.UtcNow
                : _playbackStoppedAt;

            var idleDelay = TimeSpan.FromMinutes(configuration.IdleTimeBeforeSleep);
            var elapsed = DateTime.UtcNow - _playbackStoppedAt;
            var remaining = idleDelay - elapsed;
            _logger.LogInformation(
                "SleepGuard tick: waiting for idle delay before releasing sleep (elapsed={ElapsedSeconds}s, remaining={RemainingSeconds}s).",
                Math.Max(0, (int)elapsed.TotalSeconds),
                Math.Max(0, (int)remaining.TotalSeconds));

            if (DateTime.UtcNow - _playbackStoppedAt >= idleDelay)
            {
                _playbackStoppedAt = DateTime.MinValue;
                SetSleepState(shouldPreventSleep: false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to refresh Sleep Guard playback state.");
        }
    }

    private bool HasActivePlayback()
    {
        var now = DateTime.UtcNow;
        var playbackCandidateCount = 0;

        foreach (var session in _sessionManager.Sessions)
        {
            if (session is null)
            {
                continue;
            }

            var sessionKey = GetSessionKey(session);
            var sessionName = GetSessionName(session);

            if (!IsPlaybackCandidate(session))
            {
                _logger.LogInformation(
                    "SleepGuard session: key={SessionKey}, name={SessionName}, activeCandidate=false (NowPlayingItem missing or paused={Paused}).",
                    sessionKey,
                    sessionName,
                    session.PlayState?.IsPaused);
                _sessionPlaybackStates.Remove(sessionKey);
                continue;
            }

            playbackCandidateCount++;

            var currentPositionTicks = session.PlayState?.PositionTicks;

            if (!_sessionPlaybackStates.TryGetValue(sessionKey, out var playbackState))
            {
                playbackState = new SessionPlaybackState
                {
                    LastPositionTicks = currentPositionTicks,
                    LastMovementUtc = now,
                    LastSeenUtc = now
                };
                _sessionPlaybackStates[sessionKey] = playbackState;
                _logger.LogInformation(
                    "SleepGuard session: key={SessionKey}, name={SessionName}, new candidate detected (positionTicks={PositionTicks}), treating as active.",
                    sessionKey,
                    sessionName,
                    currentPositionTicks);
                return true;
            }

            var hadMovement = false;
            if (currentPositionTicks.HasValue &&
                playbackState.LastPositionTicks.HasValue &&
                currentPositionTicks.Value > playbackState.LastPositionTicks.Value)
            {
                playbackState.LastMovementUtc = now;
                hadMovement = true;
            }

            playbackState.LastPositionTicks = currentPositionTicks;
            playbackState.LastSeenUtc = now;
            _sessionPlaybackStates[sessionKey] = playbackState;

            var secondsSinceMovement = (int)(now - playbackState.LastMovementUtc).TotalSeconds;
            _logger.LogInformation(
                "SleepGuard session: key={SessionKey}, name={SessionName}, paused={Paused}, positionTicks={PositionTicks}, movementDetected={MovementDetected}, secondsSinceMovement={SecondsSinceMovement}",
                sessionKey,
                sessionName,
                session.PlayState?.IsPaused,
                currentPositionTicks,
                hadMovement,
                Math.Max(0, secondsSinceMovement));

            if (now - playbackState.LastMovementUtc <= PlaybackActivityWindow)
            {
                _lastPlaybackCandidateCount = playbackCandidateCount;
                _logger.LogInformation(
                    "SleepGuard session: key={SessionKey}, name={SessionName} is active (within movement window of {WindowSeconds}s).",
                    sessionKey,
                    sessionName,
                    (int)PlaybackActivityWindow.TotalSeconds);
                return true;
            }

            _logger.LogInformation(
                "SleepGuard session: key={SessionKey}, name={SessionName} considered inactive (movement window exceeded).",
                sessionKey,
                sessionName);
        }

        // Drop stale sessions that are no longer reporting.
        var staleKeys = _sessionPlaybackStates
            .Where(x => now - x.Value.LastSeenUtc > TimeSpan.FromMinutes(1))
            .Select(x => x.Key)
            .ToList();

        foreach (var staleKey in staleKeys)
        {
            _logger.LogInformation("SleepGuard session: removing stale session state key={SessionKey}.", staleKey);
            _sessionPlaybackStates.Remove(staleKey);
        }

        _lastPlaybackCandidateCount = playbackCandidateCount;

        return false;
    }

    private static string GetSessionName(SessionInfo session)
    {
        if (!string.IsNullOrEmpty(session.DeviceName))
        {
            return session.DeviceName;
        }

        if (!string.IsNullOrEmpty(session.Client))
        {
            return session.Client;
        }

        if (!string.IsNullOrEmpty(session.Id))
        {
            return session.Id;
        }

        return "UnknownSession";
    }

    private static bool IsPlaybackCandidate(SessionInfo session)
    {
        if (session.NowPlayingItem is null)
        {
            return false;
        }

        if (session.PlayState is null || session.PlayState.IsPaused)
        {
            return false;
        }

        return true;
    }

    private static string GetSessionKey(SessionInfo session)
    {
        if (!string.IsNullOrEmpty(session.Id))
        {
            return session.Id;
        }

        if (!string.IsNullOrEmpty(session.DeviceId))
        {
            return session.DeviceId;
        }

        if (!string.IsNullOrEmpty(session.Client))
        {
            return session.Client;
        }

        return session.GetHashCode().ToString();
    }

    private struct SessionPlaybackState
    {
        public long? LastPositionTicks { get; set; }

        public DateTime LastMovementUtc { get; set; }

        public DateTime LastSeenUtc { get; set; }
    }

    private void SetSleepState(bool shouldPreventSleep)
    {
        if (shouldPreventSleep == _preventingSleep)
        {
            return;
        }

        var success = shouldPreventSleep
            ? _sleepPreventer.PreventSleep()
            : _sleepPreventer.AllowSleep();

        if (success)
        {
            _preventingSleep = shouldPreventSleep;
            _lastStatusChangeTime = DateTime.UtcNow;
            var message = shouldPreventSleep
                ? "Preventing system sleep while playback is active."
                : "Playback ended; allowing system sleep again.";
            _logger.LogInformation(message);
            AddActivityLog(message, "Info");
        }
        else
        {
            _logger.LogWarning("Failed to update system sleep prevention state.");
            AddActivityLog("Failed to update system sleep prevention state.", "Warning");
        }
    }

    /// <summary>
    /// Gets recent activity log entries.
    /// </summary>
    /// <param name="limit">Maximum number of entries to return.</param>
    /// <returns>List of recent activity entries.</returns>
    public List<ActivityEntry> GetRecentActivities(int limit = 50)
    {
        lock (_activityLock)
        {
            return _activityLog.TakeLast(limit).ToList();
        }
    }

    /// <summary>
    /// Adds an entry to the activity log.
    /// </summary>
    private void AddActivityLog(string message, string type = "Info")
    {
        _lastActivityTime = DateTime.UtcNow;
        lock (_activityLock)
        {
            _activityLog.Add(new ActivityEntry
            {
                Timestamp = DateTime.UtcNow,
                Message = message,
                Type = type
            });

            // Keep log size manageable (max 100 entries)
            if (_activityLog.Count > 100)
            {
                _activityLog.RemoveRange(0, _activityLog.Count - 100);
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _timer.Dispose();
    }
}
