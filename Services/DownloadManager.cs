using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.Webshare.Models;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.Webshare.Services;

/// <summary>Downloads Webshare files to the configured library folder.</summary>
public sealed class DownloadManager : IDownloadManager
{
    private const int RecentJobLimit = 100;
    private const int BufferSize = 128 * 1024;
    private static readonly Regex UnsafeNameCharacters = new("[<>:\"/\\\\|?*\\x00-\\x1F]", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private readonly object _sync = new();
    private readonly Dictionary<Guid, DownloadJob> _jobs = new();
    private readonly HashSet<string> _reservedPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly IWebshareClient _webshareClient;
    private readonly ILibraryMonitor _libraryMonitor;
    private readonly ILibraryManager _libraryManager;
    private SemaphoreSlim _downloadSlots = new(2, 2);
    private int _activeDownloads;
    private int _waitingDownloads;

    /// <summary>Initializes a new instance of the <see cref="DownloadManager"/> class.</summary>
    public DownloadManager(IWebshareClient webshareClient, ILibraryMonitor libraryMonitor, ILibraryManager libraryManager)
    {
        _webshareClient = webshareClient;
        _libraryMonitor = libraryMonitor;
        _libraryManager = libraryManager;
    }

    /// <inheritdoc />
    public Task<Guid> StartDownloadAsync(DownloadRequest request, Guid userId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (userId == Guid.Empty) throw new ArgumentException("A Jellyfin user is required.", nameof(userId));
        if (string.IsNullOrWhiteSpace(request.Ident) || string.IsNullOrWhiteSpace(request.Name))
            throw new ArgumentException("A file identifier and name are required.", nameof(request));
        var directory = Plugin.Instance?.Configuration.DownloadPath;
        if (string.IsNullOrWhiteSpace(directory)) throw new InvalidOperationException("Set the plugin download folder first.");

        var job = new DownloadJob(Guid.NewGuid(), request, userId);
        lock (_sync)
        {
            _jobs.Add(job.JobId, job);
            TrimOldJobs();
        }

        _ = RunDownloadAsync(job, directory);
        return Task.FromResult(job.JobId);
    }

    /// <inheritdoc />
    public bool TryGetJob(Guid jobId, Guid userId, out DownloadJobInfo job)
    {
        lock (_sync)
        {
            if (_jobs.TryGetValue(jobId, out var found) && found.UserId == userId)
            {
                job = found.ToInfo();
                return true;
            }
        }

        job = null!;
        return false;
    }

    /// <inheritdoc />
    public IReadOnlyList<DownloadJobInfo> GetJobs(Guid userId)
    {
        lock (_sync)
        {
            return _jobs.Values.Where(job => job.UserId == userId)
                .OrderByDescending(job => job.CreatedAtUtc)
                .Take(RecentJobLimit)
                .Select(job => job.ToInfo())
                .ToArray();
        }
    }

    /// <inheritdoc />
    public async Task<bool> CancelDownloadAsync(Guid jobId, Guid userId, CancellationToken cancellationToken)
    {
        DownloadJob? job;
        lock (_sync)
        {
            if (!_jobs.TryGetValue(jobId, out job) || job.UserId != userId) return false;
            if (job.State is DownloadState.Completed or DownloadState.Failed or DownloadState.Cancelled) return true;
            if (job.State is DownloadState.Queued or DownloadState.Downloading) job.Cancellation.Cancel();
        }

        await job.Completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <inheritdoc />
    public Task<int> CleanupExpiredFilesAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var configuration = Plugin.Instance?.Configuration;
        var retentionDays = Math.Max(0, configuration?.RetentionDays ?? 0);
        var directory = configuration?.DownloadPath;
        if (retentionDays == 0 || string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            return Task.FromResult(0);

        var cutoff = DateTime.UtcNow.AddDays(-retentionDays);
        var deleted = 0;
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (File.GetLastWriteTimeUtc(file) >= cutoff) continue;
                File.Delete(file);
                _libraryMonitor.ReportFileSystemChanged(file);
                deleted++;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        return Task.FromResult(deleted);
    }

    private async Task RunDownloadAsync(DownloadJob job, string configuredDirectory)
    {
        string? partialPath = null;
        string? finalPath = null;
        var enteredSlot = false;
        try
        {
            await EnterDownloadSlotAsync(job.Cancellation.Token).ConfigureAwait(false);
            enteredSlot = true;
            SetState(job, DownloadState.Downloading);

            var directory = Path.GetFullPath(configuredDirectory);
            Directory.CreateDirectory(directory);
            var streamUrl = await _webshareClient.ResolveDownloadUrlAsync(job.Request.Ident, job.Cancellation.Token).ConfigureAwait(false);
            using var response = await _webshareClient.OpenDownloadAsync(streamUrl, job.Cancellation.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            lock (_sync)
            {
                finalPath = AllocatePath(directory, job.Request.Name, job.Request.Ident);
                partialPath = finalPath + "." + job.JobId.ToString("N") + ".partial";
                job.FinalPath = finalPath;
                job.PartialPath = partialPath;
                job.TotalBytes = response.Content.Headers.ContentLength ?? Math.Max(0, job.Request.Size);
            }

            await using (var source = await response.Content.ReadAsStreamAsync(job.Cancellation.Token).ConfigureAwait(false))
            await using (var destination = new FileStream(partialPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                var buffer = new byte[BufferSize];
                while (true)
                {
                    var read = await source.ReadAsync(buffer, job.Cancellation.Token).ConfigureAwait(false);
                    if (read == 0) break;
                    await destination.WriteAsync(buffer.AsMemory(0, read), job.Cancellation.Token).ConfigureAwait(false);
                    lock (_sync) job.BytesDownloaded += read;
                }

                await destination.FlushAsync(job.Cancellation.Token).ConfigureAwait(false);
            }

            job.Cancellation.Token.ThrowIfCancellationRequested();
            File.Move(partialPath, finalPath, overwrite: false);
            partialPath = null;
            SetState(job, DownloadState.Indexing);
            _libraryMonitor.ReportFileSystemChanged(finalPath);
            var libraryItemId = await WaitForLibraryItemAsync(finalPath, CancellationToken.None).ConfigureAwait(false);
            lock (_sync) job.LibraryItemId = libraryItemId;
            SetState(job, DownloadState.Completed);
        }
        catch (OperationCanceledException) when (job.Cancellation.IsCancellationRequested)
        {
            SetState(job, DownloadState.Cancelled);
        }
        catch (Exception exception)
        {
            lock (_sync)
            {
                job.Error = exception.Message;
                job.State = DownloadState.Failed;
            }
        }
        finally
        {
            if (partialPath is not null) TryDelete(partialPath);
            if (finalPath is not null)
            {
                lock (_sync) _reservedPaths.Remove(finalPath);
            }

            if (enteredSlot) ExitDownloadSlot();
            job.Completion.TrySetResult();
            job.Cancellation.Dispose();
        }
    }

    private async Task EnterDownloadSlotAsync(CancellationToken cancellationToken)
    {
        SemaphoreSlim slots;
        lock (_sync)
        {
            if (_activeDownloads == 0 && _waitingDownloads == 0)
            {
                var limit = Math.Clamp(Plugin.Instance?.Configuration.MaxConcurrentDownloads ?? 2, 1, 16);
                _downloadSlots = new SemaphoreSlim(limit, limit);
            }

            slots = _downloadSlots;
            _waitingDownloads++;
        }

        try
        {
            await slots.WaitAsync(cancellationToken).ConfigureAwait(false);
            lock (_sync)
            {
                _waitingDownloads--;
                _activeDownloads++;
            }
        }
        catch
        {
            lock (_sync) _waitingDownloads--;
            throw;
        }
    }

    private void ExitDownloadSlot()
    {
        lock (_sync)
        {
            _activeDownloads--;
            _downloadSlots.Release();
        }
    }

    private string AllocatePath(string directory, string originalName, string ident)
    {
        var fileName = SanitizeFileName(originalName);
        var extension = Path.GetExtension(fileName);
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var candidate = Path.Combine(directory, fileName);
        if (!PathExistsOrReserved(candidate))
        {
            _reservedPaths.Add(candidate);
            return candidate;
        }

        var safeIdent = UnsafeNameCharacters.Replace(ident, string.Empty);
        if (safeIdent.Length > 20) safeIdent = safeIdent[..20];
        if (safeIdent.Length == 0) safeIdent = Guid.NewGuid().ToString("N")[..8];
        var numberedStem = stem + " [" + safeIdent + "]";
        candidate = Path.Combine(directory, numberedStem + extension);
        var suffix = 2;
        while (PathExistsOrReserved(candidate))
            candidate = Path.Combine(directory, numberedStem + " (" + suffix++ + ")" + extension);
        _reservedPaths.Add(candidate);
        return candidate;
    }

    private bool PathExistsOrReserved(string path) => File.Exists(path) || Directory.Exists(path) || _reservedPaths.Contains(path);

    private static string SanitizeFileName(string name)
    {
        var safe = UnsafeNameCharacters.Replace(name, "_").Trim().TrimEnd('.', ' ');
        if (safe.Length > 180) safe = safe[..180].TrimEnd('.', ' ');
        return string.IsNullOrWhiteSpace(safe) || safe is "." or ".." ? "webshare-download" : safe;
    }

    private async Task<Guid?> WaitForLibraryItemAsync(string path, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 30; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = _libraryManager.FindByPath(path, false);
            if (item is not null) return item.Id;
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
        }

        return null;
    }

    private void SetState(DownloadJob job, DownloadState state)
    {
        lock (_sync) job.State = state;
    }

    private void TrimOldJobs()
    {
        if (_jobs.Count <= RecentJobLimit * 2) return;
        foreach (var old in _jobs.Values.Where(job => job.State is DownloadState.Completed or DownloadState.Failed or DownloadState.Cancelled)
                     .OrderBy(job => job.CreatedAtUtc).Take(_jobs.Count - RecentJobLimit).ToArray())
            _jobs.Remove(old.JobId);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private enum DownloadState { Queued, Downloading, Indexing, Completed, Failed, Cancelled }

    private sealed class DownloadJob
    {
        public DownloadJob(Guid jobId, DownloadRequest request, Guid userId)
        {
            JobId = jobId;
            Request = request;
            UserId = userId;
            CreatedAtUtc = DateTimeOffset.UtcNow;
        }

        public Guid JobId { get; }
        public DownloadRequest Request { get; }
        public Guid UserId { get; }
        public DateTimeOffset CreatedAtUtc { get; }
        public CancellationTokenSource Cancellation { get; } = new();
        public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public DownloadState State { get; set; } = DownloadState.Queued;
        public long BytesDownloaded { get; set; }
        public long TotalBytes { get; set; }
        public string? Error { get; set; }
        public Guid? LibraryItemId { get; set; }
        public string? PartialPath { get; set; }
        public string? FinalPath { get; set; }

        public DownloadJobInfo ToInfo() => new(JobId, Request.Ident, Request.Name, State.ToString(), BytesDownloaded, TotalBytes, Error, LibraryItemId, CreatedAtUtc);
    }
}
