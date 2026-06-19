namespace Jellyfin.Plugin.SleepGuard.Services;

/// <summary>
/// Abstraction for platform-specific sleep prevention mechanisms.
/// </summary>
public interface ISleepPreventer
{
    /// <summary>
    /// Prevent the system from sleeping.
    /// </summary>
    /// <returns>True if successful; false otherwise.</returns>
    bool PreventSleep();

    /// <summary>
    /// Allow the system to sleep normally.
    /// </summary>
    /// <returns>True if successful; false otherwise.</returns>
    bool AllowSleep();
}
