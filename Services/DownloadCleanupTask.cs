using MediaBrowser.Model.Tasks;

namespace Jellyfin.Plugin.Webshare.Services;

/// <summary>Daily cleanup for downloaded files that passed the configured retention period.</summary>
public sealed class DownloadCleanupTask : IScheduledTask
{
    private readonly IDownloadManager _downloadManager;

    /// <summary>Initializes a new instance of the <see cref="DownloadCleanupTask"/> class.</summary>
    public DownloadCleanupTask(IDownloadManager downloadManager) => _downloadManager = downloadManager;

    /// <inheritdoc />
    public string Name => "Clean up Webshare downloads";

    /// <inheritdoc />
    public string Description => "Deletes Webshare downloads older than the configured retention period.";

    /// <inheritdoc />
    public string Category => "Webshare";

    /// <inheritdoc />
    public string Key => "WebshareDownloadCleanup";

    /// <inheritdoc />
    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        await _downloadManager.CleanupExpiredFilesAsync(cancellationToken).ConfigureAwait(false);
        progress.Report(100);
    }

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() =>
    [
        new TaskTriggerInfo { Type = TaskTriggerInfoType.IntervalTrigger, IntervalTicks = TimeSpan.FromDays(1).Ticks }
    ];
}
