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
    private DateTime _lastActivityTime = DateTime.MinValue;
    private DateTime _lastStatusChangeTime = DateTime.MinValue;
    private DateTime _playbackStoppedAt = DateTime.MinValue;
    private readonly List<ActivityEntry> _activityLog = new(100);
    private readonly object _activityLock = new();

    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(5);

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
                SetSleepState(shouldPreventSleep: false);
                return;
            }

            var active = HasActivePlayback();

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
                    _sleepPreventer.PreventSleep();
                }
                return;
            }

            if (!_preventingSleep)
            {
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
                _playbackStoppedAt = DateTime.MinValue;
                SetSleepState(shouldPreventSleep: false);
                return;
            }

            _playbackStoppedAt = _playbackStoppedAt == DateTime.MinValue
                ? DateTime.UtcNow
                : _playbackStoppedAt;

            var idleDelay = TimeSpan.FromMinutes(configuration.IdleTimeBeforeSleep);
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
        foreach (var session in _sessionManager.Sessions)
        {
            if (session is null)
            {
                continue;
            }

            if (IsPlayingSession(session))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsPlayingSession(SessionInfo session)
    {
        // NowPlayingItem being null is the most reliable signal that nothing is
        // actively playing. Fields like PositionTicks, MediaSourceId, NowPlayingQueue
        // and PlaylistItemId can all remain populated after playback stops, so we
        // intentionally ignore them here.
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
