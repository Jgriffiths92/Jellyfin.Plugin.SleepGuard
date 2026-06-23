using System;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.SleepGuard.Services;

/// <summary>
/// Windows implementation of sleep prevention using kernel32.dll.
/// </summary>
public sealed class WindowsSleepPreventer : ISleepPreventer
{
    private readonly ILogger<WindowsSleepPreventer> _logger;
    private bool _isPreventingSleep;

    /// <summary>
    /// Initializes a new instance of the <see cref="WindowsSleepPreventer"/> class.
    /// </summary>
    public WindowsSleepPreventer(ILogger<WindowsSleepPreventer> logger)
    {
        _logger = logger;
    }

    /// <inheritdoc />
    public bool PreventSleep()
    {
        // ES_CONTINUOUS is intentionally omitted. Without it, SetThreadExecutionState
        // resets the system idle timer once per call rather than holding a persistent
        // OS-level lock. This avoids the thread-affinity problem where ES_CONTINUOUS
        // can only be cleared on the exact same thread that set it — which is not
        // guaranteed with thread-pool timers. The hosted service calls this every 5 s
        // during active playback, which is sufficient to keep the idle timer from
        // expiring.
        var result = SetThreadExecutionState(ExecutionState.SystemRequired);

        var success = result != 0;

        if (success)
        {
            if (!_isPreventingSleep)
            {
                _logger.LogInformation("Windows sleep prevention enabled.");
                _isPreventingSleep = true;
            }
        }
        else
        {
            _logger.LogWarning(
                "Failed to prevent sleep on Windows. Win32 Error: {Error}",
                Marshal.GetLastWin32Error());
        }

        return success;
    }

    /// <inheritdoc />
    public bool AllowSleep()
    {
        // Without ES_CONTINUOUS, we simply stop calling PreventSleep and the
        // system idle timer expires naturally. No explicit API call is required.
        if (_isPreventingSleep)
        {
            _logger.LogInformation("Windows sleep prevention disabled.");
            _isPreventingSleep = false;
        }

        return true;
    }

    [Flags]
    private enum ExecutionState : uint
    {
        SystemRequired = 0x00000001,
        DisplayRequired = 0x00000002,
        Continuous = 0x80000000
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern ExecutionState SetThreadExecutionState(
        ExecutionState esFlags);
}