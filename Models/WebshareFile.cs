namespace Jellyfin.Plugin.Webshare.Models;

/// <summary>One file returned by Webshare search.</summary>
public sealed record WebshareFile(
    string Ident,
    string Name,
    long Size,
    string? Image,
    string Type,
    bool IsPasswordProtected);

/// <summary>A paged response from Webshare search.</summary>
public sealed record WebshareSearchResult(int Total, IReadOnlyList<WebshareFile> Files);

/// <summary>Search request options.</summary>
public sealed record SearchRequest(string Query, string Sort = "rating", int Limit = 30, int Offset = 0);

/// <summary>Request to download a Webshare search result.</summary>
public sealed record DownloadRequest(string Ident, string Name, long Size = 0);
