using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Events;
using Jellyfin.Plugin.BbcLiveTv.Bbc;
using Jellyfin.Plugin.BbcLiveTv.Configuration;
using Jellyfin.Plugin.BbcLiveTv.Status;
using Jellyfin.Plugin.Shared.Streaming;
using Jellyfin.Plugin.Shared.Subtitles;
using Jellyfin.Plugin.Shared.Tasks;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Model.LiveTv;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.BbcLiveTv;

/// <summary>
/// Adds the plugin's M3U tuner and XMLTV guide provider to Jellyfin's Live TV settings, and keeps them up to date,
/// so that the BBC channels are ordinary tuner channels that Jellyfin's DVR can record.
/// </summary>
public sealed class LiveTvRegistration : IHostedService, IDisposable
{
    /// <summary>
    /// The name the tuner is given in Jellyfin's Live TV settings.
    /// </summary>
    public const string TunerName = "BBC TV (plugin)";

    private const string DirectStreamChange = "Channels play as plain video streams that TVs can play directly (new channel addresses)";

    private const string PathMarker = "/BbcLiveTv/";

    private static readonly string[] OldTunerNames = ["BBC iPlayer (plugin)", "BBC Live TV (plugin)"];

    private readonly ITunerHostManager _tunerHostManager;
    private readonly IListingsManager _listingsManager;
    private readonly IConfigurationManager _configurationManager;
    private readonly IServerApplicationHost _applicationHost;
    private readonly IApplicationPaths _applicationPaths;
    private readonly ITaskManager _taskManager;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly DuplicateCheck _duplicates;
    private readonly SubtitleStore _subtitles;
    private readonly IPluginManager _pluginManager;
    private readonly ILogger<LiveTvRegistration> _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private CancellationTokenRegistration _startedRegistration;
    private bool _ready;
    private GuideSettings? _applied;
    private bool _refreshQueuedByUs;
    private bool _refreshRunningByUs;

    /// <summary>
    /// Initializes a new instance of the <see cref="LiveTvRegistration"/> class.
    /// </summary>
    /// <param name="tunerHostManager">Instance of the <see cref="ITunerHostManager"/> interface.</param>
    /// <param name="listingsManager">Instance of the <see cref="IListingsManager"/> interface.</param>
    /// <param name="configurationManager">Instance of the <see cref="IConfigurationManager"/> interface.</param>
    /// <param name="applicationHost">Instance of the <see cref="IServerApplicationHost"/> interface.</param>
    /// <param name="applicationPaths">Instance of the <see cref="IApplicationPaths"/> interface.</param>
    /// <param name="taskManager">Instance of the <see cref="ITaskManager"/> interface.</param>
    /// <param name="lifetime">Instance of the <see cref="IHostApplicationLifetime"/> interface.</param>
    /// <param name="duplicates">The duplicate check.</param>
    /// <param name="subtitles">Which channels have subtitles.</param>
    /// <param name="pluginManager">Instance of the <see cref="IPluginManager"/> interface.</param>
    /// <param name="logger">Instance of the <see cref="ILogger{LiveTvRegistration}"/> interface.</param>
    public LiveTvRegistration(
        ITunerHostManager tunerHostManager,
        IListingsManager listingsManager,
        IConfigurationManager configurationManager,
        IServerApplicationHost applicationHost,
        IApplicationPaths applicationPaths,
        ITaskManager taskManager,
        IHostApplicationLifetime lifetime,
        DuplicateCheck duplicates,
        SubtitleStore subtitles,
        IPluginManager pluginManager,
        ILogger<LiveTvRegistration> logger)
    {
        _duplicates = duplicates;
        _subtitles = subtitles;
        _pluginManager = pluginManager;
        _tunerHostManager = tunerHostManager;
        _listingsManager = listingsManager;
        _configurationManager = configurationManager;
        _applicationHost = applicationHost;
        _applicationPaths = applicationPaths;
        _taskManager = taskManager;
        _lifetime = lifetime;
        _logger = logger;
    }

    /// <summary>
    /// Gets or sets what the plugin's refresh task is doing, for the Channels tab.
    /// </summary>
    public string? RefreshPhase { get; set; }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        // Jellyfin checks a new M3U tuner by downloading its playlist, so wait until the server is listening
        // (and Jellyfin answers 503 until it has finished starting up, so keep trying for a while)
        _startedRegistration = _lifetime.ApplicationStarted.Register(() => _ = RegisterWhenReadyAsync());

        if (Plugin.Instance is { } plugin)
        {
            // An exception here would stop the whole of Jellyfin from starting
            try
            {
                _applied = GuideSettings.From(plugin.Configuration);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "BBC TV: couldn't read the plugin's settings");
            }

            plugin.ConfigurationChanged += OnConfigurationChanged;

            // For the CC badge in Now and Next
            string[] Addresses(string server, IReadOnlySet<string> ids) => !plugin.Configuration.RepackageStreams
                ? []
                : ids.Select(id => Feeds.StreamUrl(server + "/BbcLiveTv", id, true, plugin.Configuration.ApiKey)).ToArray();
            LiveSubtitles.ShareChannels("BbcLiveTv", server => Addresses(server, _subtitles.Showable()), server => Addresses(server, _subtitles.Listed()));
        }

        _taskManager.TaskExecuting += OnTaskExecuting;
        _taskManager.TaskCompleted += OnTaskCompleted;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        if (Plugin.Instance is { } plugin)
        {
            plugin.ConfigurationChanged -= OnConfigurationChanged;
        }

        _taskManager.TaskExecuting -= OnTaskExecuting;
        _taskManager.TaskCompleted -= OnTaskCompleted;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _startedRegistration.Dispose();
        _lock.Dispose();
    }

    private void RemoveOldCopies()
    {
        if (Plugin.Instance is not { } plugin)
        {
            return;
        }

        try
        {
            foreach (var version in OldCopies.RemoveFolders(_pluginManager, plugin.Id, plugin.Version, _logger))
            {
                Activity.Add(ActivityKind.Setup, $"Removed the old version {version} from the plugins folder");
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "BBC TV: couldn't remove an old version from the plugins folder");
        }
    }

    private async Task RegisterWhenReadyAsync()
    {
        RemoveOldCopies();
        for (var attempt = 1; attempt <= 30; attempt++)
        {
            // Jellyfin's scheduled tasks (Refresh Guide among them) are only set up once start-up has finished
            if (FindRefreshGuideTask() is not null && await RegisterAsync(attempt == 30).ConfigureAwait(false))
            {
                // Publish which channels work for the other plugins, and have a result for the Duplicates tab
                _ = _duplicates.Start();
                return;
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(10), _lifetime.ApplicationStopping).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>
    /// Makes sure the tuner and guide provider exist and point at this server.
    /// </summary>
    /// <param name="logFailure">Whether to log a failure as an error.</param>
    /// <returns>Whether it worked.</returns>
    public async Task<bool> RegisterAsync(bool logFailure = true)
    {
        var plugin = Plugin.Instance;
        if (plugin is null)
        {
            return false;
        }

        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            var config = plugin.Configuration;
            var liveTv = _configurationManager.GetConfiguration<LiveTvOptions>("livetv");
            if (string.IsNullOrEmpty(config.ApiKey))
            {
                // If the settings were lost, keep the key that Live TV still has: it's part of the channels' addresses,
                // and Jellyfin sees a channel with a new address as a new channel (no favourites or series recordings)
                config.ApiKey = liveTv.TunerHosts.Select(t => KeyFromUrl(t.Url)).FirstOrDefault(k => k is not null)
                    ?? Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
                plugin.SaveConfiguration();
            }

            var baseUrl = _applicationHost.GetApiUrlForLocalAccess(null, false).TrimEnd('/') + "/BbcLiveTv";
            var playlistUrl = $"{baseUrl}/playlist.m3u?key={config.ApiKey}";
            var guideUrl = $"{baseUrl}/guide.xml?key={config.ApiKey}";

            var tuner = liveTv.TunerHosts.FirstOrDefault(t => string.Equals(t.Id, config.TunerHostId, StringComparison.OrdinalIgnoreCase))
                ?? liveTv.TunerHosts.FirstOrDefault(t => string.Equals(t.Type, "m3u", StringComparison.OrdinalIgnoreCase) && (t.Url ?? string.Empty).Contains(PathMarker, StringComparison.OrdinalIgnoreCase));
            // Only a brand new tuner or guide needs a refresh; anything else waits for Refresh Channels
            var created = false;
            if (tuner is null || !string.Equals(tuner.Url, playlistUrl, StringComparison.Ordinal))
            {
                created |= tuner is null;
                tuner ??= new TunerHostInfo
                {
                    Type = "m3u",
                    FriendlyName = TunerName,
                    AllowHWTranscoding = true,
                    AllowFmp4TranscodingContainer = false,
                    AllowStreamSharing = false,
                    TunerCount = 0,
                    ImportFavoritesOnly = false,
                };
                tuner.Url = playlistUrl;
                tuner = await _tunerHostManager.SaveTunerHost(tuner, false).ConfigureAwait(false);
                _logger.LogInformation("BBC TV: set up the M3U tuner at {Url}", baseUrl);
                Activity.Add(ActivityKind.Setup, $"Set the M3U tuner \"{TunerName}\" in Live TV to {baseUrl}/playlist.m3u");
            }

            // The plugin used to be called "BBC iPlayer Live TV" and then "BBC Live TV", so give a tuner it made then the new name
            if (OldTunerNames.Contains(tuner.FriendlyName, StringComparer.Ordinal))
            {
                var oldName = tuner.FriendlyName;
                tuner.FriendlyName = TunerName;
                tuner = await _tunerHostManager.SaveTunerHost(tuner, false).ConfigureAwait(false);
                Activity.Add(ActivityKind.Setup, $"Renamed the tuner \"{oldName}\" to \"{TunerName}\"");
            }

            // Jellyfin turns "Ignore DTS" on for a new tuner, which makes its ffmpeg rebuild the BBC's timestamps
            // (-fflags +igndts+genpts). Some players, such as LG webOS TVs, then pause just after a stream starts.
            // The BBC's timestamps are clean, so keep it off, and keep "Read input at native frame rate" off too.
            // Repackaged streams are plain MPEG-TS, which Jellyfin can share between viewers and buffer, as it does
            // the Pluto TV plugin's (Jellyfin's default for a new tuner)
            if (tuner.IgnoreDts || tuner.ReadAtNativeFramerate || (config.RepackageStreams && !tuner.AllowStreamSharing))
            {
                if (config.RepackageStreams && !tuner.AllowStreamSharing)
                {
                    tuner.AllowStreamSharing = true;
                    Activity.Add(ActivityKind.Setup, $"Turned on \"Allow stream sharing\" on the tuner \"{TunerName}\"");
                }

                tuner.IgnoreDts = false;
                tuner.ReadAtNativeFramerate = false;
                tuner = await _tunerHostManager.SaveTunerHost(tuner, false).ConfigureAwait(false);
                _logger.LogInformation("BBC TV: turned off Ignore DTS and native frame rate reading on the tuner");
                Activity.Add(ActivityKind.Setup, $"Turned off \"Ignore DTS\" and \"Read input at native frame rate\" on the tuner \"{TunerName}\"");
            }

            if (!string.Equals(config.TunerHostId, tuner.Id, StringComparison.Ordinal))
            {
                config.TunerHostId = tuner.Id;
                plugin.SaveConfiguration();
            }

            var listings = liveTv.ListingProviders.FirstOrDefault(l => string.Equals(l.Id, config.ListingsProviderId, StringComparison.OrdinalIgnoreCase))
                ?? liveTv.ListingProviders.FirstOrDefault(l => string.Equals(l.Type, "xmltv", StringComparison.OrdinalIgnoreCase) && (l.Path ?? string.Empty).Contains(PathMarker, StringComparison.OrdinalIgnoreCase));
            if (listings is null
                || !string.Equals(listings.Path, guideUrl, StringComparison.Ordinal)
                || !listings.EnabledTuners.Contains(tuner.Id, StringComparer.OrdinalIgnoreCase))
            {
                created |= listings is null;
                listings ??= new ListingsProviderInfo
                {
                    Type = "xmltv",
                    EnableAllTuners = false,
                    NewsCategories = ["News", "News & Current Affairs"],
                    SportsCategories = ["Sport", "Sports"],
                    KidsCategories = ["Children", "Children's", "CBBC", "CBeebies"],
                    MovieCategories = ["Film", "Films"],
                };
                listings.Path = guideUrl;
                listings.EnabledTuners = [.. listings.EnabledTuners.Where(t => !string.IsNullOrEmpty(t)), tuner.Id];
                listings.EnabledTuners = listings.EnabledTuners.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                listings = await _listingsManager.SaveListingProvider(listings, false, false).ConfigureAwait(false);
                _logger.LogInformation("BBC TV: set up the XMLTV guide at {Url}", baseUrl);
                Activity.Add(ActivityKind.Setup, $"Set the XMLTV guide in Live TV to {baseUrl}/guide.xml");
            }

            if (!string.Equals(config.ListingsProviderId, listings.Id, StringComparison.Ordinal))
            {
                config.ListingsProviderId = listings.Id;
                plugin.SaveConfiguration();
            }

            // An update doesn't touch Jellyfin's channels: they stay as they are until the next refresh
            var version = plugin.Version.ToString();
            if (!string.Equals(config.LastVersion, version, StringComparison.Ordinal))
            {
                Activity.Add(ActivityKind.Setup, $"Updated to version {version}");

                // From 1.18 repackaged channels have .ts addresses, which Jellyfin only picks up on the next refresh
                if (config.RepackageStreams
                    && Version.TryParse(config.LastVersion, out var last)
                    && last < new Version(1, 18)
                    && !(config.PendingChannelChanges ?? []).Contains(DirectStreamChange, StringComparer.Ordinal))
                {
                    config.PendingChannelChanges = [.. config.PendingChannelChanges ?? [], DirectStreamChange];
                }

                config.LastVersion = version;
                plugin.SaveConfiguration();
            }

            if (created)
            {
                DropCachedGuide(listings.Id);
                RefreshGuide();
            }

            if (!_ready)
            {
                _ready = true;
                Activity.Add(ActivityKind.Setup, $"Version {version} started; the tuner and guide are in Live TV");
            }

            return true;
        }
        catch (Exception ex)
        {
            if (logFailure)
            {
                _logger.LogError(ex, "BBC TV: couldn't add the tuner and guide to Live TV. Add them by hand from the plugin's settings page.");
                Activity.Add(ActivityKind.Error, "Couldn't add the tuner and guide to Live TV: " + ex.Message);
            }
            else
            {
                _logger.LogDebug(ex, "BBC TV: couldn't add the tuner and guide to Live TV yet");
            }

            return false;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Gets the plugin's key from the address of its tuner.
    /// </summary>
    /// <param name="url">A tuner's address.</param>
    /// <returns>The key, or <c>null</c> if it isn't this plugin's tuner or has no valid key.</returns>
    public static string? KeyFromUrl(string? url)
    {
        const string Playlist = PathMarker + "playlist.m3u?key=";
        var at = url?.IndexOf(Playlist, StringComparison.OrdinalIgnoreCase) ?? -1;
        return at >= 0 && Guid.TryParseExact(url![(at + Playlist.Length)..], "N", out _) ? url[(at + Playlist.Length)..] : null;
    }

    private void OnConfigurationChanged(object? sender, BasePluginConfiguration e)
    {
        // Saving our own ids from RegisterAsync raises this too; it's harmless as nothing will have changed
        if (_lock.CurrentCount == 0)
        {
            return;
        }

        // Settings saved: note what changed for the Channels tab and leave Jellyfin's channels alone until someone
        // clicks Refresh Channels (or Jellyfin's own Refresh Guide task runs). Still make sure the tuner and guide
        // are in Live TV, but without a refresh.
        if (Plugin.Instance is { } plugin)
        {
            var now = GuideSettings.From(plugin.Configuration);
            var changes = _applied is null ? [] : now.ChangesFrom(_applied);
            _applied = now;
            if (changes.Count > 0)
            {
                Activity.Add(ActivityKind.Info, "Settings saved: " + string.Join(", ", changes) + "; waiting for Refresh Channels");
                plugin.Configuration.PendingChannelChanges = [.. plugin.Configuration.PendingChannelChanges ?? [], .. changes];
                plugin.SaveConfiguration();
            }

            _duplicates.PublishSettings();
        }

        _ = RegisterAsync();
    }

    /// <summary>
    /// Gets a value indicating whether the plugin's tuner is in Jellyfin's Live TV settings.
    /// </summary>
    /// <returns>Whether it is.</returns>
    public bool IsRegistered()
    {
        var config = Plugin.Instance?.Configuration;
        var liveTv = _configurationManager.GetConfiguration<LiveTvOptions>("livetv");
        return liveTv.TunerHosts.Any(t => string.Equals(t.Id, config?.TunerHostId, StringComparison.OrdinalIgnoreCase)
            || (t.Url ?? string.Empty).Contains(PathMarker, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Gets how far the plugin's own refresh task (Refresh Channels, or its 3am run) has got. Jellyfin's Refresh Guide
    /// task isn't shown: it is Jellyfin's, covers every tuner, and has its own progress under Scheduled Tasks.
    /// </summary>
    /// <returns>Whether it's running, how far it has got (percent), whether the plugin started it, and what's happening.</returns>
    public (bool Running, double? Progress, bool ByPlugin, string? Stage) GuideRefreshState()
        => RefreshStatus.Of(_taskManager, ScheduledTasks.RefreshTask.TaskKey, RefreshPhase) is { } status
            ? (true, status.Progress, true, status.Phase)
            : (false, null, true, null);

    /// <summary>
    /// Runs the plugin's refresh task (Refresh BBC TV channels and check streams), as the Pluto TV and Plex TV
    /// plugins' Refresh buttons do. It only runs Jellyfin's Refresh Guide task when "Refresh Jellyfin's guide after
    /// each channel refresh" is on.
    /// </summary>
    /// <returns><c>false</c> if a refresh is already running.</returns>
    public bool RefreshGuideNow()
    {
        var ours = FindPluginRefreshTask();
        if (ours is null || GuideRefreshState().Running)
        {
            return false;
        }

        Activity.Add(ActivityKind.Refresh, "Refresh Channels started from the status page");
        _taskManager.QueueScheduledTask(ours.ScheduledTask, new TaskOptions());
        return true;
    }

    /// <summary>
    /// Fetches the guide from the BBC again and runs Jellyfin's Refresh Guide task, for the plugin's scheduled
    /// channel refresh. A Refresh Guide already running is restarted, so it reads the new guide.
    /// </summary>
    /// <returns><c>false</c> if the guide isn't in Live TV or Jellyfin's Refresh Guide task wasn't found.</returns>
    public bool RefreshGuideFromTask()
    {
        var config = Plugin.Instance?.Configuration;
        var task = FindRefreshGuideTask();
        if (string.IsNullOrEmpty(config?.ListingsProviderId) || task is null)
        {
            return false;
        }

        DropCachedGuide(config.ListingsProviderId);
        if (task.State != TaskState.Idle)
        {
            _taskManager.Cancel(task);
        }

        RefreshGuide();
        return true;
    }

    /// <summary>
    /// Jellyfin keeps a downloaded XMLTV guide for an hour, so drop it to fetch the guide again now.
    /// </summary>
    private void DropCachedGuide(string listingsId)
    {
        var cached = Path.Join(_applicationPaths.CachePath, "xmltv", listingsId + ".xml");
        if (File.Exists(cached))
        {
            File.Delete(cached);
        }
    }

    private IScheduledTaskWorker? FindPluginRefreshTask()
        => _taskManager.ScheduledTasks.FirstOrDefault(t => string.Equals(t.ScheduledTask.Key, ScheduledTasks.RefreshTask.TaskKey, StringComparison.Ordinal));

    private IScheduledTaskWorker? FindRefreshGuideTask()
        => _taskManager.ScheduledTasks.FirstOrDefault(t => string.Equals(t.ScheduledTask.Key, "RefreshGuide", StringComparison.Ordinal));

    private void RefreshGuide()
    {
        var task = FindRefreshGuideTask();
        if (task is not null)
        {
            _refreshQueuedByUs = true;
            _taskManager.QueueScheduledTask(task.ScheduledTask, new TaskOptions());
        }
    }

    private static bool IsRefreshGuide(IScheduledTaskWorker? worker)
        => worker is not null && string.Equals(worker.ScheduledTask.Key, "RefreshGuide", StringComparison.Ordinal);

    // Jellyfin has one Refresh Guide task for every tuner and guide, so other plugins and Jellyfin's own schedule
    // run it too. Log who started it, so a refresh the plugin didn't ask for is easy to tell apart.
    private void OnTaskExecuting(object? sender, GenericEventArgs<IScheduledTaskWorker> e)
    {
        if (!IsRefreshGuide(e.Argument))
        {
            return;
        }

        _refreshRunningByUs = _refreshQueuedByUs;
        _refreshQueuedByUs = false;
        if (!_refreshRunningByUs)
        {
            Activity.Add(ActivityKind.Info, "Jellyfin's Refresh Guide task started, but not by this plugin (another Live TV plugin, Jellyfin's schedule or the dashboard). It reads the channel list again but may use Jellyfin's cached copy of the guide.");
        }
    }

    private void OnTaskCompleted(object? sender, TaskCompletionEventArgs e)
    {
        if (IsRefreshGuide(e.Task))
        {
            _refreshRunningByUs = false;
        }
    }
}
