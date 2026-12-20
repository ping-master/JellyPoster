using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.JellyPoster;

/// <summary>
/// Meldet die Dienste des Plugins beim Server an.
/// </summary>
public class ServiceRegistrator : IPluginServiceRegistrator
{
    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<Matcher>();
        serviceCollection.AddSingleton<AppliedState>();
        serviceCollection.AddSingleton<PosterService>();
        serviceCollection.AddSingleton<TpdbClient>();
        serviceCollection.AddSingleton<IgnoreList>();
        serviceCollection.AddSingleton<SeasonMaps>();
        serviceCollection.AddSingleton<TitleChoices>();
        serviceCollection.AddSingleton<RememberedSets>();
        serviceCollection.AddSingleton<Origins>();
        serviceCollection.AddSingleton<SetLibrary>();
        serviceCollection.AddSingleton<ImageLinks>();
        serviceCollection.AddSingleton<SetArchives>();
        serviceCollection.AddSingleton<PosterApplier>();
        serviceCollection.AddSingleton<ApplyJobs>();
        serviceCollection.AddHostedService<SeasonWatcher>();
        serviceCollection.AddHostedService<ImageChoiceWatcher>();

        // Übernahme gewählter ThePosterDB-Bilder im Server (Dialog „Bilder bearbeiten“), siehe RemoteImageDownloadFilter.
        serviceCollection.Configure<MvcOptions>(o => o.Filters.Add<Api.RemoteImageDownloadFilter>());
    }
}
