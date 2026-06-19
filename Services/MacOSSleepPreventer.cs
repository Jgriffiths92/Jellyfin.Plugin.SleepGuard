using System;
using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.SleepGuard.Services;

/// <summary>
/// macOS implementation of sleep prevention using caffeinate.
/// </summary>
public sealed class MacOSSleepPreventer : ISleepPreventer
{
    private readonly ILogger<MacOSSleepPreventer> _logger;
    private Process? _caffeinate;

    /// <summary>
    /// Initializes a new instance of the <see cref="MacOSSleepPreventer"/> class.
    /// </summary>
    public MacOSSleepPreventer(ILogger<MacOSSleepPreventer> logger)
    {
        _logger = logger;
    }

    /// <inheritdoc />
    public bool PreventSleep()
    {
        if (_caffeinate is not null && !_caffeinate.HasExited)
        {
            return true;
        }

        try
        {
            _caffeinate = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "/usr/bin/caffeinate",
                    Arguments = "-dimsu",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                }
            };

            _caffeinate.Start();
            _logger.LogInformation("Successfully prevented sleep on macOS using caffeinate.");
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to prevent sleep on macOS.");
            _caffeinate = null;
            return false;
        }
    }

    /// <inheritdoc />
    public bool AllowSleep()
    {
        if (_caffeinate is null)
        {
            return true;
        }

        try
        {
            if (!_caffeinate.HasExited)
            {
                _caffeinate.Kill();
                _caffeinate.WaitForExit(5000);
            }

            _caffeinate.Dispose();
            _caffeinate = null;
            _logger.LogInformation("Sleep permission restored on macOS.");
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to restore sleep permission on macOS.");
            return false;
        }
    }
}
