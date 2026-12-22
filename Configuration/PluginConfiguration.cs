using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.NativeIntroSkipper.Configuration;

public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Series library item ids selected by the administrator.</summary>
    public List<string> EnabledLibraryIds { get; set; } = new();

    /// <summary>Estimated second of the episode where intro music review begins.</summary>
    public int AnalysisStartSeconds { get; set; } = 0;

    public int AnalysisDurationMinutes { get; set; } = 10;

    /// <summary>Local daily time (HH:mm) when the scheduled scan starts.</summary>
    public string ScanStartTime { get; set; } = "03:00";

    public int MinIntroDurationSeconds { get; set; } = 15;

    public int MaxIntroDurationSeconds { get; set; } = 180;

    public int FFmpegThreads { get; set; } = 2;

    /// <summary>button or autoskip. Default is button.</summary>
    public string AutoSkipMode { get; set; } = "button";

    public string SkipKey { get; set; } = "s";
}
