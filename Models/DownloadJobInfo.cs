namespace Jellyfin.Plugin.Webshare.Models;

/// <summary>Public status information for one download.</summary>
public sealed record DownloadJobInfo(
    Guid JobId,
    string Ident,
    string Name,
    string State,
    long BytesDownloaded,
    long TotalBytes,
    string? Error,
    Guid? LibraryItemId,
    DateTimeOffset CreatedAtUtc);
