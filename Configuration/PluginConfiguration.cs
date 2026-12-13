using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.Webshare.Configuration;

/// <summary>Settings for the Webshare.cz account and playback history.</summary>
public sealed class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Gets or sets the Webshare username or email address.</summary>
    public string Username { get; set; } = string.Empty;

    /// <summary>Gets or sets the Webshare password.</summary>
    public string Password { get; set; } = string.Empty;

    /// <summary>Gets or sets whether to request a persistent Webshare session.</summary>
    public bool KeepLoggedIn { get; set; } = true;

    /// <summary>Gets or sets the folder where Webshare files are downloaded.</summary>
    public string DownloadPath { get; set; } = "/var/lib/jellyfin/webshare-downloads";

    /// <summary>Gets or sets how many days to keep downloaded files; zero disables cleanup.</summary>
    public int RetentionDays { get; set; }

    /// <summary>Gets or sets the maximum number of concurrent downloads.</summary>
    public int MaxConcurrentDownloads { get; set; } = 2;
}
