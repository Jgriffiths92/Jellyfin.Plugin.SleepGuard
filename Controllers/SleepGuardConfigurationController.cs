using System;
using System.Collections.Generic;
using System.IO;
using Jellyfin.Plugin.SleepGuard.Configuration;
using Jellyfin.Plugin.SleepGuard.Services;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.SleepGuard.Controllers
{
    /// <summary>
    /// API Controller for Sleep Guard plugin configuration and status
    /// </summary>
    [ApiController]
    [Route("SleepGuard")]
    [Authorize(Policy = "RequiresElevation")]
    public class SleepGuardConfigurationController : ControllerBase
    {
        private readonly ILogger<SleepGuardConfigurationController> _logger;
        private readonly IConfigurationManager _configurationManager;
        private readonly SleepGuardHostedService? _hostedService;

        public SleepGuardConfigurationController(
            ILogger<SleepGuardConfigurationController> logger,
            IConfigurationManager configurationManager)
        {
            _logger = logger;
            _configurationManager = configurationManager;
            _hostedService = Plugin.Instance?.HostedService;
        }

        /// <summary>
        /// Get current plugin status and configuration
        /// </summary>
        [HttpGet("status")]
        public ActionResult<PluginStatusResponse> GetStatus()
        {
            try
            {
                var config = Plugin.Instance?.Configuration as PluginConfiguration;
                if (config == null)
                {
                    return NotFound("Plugin not initialized");
                }

                var response = new PluginStatusResponse
                {
                    PluginVersion = "0.1.0 (j.griffiths92)",
                    Enabled = config.Enabled,
                    PreventSleepDuringPlayback = config.PreventSleepDuringPlayback,
                    IsRunning = _hostedService?.IsRunning ?? false,
                    Platform = GetPlatform(),
                    LastActivityTime = _hostedService?.LastActivityTime ?? DateTime.MinValue,
                    LastStatusChangeTime = _hostedService?.LastStatusChangeTime ?? DateTime.MinValue,
                    IdleTimeBeforeSleep = config.IdleTimeBeforeSleep,
                    PreventSleepForRemoteStreams = config.PreventSleepForRemoteStreams,
                    PreventSleepForLocalStreams = config.PreventSleepForLocalStreams,
                    EnableNotifications = config.EnableNotifications,
                    MinimumPlaybackDuration = config.MinimumPlaybackDuration
                };

                return Ok(response);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting plugin status");
                return StatusCode(500, new { error = "Failed to get status" });
            }
        }

        /// <summary>
        /// Update plugin configuration
        /// </summary>
        [HttpPost("configure")]
        public ActionResult<PluginStatusResponse> UpdateConfiguration([FromBody] PluginConfiguration request)
        {
            try
            {
                var config = Plugin.Instance?.Configuration as PluginConfiguration;
                if (config == null)
                {
                    return NotFound("Plugin not initialized");
                }

                config.Enabled = request.Enabled;
                config.PreventSleepDuringPlayback = request.PreventSleepDuringPlayback;
                config.IdleTimeBeforeSleep = Math.Max(0, request.IdleTimeBeforeSleep);
                config.PreventSleepForRemoteStreams = request.PreventSleepForRemoteStreams;
                config.PreventSleepForLocalStreams = request.PreventSleepForLocalStreams;
                config.EnableNotifications = request.EnableNotifications;
                config.MinimumPlaybackDuration = Math.Max(0, request.MinimumPlaybackDuration);

                Plugin.Instance?.UpdateConfiguration(config);
                Plugin.Instance?.SaveConfiguration(config);
                _logger.LogInformation("Sleep Guard configuration updated");

                var statusResult = GetStatus();
                if (statusResult.Result is ObjectResult objectResult && objectResult.Value is PluginStatusResponse response)
                {
                    return Ok(response);
                }
                return statusResult;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating configuration");
                return StatusCode(500, new { error = "Failed to update configuration" });
            }
        }

        /// <summary>
        /// Get activity log
        /// </summary>
        [HttpGet("activity-log")]
        public ActionResult<ActivityLogResponse> GetActivityLog([FromQuery] int limit = 50)
        {
            try
            {
                var response = new ActivityLogResponse
                {
                    Activities = _hostedService?.GetRecentActivities(limit) ?? new List<ActivityEntry>()
                };

                return Ok(response);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting activity log");
                return StatusCode(500, new { error = "Failed to get activity log" });
            }
        }

        /// <summary>
        /// Get configuration persistence diagnostics.
        /// </summary>
        [HttpGet("debug/config")]
        public ActionResult<object> GetConfigurationDebug()
        {
            try
            {
                var plugin = Plugin.Instance;
                var config = plugin?.Configuration;

                if (plugin == null || config == null)
                {
                    return NotFound("Plugin not initialized");
                }

                var filePath = plugin.ConfigurationFilePath;
                var exists = System.IO.File.Exists(filePath);
                string? rawContents = null;
                DateTime? lastWriteUtc = null;

                if (exists)
                {
                    rawContents = System.IO.File.ReadAllText(filePath);
                    lastWriteUtc = System.IO.File.GetLastWriteTimeUtc(filePath);
                }

                return Ok(new
                {
                    ConfigurationFileName = plugin.ConfigurationFileName,
                    ConfigurationFilePath = filePath,
                    FileExists = exists,
                    LastWriteUtc = lastWriteUtc,
                    InMemoryConfiguration = config,
                    FileContents = rawContents
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting configuration diagnostics");
                return StatusCode(500, new { error = "Failed to get configuration diagnostics" });
            }
        }

        private string GetPlatform()
        {
            if (System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows))
            {
                return "Windows";
            }
            else if (System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Linux))
            {
                return "Linux";
            }
            else if (System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.OSX))
            {
                return "macOS";
            }
            else
            {
                return "Unknown";
            }
        }
    }

    /// <summary>
    /// Response model for plugin status
    /// </summary>
    public class PluginStatusResponse
    {
        public string PluginVersion { get; set; } = "0.1.0 (j.griffiths92)";
        public bool Enabled { get; set; }
        public bool PreventSleepDuringPlayback { get; set; }
        public bool IsRunning { get; set; }
        public string Platform { get; set; } = "Unknown";
        public DateTime LastActivityTime { get; set; }
        public DateTime LastStatusChangeTime { get; set; }
        public int IdleTimeBeforeSleep { get; set; }
        public bool PreventSleepForRemoteStreams { get; set; }
        public bool PreventSleepForLocalStreams { get; set; }
        public bool EnableNotifications { get; set; }
        public int MinimumPlaybackDuration { get; set; }
    }

    /// <summary>
    /// Response model for activity log
    /// </summary>
    public class ActivityLogResponse
    {
        public List<ActivityEntry> Activities { get; set; } = new();
    }

    /// <summary>
    /// Activity log entry
    /// </summary>
    public class ActivityEntry
    {
        public DateTime Timestamp { get; set; }
        public string Message { get; set; } = string.Empty;
        public string Type { get; set; } = "Info";
    }
}
