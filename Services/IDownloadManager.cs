using Jellyfin.Plugin.Webshare.Models;

namespace Jellyfin.Plugin.Webshare.Services;

/// <summary>Starts, tracks, lists, and cancels Webshare downloads.</summary>
public interface IDownloadManager
{
    /// <summary>Queues a Webshare file for download.</summary>
    Task<Guid> StartDownloadAsync(DownloadRequest request, Guid userId, CancellationToken cancellationToken);

    /// <summary>Gets a job if it belongs to the requested Jellyfin user.</summary>
    bool TryGetJob(Guid jobId, Guid userId, out DownloadJobInfo job);

    /// <summary>Gets recent jobs belonging to a Jellyfin user.</summary>
    IReadOnlyList<DownloadJobInfo> GetJobs(Guid userId);

    /// <summary>Cancels a job belonging to a Jellyfin user and waits for cleanup.</summary>
    Task<bool> CancelDownloadAsync(Guid jobId, Guid userId, CancellationToken cancellationToken);

    /// <summary>Deletes downloaded files that have exceeded the configured retention period.</summary>
    Task<int> CleanupExpiredFilesAsync(CancellationToken cancellationToken);
}
