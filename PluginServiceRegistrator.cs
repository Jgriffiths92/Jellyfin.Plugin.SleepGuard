using System.Runtime.InteropServices;
using Jellyfin.Plugin.SleepGuard.Services;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Controller.Session;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.SleepGuard;

/// <summary>
/// Registers plugin services.
/// </summary>
public sealed class PluginServiceRegistrator : IPluginServiceRegistrator
{
    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        // Register platform-specific sleep preventer, falling back to a no-op
        // implementation so DI never fails on unsupported platforms.
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            serviceCollection.AddSingleton<ISleepPreventer, WindowsSleepPreventer>();
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            serviceCollection.AddSingleton<ISleepPreventer, LinuxSleepPreventer>();
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            serviceCollection.AddSingleton<ISleepPreventer, MacOSSleepPreventer>();
        }
        else
        {
            serviceCollection.AddSingleton<ISleepPreventer, NullSleepPreventer>();
        }

        // Register hosted service and store reference in plugin instance for dashboard access
        serviceCollection.AddSingleton<SleepGuardHostedService>();
        serviceCollection.AddHostedService(sp =>
        {
            var service = sp.GetRequiredService<SleepGuardHostedService>();
            if (Plugin.Instance != null)
            {
                Plugin.Instance.HostedService = service;
            }
            return service;
        });
    }
}
