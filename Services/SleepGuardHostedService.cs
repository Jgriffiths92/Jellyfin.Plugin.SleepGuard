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

    // All mutable state is accessed only inside _tickLock so timer ticks
    // cannot race against each other even when the thread-pool reassigns threads.
    private readonly object _tickLock = new();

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
        // Always start the timer so that runtime config changes (enable/disable)
        // are picked up on the next tick without requiring a Jellyfin restart.
        lock (_tickLock)
        {
            _isRunning = true;
            _lastActivityTime = DateTime.UtcNow;
            _lastStatusChangeTime = DateTime.UtcNow;
            _playbackStoppedAt = DateTime.MinValue;
        }

        _logger.LogInformation(
            "Sleep Guard starting — polling every {Seconds}s.",
            RefreshInterval.TotalSeconds);

        AddActivityLog("Sleep Guard started.", "Info");
        _timer.Change(TimeSpan.Zero, RefreshInterval);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

        lock (_tickLock)
        {
            _isRunning = false;
            _playbackStoppedAt = DateTime.MinValue;
            SetSleepStateCore(shouldPreventSleep: false);
        }

        AddActivityLog("Sleep Guard stopped.", "Info");
        return Task.CompletedTask;
    }

    private void OnTimer(object? state)
    {
        // Skip this tick if a previous one is still running rather than piling up.
        if (!Monitor.TryEnter(_tickLock))
        {
            _logger.LogDebug("SleepGuard tick skipped — previous tick still running.");
            return;
        }

        try
        {
            RunTick();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "SleepGuard tick threw an unhandled exception.");
        }
        finally
        {
            Monitor.Exit(_tickLock);
        }
    }

    private void RunTick()
    {
        var configuration = Plugin.Instance?.Configuration;

        if (configuration is null || !configuration.Enabled || !configuration.PreventSleepDuringPlayback)
        {
            _logger.LogDebug(
                "SleepGuard tick: plugin disabled (configExists={Exists}, enabled={Enabled}, preventDuringPlayback={Prevent}).",
                configuration is not null,
                configuration?.Enabled,
                configuration?.PreventSleepDuringPlayback);

            SetSleepStateCore(shouldPreventSleep: false);
            return;
        }

        var active = HasActivePlayback();

        _logger.LogDebug(
            "SleepGuard tick: active={Active}, candidates={Candidates}, preventingSleep={Preventing}, trackedSessions={Tracked}, idleMinutes={Idle}",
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
                SetSleepStateCore(shouldPreventSleep: true);
            }
            else
            {
                // Renew the OS idle-timer reset on every tick while playing.
                var ok = _sleepPreventer.PreventSleep();
                _logger.LogDebug("SleepGuard tick: renewed sleep prevention (success={Ok}).", ok);
            }

            return;
        }

        // No active playback. Decide whether to release sleep now or wait for idle delay.
        if (!_preventingSleep)
        {
            _playbackStoppedAt = DateTime.MinValue;
            _logger.LogDebug("SleepGuard tick: no active playback, sleep already released.");
            return;
        }

        // If there are no playback candidates at all (user stopped/paused), release immediately
        // regardless of the idle-delay setting — idle delay is only for buffering/stall scenarios.
        if (_lastPlaybackCandidateCount == 0)
        {
            _logger.LogInformation("SleepGuard: no playback candidates — releasing sleep immediately.");
            _playbackStoppedAt = DateTime.MinValue;
            SetSleepStateCore(shouldPreventSleep: false);
            return;
        }

        // Candidates exist but position is stalled — honour idle delay.
        if (configuration.IdleTimeBeforeSleep <= 0)
        {
            _logger.LogInformation("SleepGuard: stalled session with no idle delay — releasing sleep.");
            _playbackStoppedAt = DateTime.MinValue;
            SetSleepStateCore(shouldPreventSleep: false);
            return;
        }

        if (_playbackStoppedAt == DateTime.MinValue)
        {
            _playbackStoppedAt = DateTime.UtcNow;
        }

        var idleDelay = TimeSpan.FromMinutes(configuration.IdleTimeBeforeSleep);
        var elapsed = DateTime.UtcNow - _playbackStoppedAt;

        _logger.LogDebug(
            "SleepGuard tick: idle delay countdown — elapsed={Elapsed}s, remaining={Remaining}s.",
            (int)elapsed.TotalSeconds,
            Math.Max(0, (int)(idleDelay - elapsed).TotalSeconds));

        if (elapsed >= idleDelay)
        {
            _playbackStoppedAt = DateTime.MinValue;
            SetSleepStateCore(shouldPreventSleep: false);
        }
    }

    private bool HasActivePlayback()
    {
        var now = DateTime.UtcNow;
        var candidateCount = 0;
        var anyActive = false;

        // Track which keys we saw this tick so we can purge vanished sessions.
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);

        foreach (var session in _sessionManager.Sessions)
        {
            if (session is null)
            {
                continue;
            }

            var key = GetSessionKey(session);
            var name = GetSessionName(session);
            seenKeys.Add(key);

            if (!IsPlaybackCandidate(session))
            {
                _logger.LogDebug(
                    "SleepGuard [{Name}]: not a candidate (hasItem={HasItem}, paused={Paused}).",
                    name,
                    session.NowPlayingItem is not null,
                    session.PlayState?.IsPaused);

                _sessionPlaybackStates.Remove(key);
                continue;
            }

            candidateCount++;

            // Direct play / direct stream: the server does not track PositionTicks because
            // the client pulls bytes independently. Treat the session as active for as long
            // as it remains a playback candidate (has NowPlayingItem and is not paused).
            var playMethod = session.PlayState?.PlayMethod;
            var isDirectPlayback = playMethod == MediaBrowser.Model.Session.PlayMethod.DirectPlay
                || playMethod == MediaBrowser.Model.Session.PlayMethod.DirectStream;

            if (isDirectPlayback)
            {
                _logger.LogDebug(
                    "SleepGuard [{Name}]: direct playback (method={Method}) — marking active without ticks check.",
                    name, playMethod);

                // Keep state in sync so we don't lose track if method changes mid-session.
                _sessionPlaybackStates[key] = new SessionPlaybackState
                {
                    LastPositionTicks = session.PlayState?.PositionTicks,
                    LastMovementUtc = now,
                    LastSeenUtc = now
                };

                anyActive = true;
                continue;
            }

            var currentTicks = session.PlayState?.PositionTicks;

            if (!_sessionPlaybackStates.TryGetValue(key, out var st))
            {
                // First time we see this session — treat it as active immediately.
                _sessionPlaybackStates[key] = new SessionPlaybackState
                {
                    LastPositionTicks = currentTicks,
                    LastMovementUtc = now,
                    LastSeenUtc = now
                };

                _logger.LogDebug("SleepGuard [{Name}]: new candidate at ticks={Ticks}.", name, currentTicks);
                anyActive = true;
                continue;
            }

            // Check whether position has advanced since the last tick.
            var moved = currentTicks.HasValue
                && st.LastPositionTicks.HasValue
                && currentTicks.Value > st.LastPositionTicks.Value;

            if (moved)
            {
                st.LastMovementUtc = now;
            }

            st.LastPositionTicks = currentTicks;
            st.LastSeenUtc = now;
            _sessionPlaybackStates[key] = st;

            var secsSinceMove = (int)(now - st.LastMovementUtc).TotalSeconds;
            var withinWindow = now - st.LastMovementUtc <= PlaybackActivityWindow;

            _logger.LogDebug(
                "SleepGuard [{Name}]: ticks={Ticks}, moved={Moved}, secsSinceMove={Secs}, withinWindow={Window}",
                name, currentTicks, moved, secsSinceMove, withinWindow);

            if (withinWindow)
            {
                anyActive = true;
            }
        }

        // Purge sessions that have vanished from the session list entirely.
        var purged = _sessionPlaybackStates.Keys
            .Where(k => !seenKeys.Contains(k))
            .ToList();

        foreach (var k in purged)
        {
            _logger.LogDebug("SleepGuard: purging vanished session key={Key}.", k);
            _sessionPlaybackStates.Remove(k);
        }

        _lastPlaybackCandidateCount = candidateCount;
        return anyActive;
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
        if (session.PlayState is null || session.PlayState.IsPaused)
        {
            return false;
        }

        // Explicitly check for direct playback—even without other media signals,
        // treat as a candidate. This ensures direct streams are never filtered out.
        var playMethod = session.PlayState.PlayMethod;
        var isDirectPlayback = playMethod == MediaBrowser.Model.Session.PlayMethod.DirectPlay
            || playMethod == MediaBrowser.Model.Session.PlayMethod.DirectStream;

        if (isDirectPlayback)
        {
            return true;
        }

        // NowPlayingItem can be null for Chromecast/SyncPlay while playback is active.
        // Check PlayState signals directly: if any media-source indicator is present,
        // treat as active playback candidate.
        var hasNowPlayingItem = session.NowPlayingItem is not null;
        var hasMediaSourceId = !string.IsNullOrEmpty(session.PlayState.MediaSourceId);
        var hasLiveStreamId = !string.IsNullOrEmpty(session.PlayState.LiveStreamId);
        var hasPlaylistItem = !string.IsNullOrEmpty(session.PlaylistItemId);
        var hasPositionTicks = session.PlayState.PositionTicks.HasValue;

        return hasNowPlayingItem || hasMediaSourceId || hasLiveStreamId || hasPlaylistItem || hasPositionTicks;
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

    private void SetSleepStateCore(bool shouldPreventSleep)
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
                ? "Sleep Guard: preventing system sleep — playback active."
                : "Sleep Guard: allowing system sleep — playback ended.";
            _logger.LogInformation(message);
            AddActivityLog(message, "Info");
        }
        else
        {
            _logger.LogWarning("Sleep Guard: failed to update system sleep prevention state.");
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
