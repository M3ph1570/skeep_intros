using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.NativeIntroSkipper.Configuration;

public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Series library item ids selected by the administrator.</summary>
    public List<string> EnabledLibraryIds { get; set; } = new();

    public int AnalysisDurationMinutes { get; set; } = 10;

    public int MinIntroDurationSeconds { get; set; } = 15;

    public int MaxIntroDurationSeconds { get; set; } = 180;

    public int FFmpegThreads { get; set; } = 2;

    /// <summary>button or autoskip. Default is button.</summary>
    public string AutoSkipMode { get; set; } = "button";

    public string SkipKey { get; set; } = "s";
}
