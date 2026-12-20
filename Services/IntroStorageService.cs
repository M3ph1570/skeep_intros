using System.Text.Json;
using MediaBrowser.Common.Configuration;

namespace Jellyfin.Plugin.NativeIntroSkipper.Services;

public sealed class IntroRecord
{
    public Guid SeriesId { get; set; }

    public int SeasonNumber { get; set; }

    public Guid EpisodeId { get; set; }

    public string SeriesName { get; set; } = string.Empty;

    public string EpisodeName { get; set; } = string.Empty;

    public double? IntroStartSeconds { get; set; }

    public double? IntroEndSeconds { get; set; }

    public bool Processed { get; set; }

    public string Status { get; set; } = "pending";

    public DateTime UpdatedUtc { get; set; }
}

public sealed class IntroStorageService
{
    private readonly string _path;
    private readonly object _gate = new();
    private Dictionary<Guid, IntroRecord> _records = new();

    public IntroStorageService(IApplicationPaths paths)
    {
        var dir = Path.Combine(paths.DataPath, "native-intro-skipper");
        Directory.CreateDirectory(dir);
        _path = Path.Combine(dir, "intros.json");
        Load();
    }

    public string DataDirectory => Path.GetDirectoryName(_path)!;

    public IntroRecord? Get(Guid episodeId)
    {
        lock (_gate)
        {
            return _records.TryGetValue(episodeId, out var record) ? Clone(record) : null;
        }
    }

    public IReadOnlyList<IntroRecord> List()
    {
        lock (_gate)
        {
            return _records.Values.Select(Clone).OrderBy(r => r.SeriesName).ThenBy(r => r.SeasonNumber).ThenBy(r => r.EpisodeName).ToList();
        }
    }

    public bool IsProcessed(Guid episodeId)
    {
        lock (_gate)
        {
            return _records.TryGetValue(episodeId, out var record) && record.Processed;
        }
    }

    public void Upsert(IntroRecord record)
    {
        lock (_gate)
        {
            record.UpdatedUtc = DateTime.UtcNow;
            _records[record.EpisodeId] = Clone(record);
            Save();
        }
    }

    public bool Delete(Guid episodeId)
    {
        lock (_gate)
        {
            var removed = _records.Remove(episodeId);
            if (removed)
            {
                Save();
            }

            return removed;
        }
    }

    private void Load()
    {
        if (!File.Exists(_path))
        {
            return;
        }

        try
        {
            var json = File.ReadAllText(_path);
            var list = JsonSerializer.Deserialize<List<IntroRecord>>(json) ?? new List<IntroRecord>();
            _records = list.ToDictionary(r => r.EpisodeId);
        }
        catch
        {
            _records = new Dictionary<Guid, IntroRecord>();
        }
    }

    private void Save()
    {
        var json = JsonSerializer.Serialize(_records.Values.ToList(), new JsonSerializerOptions { WriteIndented = true });
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, _path, true);
    }

    private static IntroRecord Clone(IntroRecord record) => new()
    {
        SeriesId = record.SeriesId,
        SeasonNumber = record.SeasonNumber,
        EpisodeId = record.EpisodeId,
        SeriesName = record.SeriesName,
        EpisodeName = record.EpisodeName,
        IntroStartSeconds = record.IntroStartSeconds,
        IntroEndSeconds = record.IntroEndSeconds,
        Processed = record.Processed,
        Status = record.Status,
        UpdatedUtc = record.UpdatedUtc
    };
}
