using Jellyfin.Plugin.Webshare.Models;

namespace Jellyfin.Plugin.Webshare.Services;

/// <summary>Calls the Webshare.cz API using the server-side account credentials.</summary>
public interface IWebshareClient
{
    /// <summary>Verifies the configured account can log in.</summary>
    Task TestLoginAsync(CancellationToken cancellationToken);

    /// <summary>Searches Webshare for video files.</summary>
    Task<WebshareSearchResult> SearchAsync(SearchRequest request, CancellationToken cancellationToken);

    /// <summary>Resolves a video download URL.</summary>
    Task<string> ResolveDownloadUrlAsync(string ident, CancellationToken cancellationToken);

    /// <summary>Opens a resolved file URL for downloading.</summary>
    Task<HttpResponseMessage> OpenDownloadAsync(string downloadUrl, CancellationToken cancellationToken);
}

/// <summary>An error returned by the Webshare service.</summary>
public sealed class WebshareApiException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="WebshareApiException"/> class.</summary>
    public WebshareApiException(string message) : base(message) { }
}
