using Jellyfin.Plugin.NativeIntroSkipper.Api;
using Jellyfin.Plugin.NativeIntroSkipper.Services;
using MediaBrowser.Model.Tasks;

namespace Jellyfin.Plugin.NativeIntroSkipper.Tasks;

public sealed class IntroScanTask : IScheduledTask, IConfigurableScheduledTask
{
    private readonly IntroScanService _scan;

    public IntroScanTask(IntroScanService scan)
    {
        _scan = scan;
    }

    public string Name => "Scan Series Intros";

    public string Key => "NativeIntroSkipperScan";

    public string Description => "Analyzes the first minutes of series episodes and stores intro timestamps.";

    public string Category => "Native Intro Skipper";

    public bool IsHidden => false;

    public bool IsEnabled => true;

    public bool IsLogged => true;

    public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
        => _scan.ScanAsync(null, null, null, progress, cancellationToken);

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        var start = IntroSkipperController.NormalizeScanStartTime(Plugin.Instance?.Configuration.ScanStartTime);
        yield return new TaskTriggerInfo
        {
            Type = TaskTriggerInfoType.DailyTrigger,
            TimeOfDayTicks = TimeSpan.Parse(start).Ticks
        };
    }
}
