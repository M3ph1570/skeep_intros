using Jellyfin.Plugin.NativeIntroSkipper.Middleware;
using Jellyfin.Plugin.NativeIntroSkipper.Services;
using Jellyfin.Plugin.NativeIntroSkipper.Tasks;
using MediaBrowser.Controller;
using MediaBrowser.Controller.MediaSegments;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Model.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.NativeIntroSkipper;

public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<IntroStorageService>();
        serviceCollection.AddSingleton<AudioFingerprintService>();
        serviceCollection.AddSingleton<IntroScanService>();
        serviceCollection.AddSingleton<IMediaSegmentProvider, IntroSegmentProvider>();
        serviceCollection.AddSingleton<IScheduledTask, IntroScanTask>();
        serviceCollection.AddSingleton<IStartupFilter, IntroSkipperStartupFilter>();
    }
}

public class IntroSkipperStartupFilter : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
    {
        return app =>
        {
            app.UseMiddleware<IntroSkipperMiddleware>();
            next(app);
        };
    }
}
