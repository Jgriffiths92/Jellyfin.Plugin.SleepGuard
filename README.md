# Jellyfin Plugin: Sleep Guard

Sleep Guard prevents the Jellyfin host machine from entering sleep while media playback is active.

It monitors active sessions on a short interval and toggles OS-level sleep prevention based on playback state.

## Features

- Prevents host sleep during active playback
- Optional idle cooldown after playback ends (`IdleTimeBeforeSleep`)
- Separate toggles for remote and local stream behavior (currently exposed in config)
- Minimum playback duration threshold (`MinimumPlaybackDuration`)
- Built-in admin API for status, updates, activity logs, and config diagnostics
- Web configuration page embedded in the plugin

## Compatibility

- Jellyfin target ABI: `10.11.10.0`
- Jellyfin package references: `10.11.3`
- .NET target framework: `net9.0`

## Installation

1. Build the plugin.
2. Copy the output files to your Jellyfin plugins directory under a folder named `SleepGuard` (or similar).
3. Restart Jellyfin.
4. Open Dashboard > Plugins > Sleep Guard and configure options.

Typical plugin artifacts:

- `Jellyfin.Plugin.SleepGuard.dll`
- `plugin.json`

## Build (Development)

```powershell
dotnet restore
dotnet build -c Release
```

Output is generated under:

- `bin/Release/net9.0/`

## Configuration

The plugin persists settings to:

- `Jellyfin.Plugin.SleepGuard.xml`

Current settings:

- `Enabled` (default: `true`)
- `PreventSleepDuringPlayback` (default: `true`)
- `IdleTimeBeforeSleep` minutes (default: `0`)
- `PreventSleepForRemoteStreams` (default: `true`)
- `PreventSleepForLocalStreams` (default: `true`)
- `EnableNotifications` (default: `false`)
- `MinimumPlaybackDuration` seconds (default: `10`)

## How It Works

- A hosted service runs every 5 seconds.
- It inspects Jellyfin sessions for active, non-paused playback.
- If active playback is found, it requests OS sleep prevention.
- If playback stops, it either:
  - allows sleep immediately, or
  - waits for `IdleTimeBeforeSleep` minutes before allowing sleep.

## Admin API Endpoints

All endpoints are under `/SleepGuard` and require elevated/admin access.

- `GET /SleepGuard/status`
  - Returns plugin status and current effective settings.
- `POST /SleepGuard/configure`
  - Updates plugin configuration.
- `GET /SleepGuard/activity-log?limit=50`
  - Returns recent activity events.
- `GET /SleepGuard/debug/config`
  - Returns configuration persistence diagnostics (file path, file contents, in-memory config).

## Troubleshooting

If settings appear to revert:

1. Save settings from the plugin page.
2. Call `GET /SleepGuard/debug/config`.
3. Confirm:
   - `ConfigurationFileName` is `Jellyfin.Plugin.SleepGuard.xml`
   - `FileExists` is `true`
   - `InMemoryConfiguration` and `FileContents` match expected values.

If sleep prevention is not triggering:

1. Verify `Enabled = true` and `PreventSleepDuringPlayback = true`.
2. Check `GET /SleepGuard/status` for `IsRunning` and recent timestamps.
3. Check `GET /SleepGuard/activity-log` for state changes or warnings.

## Project Structure

- `Plugin.cs`: plugin metadata, configuration filename, and config page registration
- `Configuration/PluginConfiguration.cs`: persisted plugin settings
- `Services/SleepGuardHostedService.cs`: playback polling and sleep state logic
- `Services/*SleepPreventer.cs`: platform-specific sleep prevention behavior
- `Controllers/SleepGuardConfigurationController.cs`: admin API endpoints
- `Web/configurationpage.html`: Jellyfin dashboard plugin page
- `plugin.json`: Jellyfin plugin manifest

## License

No license file is currently included. Add a `LICENSE` file if you plan to distribute publicly.
