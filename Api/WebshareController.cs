using System.Reflection;
using Jellyfin.Plugin.Webshare.Models;
using Jellyfin.Plugin.Webshare.Services;
using MediaBrowser.Common.Configuration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Webshare.Api;

/// <summary>Authenticated API and browser page for Webshare.</summary>
[ApiController]
[Route("Webshare")]
[Authorize]
public sealed class WebshareController : ControllerBase
{
    private readonly IWebshareClient _webshareClient;
    private readonly IDownloadManager _downloadManager;

    /// <summary>Initializes a new instance of the <see cref="WebshareController"/> class.</summary>
    public WebshareController(IWebshareClient webshareClient, IDownloadManager downloadManager)
    {
        _webshareClient = webshareClient;
        _downloadManager = downloadManager;
    }

    /// <summary>Serves the standalone Webshare search page.</summary>
    [HttpGet("ui")]
    [AllowAnonymous]
    public IActionResult GetUi() => Resource("Jellyfin.Plugin.Webshare.Web.index.html", "text/html; charset=utf-8");

    /// <summary>Serves the browser application code used by the main-menu search page.</summary>
    [HttpGet("app.js")]
    [AllowAnonymous]
    public IActionResult GetAppScript() => Resource("Jellyfin.Plugin.Webshare.Web.app.js", "text/javascript; charset=utf-8");

    /// <summary>Checks the configured Webshare login.</summary>
    [HttpPost("api/test")]
    public async Task<IActionResult> TestLogin(CancellationToken cancellationToken)
    {
        try
        {
            await _webshareClient.TestLoginAsync(cancellationToken).ConfigureAwait(false);
            return Ok(new { message = "Webshare login succeeded." });
        }
        catch (WebshareApiException exception)
        {
            return BadRequest(new { error = exception.Message });
        }
        catch (HttpRequestException exception)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new { error = "Could not reach Webshare: " + exception.Message });
        }
    }

    /// <summary>Searches Webshare for video files.</summary>
    [HttpPost("api/search")]
    public async Task<IActionResult> Search([FromBody] SearchRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Query))
        {
            return BadRequest(new { error = "Enter a search term." });
        }

        try
        {
            return Ok(await _webshareClient.SearchAsync(request, cancellationToken).ConfigureAwait(false));
        }
        catch (WebshareApiException exception)
        {
            return BadRequest(new { error = exception.Message });
        }
        catch (HttpRequestException exception)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new { error = "Could not reach Webshare: " + exception.Message });
        }
    }

    /// <summary>Starts a background download for the authenticated Jellyfin user.</summary>
    [HttpPost("api/download")]
    public async Task<IActionResult> StartDownload([FromBody] DownloadRequest request, CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        try
        {
            var jobId = await _downloadManager.StartDownloadAsync(request, userId, cancellationToken).ConfigureAwait(false);
            return Accepted(new { JobId = jobId });
        }
        catch (ArgumentException exception)
        {
            return BadRequest(new { error = exception.Message });
        }
        catch (InvalidOperationException exception)
        {
            return BadRequest(new { error = exception.Message });
        }
    }

    /// <summary>Gets the status of a download owned by the authenticated user.</summary>
    [HttpGet("api/download/{jobId:guid}")]
    public IActionResult GetDownload(Guid jobId)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        return _downloadManager.TryGetJob(jobId, userId, out var job) ? Ok(job) : NotFound();
    }

    /// <summary>Cancels a download owned by the authenticated user.</summary>
    [HttpDelete("api/download/{jobId:guid}")]
    public async Task<IActionResult> CancelDownload(Guid jobId, CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        if (!await _downloadManager.CancelDownloadAsync(jobId, userId, cancellationToken).ConfigureAwait(false)) return NotFound();
        return NoContent();
    }

    /// <summary>Lists recent downloads owned by the authenticated user.</summary>
    [HttpGet("api/downloads")]
    public IActionResult GetDownloads()
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        return Ok(_downloadManager.GetJobs(userId));
    }

    private IActionResult Resource(string name, string contentType)
    {
        using var stream = typeof(Plugin).GetTypeInfo().Assembly.GetManifestResourceStream(name);
        if (stream is null) return NotFound();
        using var reader = new StreamReader(stream);
        return Content(reader.ReadToEnd(), contentType);
    }

    private bool TryGetUserId(out Guid userId)
    {
        var claim = User.FindFirst("Jellyfin-UserId")?.Value;
        return Guid.TryParse(claim, out userId) && userId != Guid.Empty;
    }
}
