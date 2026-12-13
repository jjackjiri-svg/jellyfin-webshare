using Jellyfin.Plugin.Webshare.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.Webshare;

/// <summary>The Jellyfin Webshare plugin.</summary>
public sealed class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    /// <summary>Initializes a new instance of the <see cref="Plugin"/> class.</summary>
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    /// <summary>Gets the active plugin instance.</summary>
    public static Plugin? Instance { get; private set; }

    /// <inheritdoc />
    public override string Name => "Jellyfin Webshare";

    /// <inheritdoc />
    public override Guid Id => Guid.Parse("96f4e3b1-38bb-4a43-92d7-6c8c0b59b280");

    /// <inheritdoc />
    public IEnumerable<PluginPageInfo> GetPages()
    {
        yield return new PluginPageInfo
        {
            Name = "websharesettings",
            DisplayName = "Webshare Settings",
            EmbeddedResourcePath = "Jellyfin.Plugin.Webshare.Web.configPage.html",
            EnableInMainMenu = true,
            MenuSection = "server"
        };

        yield return new PluginPageInfo
        {
            Name = "websharesearch",
            DisplayName = "Webshare Search",
            EmbeddedResourcePath = "Jellyfin.Plugin.Webshare.Web.mainMenu.html",
            EnableInMainMenu = true,
            MenuIcon = "search",
            MenuSection = "user"
        };
    }
}
