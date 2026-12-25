using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.BbcLiveTv.Bbc;
using Jellyfin.Plugin.BbcLiveTv.Status;
using Jellyfin.Plugin.Shared.Guide;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.BbcLiveTv.ScheduledTasks;

/// <summary>
/// Keeps the tuner and guide in Live TV, checks which channels stream and which are duplicates, fetches and saves the
/// guide, then (when
/// "Refresh Jellyfin's guide after each channel refresh" is on) sends Jellyfin the channel list and guide again.
/// Runs at startup and every day at 3am, like the Pluto TV and Plex TV plugins' refresh tasks.
/// </summary>
public class RefreshTask : IScheduledTask
{
    /// <summary>
    /// The task's key.
    /// </summary>
    public const string TaskKey = "BbcLiveTvRefresh";

    private readonly LiveTvRegistration _registration;
    private readonly DuplicateCheck _duplicates;
    private readonly GuideStore _guide;
    private readonly SubtitleCheck _subtitles;
    private readonly ILibraryManager _library;
    private readonly IConfigurationManager _config;
    private readonly ILogger<RefreshTask> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="RefreshTask"/> class.
    /// </summary>
    /// <param name="registration">The Live TV registration.</param>
    /// <param name="duplicates">The duplicate check.</param>
    /// <param name="guide">The saved guide.</param>
    /// <param name="subtitles">The subtitle check.</param>
    /// <param name="library">Instance of the <see cref="ILibraryManager"/> interface.</param>
    /// <param name="config">Instance of the <see cref="IConfigurationManager"/> interface.</param>
    /// <param name="logger">Instance of the <see cref="ILogger{RefreshTask}"/> interface.</param>
    public RefreshTask(
        LiveTvRegistration registration,
        DuplicateCheck duplicates,
        GuideStore guide,
        SubtitleCheck subtitles,
        ILibraryManager library,
        IConfigurationManager config,
        ILogger<RefreshTask> logger)
    {
        _subtitles = subtitles;
        _library = library;
        _config = config;
        _logger = logger;
        _guide = guide;
        _registration = registration;
        _duplicates = duplicates;
    }

    /// <inheritdoc />
    public string Name => "Refresh BBC TV channels and check streams";

    /// <inheritdoc />
    public string Key => TaskKey;

    /// <inheritdoc />
    public string Description =>
        "Checks that each BBC channel is streaming, leaves out channels another tuner already has, fetches the guide, then refreshes Jellyfin's channels and guide.";

    /// <inheritdoc />
    public string Category => "Live TV";

    /// <inheritdoc />
    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(progress);
        try
        {
            await RunAsync(progress, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _registration.RefreshPhase = null;
        }
    }

    private async Task RunAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        // Jellyfin answers 503 until start-up has finished, so at startup this can fail; the registration's own
        // retries then add the tuner and guide
        await _registration.RegisterAsync(false).ConfigureAwait(false);
        progress.Report(10);

        _registration.RefreshPhase = "Checking streams";
        await _duplicates.Start().WaitAsync(cancellationToken).ConfigureAwait(false);
        progress.Report(40);

        // Fetch the guide now and save it, so Jellyfin's guide.xml request is answered from the saved copy
        var config = Plugin.Instance?.Configuration ?? new Configuration.PluginConfiguration();
        _registration.RefreshPhase = "Looking for subtitles";
        await _subtitles.RunAsync(Feeds.EnabledChannels(config).ToList(), cancellationToken).ConfigureAwait(false);
        progress.Report(50);
        _registration.RefreshPhase = "Downloading the TV guide";
        await _guide.UpdateAsync(config, new Scaled(progress, 50, 0.45), cancellationToken).ConfigureAwait(false);
        progress.Report(95);

        // Before Jellyfin's guide refresh, which would delete them one at a time
        _registration.RefreshPhase = "Clearing ended programmes";
        await EndedProgrammes.ClearAsync(_library, _config, "/BbcLiveTv/playlist.m3u", _logger, m => Activity.Add(ActivityKind.Refresh, m), cancellationToken).ConfigureAwait(false);

        if (!config.RefreshJellyfinGuide)
        {
            Activity.Add(ActivityKind.Refresh, "Scheduled channel refresh: streams and duplicates checked and the guide saved; Jellyfin's guide left alone (the setting is off)");
        }
        else if (_registration.RefreshGuideFromTask())
        {
            Activity.Add(ActivityKind.Refresh, "Scheduled channel refresh: asked Jellyfin to refresh its channels and guide");
        }
        else
        {
            Activity.Add(ActivityKind.Info, "Scheduled channel refresh: the guide isn't in Live TV yet, so Jellyfin's guide wasn't refreshed");
        }

        progress.Report(100);
    }

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        yield return new TaskTriggerInfo { Type = TaskTriggerInfoType.StartupTrigger };
        yield return new TaskTriggerInfo
        {
            Type = TaskTriggerInfoType.DailyTrigger,
            TimeOfDayTicks = TimeSpan.FromHours(3).Ticks
        };
    }

    /// <summary>Reports a stage's 0-100 progress as its share of the whole task.</summary>
    private sealed class Scaled : IProgress<double>
    {
        private readonly IProgress<double> _inner;
        private readonly double _start;
        private readonly double _share;

        public Scaled(IProgress<double> inner, double start, double share)
        {
            _inner = inner;
            _start = start;
            _share = share;
        }

        public void Report(double value) => _inner.Report(_start + (value * _share));
    }
}
