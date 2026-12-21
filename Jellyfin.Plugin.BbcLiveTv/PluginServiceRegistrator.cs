using Jellyfin.Plugin.BbcLiveTv.Bbc;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.BbcLiveTv;

/// <summary>
/// Registers the plugin's Live TV service with Jellyfin.
/// </summary>
public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<BbcClient>();
        serviceCollection.AddSingleton(_ => new StreamStats());
        serviceCollection.AddSingleton<StreamRepackager>();
        serviceCollection.AddSingleton<GuideStore>();
        serviceCollection.AddSingleton<DuplicateCheck>();
        serviceCollection.AddSingleton<LiveTvRegistration>();
        serviceCollection.AddHostedService(provider => provider.GetRequiredService<LiveTvRegistration>());
    }
}
