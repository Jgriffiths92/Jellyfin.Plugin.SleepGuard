using System;
using System.Collections.Generic;
using Jellyfin.Plugin.SleepGuard.Configuration;
using Jellyfin.Plugin.SleepGuard.Services;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.SleepGuard;

public sealed class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    private static readonly Guid PluginGuid =
        Guid.Parse("d5c0f0a3-37af-4b62-a8c4-50f6e6d8b7c1");


    public static Plugin? Instance { get; private set; }


    public SleepGuardHostedService? HostedService { get; set; }


    public Plugin(
        IApplicationPaths applicationPaths,
        IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }


    public override string Name =>
        "Sleep Guard";


    public override Guid Id =>
        PluginGuid;


    public override string Description =>
        "Prevents the system from entering sleep while a stream is actively playing in Jellyfin.";


    public override string ConfigurationFileName =>
        "Jellyfin.Plugin.SleepGuard.xml";



    public IEnumerable<PluginPageInfo> GetPages()
    {
        return new[]
        {
            new PluginPageInfo
            {
                Name = "Sleep Guard",
                EmbeddedResourcePath =
                    "Jellyfin.Plugin.SleepGuard.Web.configurationpage.html",
                EnableInMainMenu = false
            }
        };
    }
}