using System;
using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.SleepGuard.Services;

/// <summary>
/// Linux implementation of sleep prevention using systemd-inhibit or D-Bus.
/// </summary>
public sealed class LinuxSleepPreventer : ISleepPreventer
{
    private readonly ILogger<LinuxSleepPreventer> _logger;
    private int? _inhibitLock;

    /// <summary>
    /// Initializes a new instance of the <see cref="LinuxSleepPreventer"/> class.
    /// </summary>
    public LinuxSleepPreventer(ILogger<LinuxSleepPreventer> logger)
    {
        _logger = logger;
    }

    /// <inheritdoc />
    public bool PreventSleep()
    {
        if (_inhibitLock.HasValue)
        {
            return true;
        }

        // Try using systemd-inhibit via D-Bus
        try
        {
            var result = ExecuteCommand(
                "dbus-send",
                "--print-reply --system /org/freedesktop/login1 org.freedesktop.login1.Manager.Inhibit string:'sleep' string:'Jellyfin Sleep Guard' string:'reason to block sleep' string:'block'");

            if (!string.IsNullOrEmpty(result) && result.Contains("object path"))
            {
                // Successfully acquired inhibit lock
                _logger.LogInformation("Successfully prevented sleep on Linux via D-Bus.");
                _inhibitLock = 1;
                return true;
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "D-Bus method failed, trying alternative approach.");
        }

        // Try using systemd-inhibit command directly
        try
        {
            var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "systemd-inhibit",
                    Arguments = "--what=sleep --why='Jellyfin playback active' --mode=block /bin/sleep infinity",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                }
            };

            process.Start();
            _inhibitLock = process.Id;
            _logger.LogInformation("Successfully prevented sleep on Linux via systemd-inhibit.");
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not prevent sleep on Linux.");
        }

        return false;
    }

    /// <inheritdoc />
    public bool AllowSleep()
    {
        if (!_inhibitLock.HasValue)
        {
            return true;
        }

        try
        {
            if (_inhibitLock > 1)
            {
                // Kill the systemd-inhibit process
                try
                {
                    var process = Process.GetProcessById(_inhibitLock.Value);
                    process.Kill();
                    process.WaitForExit(5000);
                }
                catch (ArgumentException)
                {
                    // Process already exited
                }
            }

            _inhibitLock = null;
            _logger.LogInformation("Sleep permission restored on Linux.");
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to restore sleep permission on Linux.");
            return false;
        }
    }

    private static string ExecuteCommand(string command, string arguments)
    {
        var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = command,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            }
        };

        process.Start();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return output;
    }
}
