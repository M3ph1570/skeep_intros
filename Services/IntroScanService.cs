using Jellyfin.Data.Enums;
using Jellyfin.Plugin.NativeIntroSkipper.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.NativeIntroSkipper.Services;

public sealed class IntroScanService
{
    private readonly ILibraryManager _libraryManager;
    private readonly AudioFingerprintService _fingerprints;
    private readonly IntroStorageService _storage;
    private readonly ILogger<IntroScanService> _logger;
    private readonly SemaphoreSlim _scanLock = new(1, 1);

    public IntroScanService(
        ILibraryManager libraryManager,
        AudioFingerprintService fingerprints,
        IntroStorageService storage,
        ILogger<IntroScanService> logger)
    {
        _libraryManager = libraryManager;
        _fingerprints = fingerprints;
        _storage = storage;
        _logger = logger;
    }

    public PluginConfiguration Config => Plugin.Instance?.Configuration ?? new PluginConfiguration();

    public IReadOnlyList<(string Id, string Name, bool Enabled)> ListSeriesLibraries()
    {
        var enabled = new HashSet<string>(Config.EnabledLibraryIds.Select(Normalize), StringComparer.OrdinalIgnoreCase);
        var result = new List<(string, string, bool)>();
        foreach (var folder in _libraryManager.GetVirtualFolders())
        {
            if (!IsSeriesLibrary(folder))
            {
                continue;
            }

            var id = folder.ItemId ?? string.Empty;
            result.Add((id, folder.Name ?? string.Empty, enabled.Contains(Normalize(id))));
        }

        return result;
    }

    public async Task ScanAsync(Guid? libraryId, Guid? seriesId, Guid? seasonId, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        await _scanLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var episodes = CollectEpisodes(libraryId, seriesId, seasonId);
            var groups = episodes
                .GroupBy(e => (e.SeriesId, Season: e.ParentIndexNumber ?? 0))
                .ToList();

            var done = 0;
            foreach (var group in groups)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await ScanSeasonAsync(group.ToList(), cancellationToken).ConfigureAwait(false);
                done++;
                progress?.Report(groups.Count == 0 ? 100 : done * 100.0 / groups.Count);
            }
        }
        finally
        {
            _scanLock.Release();
        }
    }

    private async Task ScanSeasonAsync(List<Episode> episodes, CancellationToken cancellationToken)
    {
        var prints = new Dictionary<Guid, AudioFingerprint>();
        foreach (var episode in episodes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_storage.IsProcessed(episode.Id))
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(episode.Path) || !File.Exists(episode.Path))
            {
                Mark(episode, null, null, "missing-file");
                continue;
            }

            try
            {
                var print = await _fingerprints.CreateAsync(episode.Path, cancellationToken).ConfigureAwait(false);
                if (print is null)
                {
                    Mark(episode, null, null, "fingerprint-failed");
                    continue;
                }

                prints[episode.Id] = print;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Fingerprint failed for {Episode}", episode.Name);
                Mark(episode, null, null, "fingerprint-failed");
            }
        }

        var pending = episodes.Where(e => prints.ContainsKey(e.Id)).ToList();
        if (pending.Count < 2)
        {
            foreach (var episode in pending)
            {
                Mark(episode, null, null, "need-more-episodes");
            }

            return;
        }

        var votes = pending.ToDictionary(e => e.Id, _ => new List<(double Start, double End)>());
        for (var i = 0; i < pending.Count; i++)
        {
            for (var j = i + 1; j < pending.Count; j++)
            {
                var match = _fingerprints.FindSharedIntro(prints[pending[i].Id], prints[pending[j].Id]);
                if (match is null)
                {
                    continue;
                }

                votes[pending[i].Id].Add(match.Value);
                votes[pending[j].Id].Add(match.Value);
            }
        }

        foreach (var episode in pending)
        {
            var found = votes[episode.Id];
            if (found.Count == 0)
            {
                Mark(episode, null, null, "no-intro");
                continue;
            }

            var start = Median(found.Select(v => v.Start));
            var end = Median(found.Select(v => v.End));
            Mark(episode, start, end, "detected");
        }
    }

    private List<Episode> CollectEpisodes(Guid? libraryId, Guid? seriesId, Guid? seasonId)
    {
        var ancestor = seasonId ?? seriesId ?? libraryId;
        var enabled = Config.EnabledLibraryIds.Select(Normalize).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (ancestor is null && enabled.Count == 0)
        {
            return new List<Episode>();
        }

        var query = new InternalItemsQuery
        {
            Recursive = true,
            IncludeItemTypes = new[] { BaseItemKind.Episode },
            IsVirtualItem = false
        };

        if (ancestor is Guid parent)
        {
            query.AncestorIds = new[] { parent };
        }

        return _libraryManager.GetItemList(query)
            .OfType<Episode>()
            .Where(e => e.SeriesId != Guid.Empty)
            .Where(e => ancestor is not null || IsInEnabledLibrary(e, enabled))
            .OrderBy(e => e.SeriesName)
            .ThenBy(e => e.ParentIndexNumber)
            .ThenBy(e => e.IndexNumber)
            .ToList();
    }

    private bool IsInEnabledLibrary(Episode episode, HashSet<string> enabled)
    {
        BaseItem? current = episode;
        for (var i = 0; i < 12 && current is not null; i++)
        {
            if (enabled.Contains(Normalize(current.Id.ToString("N"))) || enabled.Contains(Normalize(current.Id.ToString())))
            {
                return true;
            }

            current = current.GetParent();
        }

        return false;
    }

    private bool IsSeriesLibrary(VirtualFolderInfo folder)
    {
        if (folder.CollectionType == CollectionTypeOptions.tvshows)
        {
            return true;
        }

        if (!Guid.TryParse(folder.ItemId, out var id))
        {
            return false;
        }

        var count = _libraryManager.GetCount(new InternalItemsQuery
        {
            Recursive = true,
            IncludeItemTypes = new[] { BaseItemKind.Series },
            AncestorIds = new[] { id },
            Limit = 1
        });
        return count > 0;
    }

    private void Mark(Episode episode, double? start, double? end, string status)
    {
        _storage.Upsert(new IntroRecord
        {
            SeriesId = episode.SeriesId,
            SeasonNumber = episode.ParentIndexNumber ?? 0,
            EpisodeId = episode.Id,
            SeriesName = episode.SeriesName ?? string.Empty,
            EpisodeName = episode.Name ?? string.Empty,
            IntroStartSeconds = start,
            IntroEndSeconds = end,
            Processed = true,
            Status = status
        });
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.OrderBy(v => v).ToArray();
        return sorted[sorted.Length / 2];
    }

    private static string Normalize(string id) => id.Replace("-", string.Empty, StringComparison.Ordinal);
}
