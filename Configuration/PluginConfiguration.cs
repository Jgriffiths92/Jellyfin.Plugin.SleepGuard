using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.SleepGuard.Configuration;

/// <summary>
/// Plugin configuration.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>
    /// Gets or sets a value indicating whether the plugin is enabled.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether playback should keep the host awake.
    /// </summary>
    public bool PreventSleepDuringPlayback { get; set; } = true;

    /// <summary>
    /// Gets or sets the idle time (in minutes) before allowing system sleep after playback stops.
    /// Default: 0 (immediate)
    /// </summary>
    public int IdleTimeBeforeSleep { get; set; } = 0;

    /// <summary>
    /// Gets or sets a value indicating whether to prevent sleep for remote streams.
    /// Default: true
    /// </summary>
    public bool PreventSleepForRemoteStreams { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether to prevent sleep for local streams.
    /// Default: true
    /// </summary>
    public bool PreventSleepForLocalStreams { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether to show notifications when sleep prevention is active.
    /// Default: false
    /// </summary>
    public bool EnableNotifications { get; set; } = false;

    /// <summary>
    /// Gets or sets the minimum playback duration (in seconds) before preventing sleep.
    /// Default: 10 (don't prevent sleep for very short playback)
    /// </summary>
    public int MinimumPlaybackDuration { get; set; } = 10;
}
