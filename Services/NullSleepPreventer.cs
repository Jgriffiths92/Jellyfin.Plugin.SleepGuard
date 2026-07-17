using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.SleepGuard.Services;

/// <summary>
/// No-op sleep preventer used when the host platform is not supported.
/// Logs a warning so the administrator knows sleep prevention is inactive.
/// </summary>
public sealed class NullSleepPreventer : ISleepPreventer
{
    private readonly ILogger<NullSleepPreventer> _logger;
    private bool _warned;

    /// <summary>
    /// Initializes a new instance of the <see cref="NullSleepPreventer"/> class.
    /// </summary>
    public NullSleepPreventer(ILogger<NullSleepPreventer> logger)
    {
        _logger = logger;
    }

    /// <inheritdoc />
    public bool PreventSleep()
    {
        if (!_warned)
        {
            _logger.LogWarning(
                "Sleep Guard: unsupported platform — sleep prevention is inactive.");
            _warned = true;
        }

        return true;
    }

    /// <inheritdoc />
    public bool AllowSleep()
    {
        return true;
    }
}
