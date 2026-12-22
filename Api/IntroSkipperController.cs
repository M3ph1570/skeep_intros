using Jellyfin.Data.Enums;
using Jellyfin.Plugin.NativeIntroSkipper.Configuration;
using Jellyfin.Plugin.NativeIntroSkipper.Services;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Plugins;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.NativeIntroSkipper.Api;

[ApiController]
[Route("NativeIntroSkipper")]
public class IntroSkipperController : ControllerBase
{
    private readonly IntroScanService _scan;
    private readonly IntroStorageService _storage;
    private readonly ILibraryManager _libraryManager;

    public IntroSkipperController(IntroScanService scan, IntroStorageService storage, ILibraryManager libraryManager)
    {
        _scan = scan;
        _storage = storage;
        _libraryManager = libraryManager;
    }

    [HttpGet("skip-button.js")]
    [AllowAnonymous]
    public IActionResult SkipButtonScript()
    {
        var stream = Plugin.OpenResource("Resources.skip-button.js");
        return stream is null ? NotFound() : File(stream, "application/javascript");
    }

    [HttpGet("Libraries")]
    [Authorize(Policy = "RequiresElevation")]
    public ActionResult<object> Libraries()
        => Ok(_scan.ListSeriesLibraries().Select(l => new { id = l.Id, name = l.Name, enabled = l.Enabled }));

    [HttpGet("Configuration")]
    [Authorize(Policy = "RequiresElevation")]
    public ActionResult<object> GetConfiguration()
    {
        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        return Ok(new
        {
            enabledLibraryIds = config.EnabledLibraryIds,
            analysisStartSeconds = config.AnalysisStartSeconds,
            analysisDurationMinutes = config.AnalysisDurationMinutes,
            scanStartTime = NormalizeScanStartTime(config.ScanStartTime),
            minIntroDurationSeconds = config.MinIntroDurationSeconds,
            maxIntroDurationSeconds = config.MaxIntroDurationSeconds,
            ffmpegThreads = config.FFmpegThreads,
            autoSkipMode = config.AutoSkipMode,
            skipKey = config.SkipKey
        });
    }

    [HttpPost("Configuration")]
    [Authorize(Policy = "RequiresElevation")]
    public ActionResult SaveConfiguration([FromBody] PluginConfiguration configuration)
    {
        if (Plugin.Instance is null)
        {
            return NotFound();
        }

        var current = Plugin.Instance.Configuration;
        current.EnabledLibraryIds = configuration.EnabledLibraryIds ?? new List<string>();
        current.AnalysisStartSeconds = Math.Clamp(configuration.AnalysisStartSeconds, 0, 600);
        current.AnalysisDurationMinutes = Math.Clamp(configuration.AnalysisDurationMinutes, 1, 60);
        current.ScanStartTime = NormalizeScanStartTime(configuration.ScanStartTime);
        current.MinIntroDurationSeconds = Math.Clamp(configuration.MinIntroDurationSeconds, 5, 300);
        current.MaxIntroDurationSeconds = Math.Clamp(configuration.MaxIntroDurationSeconds, current.MinIntroDurationSeconds, 600);
        current.FFmpegThreads = Math.Clamp(configuration.FFmpegThreads, 1, 16);
        current.AutoSkipMode = string.Equals(configuration.AutoSkipMode, "autoskip", StringComparison.OrdinalIgnoreCase) ? "autoskip" : "button";
        current.SkipKey = string.IsNullOrWhiteSpace(configuration.SkipKey) ? "s" : configuration.SkipKey.Trim();
        Plugin.Instance.UpdateConfiguration(current);
        return Ok(current);
    }

    internal static string NormalizeScanStartTime(string? value)
    {
        if (TimeSpan.TryParse(value, out var parsed) && parsed >= TimeSpan.Zero && parsed < TimeSpan.FromDays(1))
        {
            return parsed.ToString(@"hh\:mm");
        }

        return "03:00";
    }

    [HttpGet("Results")]
    [Authorize(Policy = "RequiresElevation")]
    public ActionResult<object> Results()
        => Ok(_storage.List().Select(ToDto));

    [HttpGet("ClientSettings")]
    [Authorize]
    public ActionResult<object> ClientSettings()
    {
        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        return Ok(new { autoSkipMode = config.AutoSkipMode, skipKey = config.SkipKey });
    }

    [HttpGet("Episode/{episodeId}")]
    [Authorize]
    public ActionResult<object> GetEpisode(Guid episodeId)
    {
        if (_libraryManager.GetItemById(episodeId) is not Episode)
        {
            return NotFound();
        }

        var record = _storage.Get(episodeId);
        if (record?.IntroStartSeconds is null || record.IntroEndSeconds is null)
        {
            return NotFound();
        }

        return Ok(new { introStart = record.IntroStartSeconds, introEnd = record.IntroEndSeconds });
    }

    [HttpPost("Episode/{episodeId}")]
    [Authorize(Policy = "RequiresElevation")]
    public ActionResult<object> SaveEpisode(Guid episodeId, [FromBody] IntroEditRequest request)
    {
        if (_libraryManager.GetItemById(episodeId) is not Episode episode)
        {
            return NotFound();
        }

        if (request.IntroEnd <= request.IntroStart || request.IntroStart < 0)
        {
            return BadRequest(new { error = "introEnd must be greater than introStart" });
        }

        var record = new IntroRecord
        {
            SeriesId = episode.SeriesId,
            SeasonNumber = episode.ParentIndexNumber ?? 0,
            EpisodeId = episode.Id,
            SeriesName = episode.SeriesName ?? string.Empty,
            EpisodeName = episode.Name ?? string.Empty,
            IntroStartSeconds = request.IntroStart,
            IntroEndSeconds = request.IntroEnd,
            Processed = true,
            Status = "manual"
        };
        _storage.Upsert(record);
        return Ok(ToDto(record));
    }

    [HttpDelete("Episode/{episodeId}")]
    [Authorize(Policy = "RequiresElevation")]
    public ActionResult DeleteEpisode(Guid episodeId)
        => _storage.Delete(episodeId) ? NoContent() : NotFound();

    [HttpPost("Scan")]
    [Authorize(Policy = "RequiresElevation")]
    public ActionResult Scan([FromBody] ScanRequest? request)
    {
        var libraryId = request?.LibraryId;
        var seriesId = request?.SeriesId;
        var seasonId = request?.SeasonId;
        _ = Task.Run(() => _scan.ScanAsync(libraryId, seriesId, seasonId, null, CancellationToken.None));
        return Accepted(new { started = true });
    }

    private static object ToDto(IntroRecord record) => new
    {
        seriesId = record.SeriesId,
        seasonNumber = record.SeasonNumber,
        episodeId = record.EpisodeId,
        seriesName = record.SeriesName,
        episodeName = record.EpisodeName,
        introStart = record.IntroStartSeconds,
        introEnd = record.IntroEndSeconds,
        status = record.Status,
        processed = record.Processed
    };
}

public sealed class IntroEditRequest
{
    public double IntroStart { get; set; }

    public double IntroEnd { get; set; }
}

public sealed class ScanRequest
{
    public Guid? LibraryId { get; set; }

    public Guid? SeriesId { get; set; }

    public Guid? SeasonId { get; set; }
}
