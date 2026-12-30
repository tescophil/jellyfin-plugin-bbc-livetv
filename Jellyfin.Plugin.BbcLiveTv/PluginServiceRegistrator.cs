using System.IO;
using Jellyfin.Plugin.BbcLiveTv.Bbc;
using Jellyfin.Plugin.BbcLiveTv.Status;
using Jellyfin.Plugin.Shared.LiveTvRetry;
using Jellyfin.Plugin.Shared.Streaming;
using Jellyfin.Plugin.Shared.Subtitles;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.AspNetCore.Mvc;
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
        // Before anything else, so that an old copy of the plugin can't stop Jellyfin from starting
        OldCopies.RemoveServices(serviceCollection);

        serviceCollection.AddSingleton<BbcClient>();
        serviceCollection.AddSingleton(_ => new StreamStats());
        serviceCollection.AddSingleton<StreamRepackager>();
        serviceCollection.AddSingleton<FirstOpen>();
        serviceCollection.AddSingleton<GuideStore>();
        serviceCollection.AddSingleton<DuplicateCheck>();
        serviceCollection.AddSingleton(new SubtitleStore(() => Plugin.Instance is { } plugin ? Path.Combine(plugin.DataFolderPath, "subtitles-2.json") : null));
        serviceCollection.AddSingleton<SubtitleCheck>();
        serviceCollection.AddSingleton<LiveTvRegistration>();
        serviceCollection.AddHostedService(provider => provider.GetRequiredService<LiveTvRegistration>());
        serviceCollection.AddSingleton(new RecordingSubtitlesOptions
        {
            Enabled = () => Plugin.Instance?.Configuration.SaveRecordingSubtitles == true,
            Folder = () => Plugin.Instance!.RecordingSubtitlesFolder,
            Note = (message, channel, problem) => Activity.Add(problem ? ActivityKind.Warning : ActivityKind.Stream, message, channel),
        });
        serviceCollection.AddHostedService<RecordingSubtitles>();

        // Keeps a browser's retry of one of the plugin's channels from turning into a full re-encode
        var retry = new CopyOnRetryFilter("/BbcLiveTv/playlist.m3u", (message, channel) => Activity.Add(ActivityKind.Stream, message, channel));
        serviceCollection.Configure<MvcOptions>(options => options.Filters.Add(retry));
    }
}
