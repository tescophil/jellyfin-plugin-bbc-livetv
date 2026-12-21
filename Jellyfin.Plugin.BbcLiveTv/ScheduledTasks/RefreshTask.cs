using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.BbcLiveTv.Bbc;
using Jellyfin.Plugin.BbcLiveTv.Status;
using MediaBrowser.Model.Tasks;

namespace Jellyfin.Plugin.BbcLiveTv.ScheduledTasks;

/// <summary>
/// Keeps the tuner and guide in Live TV, checks which channels stream and which are duplicates, then (when
/// "Refresh Jellyfin's guide after each channel refresh" is on) sends Jellyfin the channel list and guide again.
/// Runs at startup and every day at 3am, like the Pluto TV and Plex TV plugins' refresh tasks.
/// </summary>
public class RefreshTask : IScheduledTask
{
    private readonly LiveTvRegistration _registration;
    private readonly DuplicateCheck _duplicates;

    /// <summary>
    /// Initializes a new instance of the <see cref="RefreshTask"/> class.
    /// </summary>
    /// <param name="registration">The Live TV registration.</param>
    /// <param name="duplicates">The duplicate check.</param>
    public RefreshTask(LiveTvRegistration registration, DuplicateCheck duplicates)
    {
        _registration = registration;
        _duplicates = duplicates;
    }

    /// <inheritdoc />
    public string Name => "Refresh BBC Live TV channels and check streams";

    /// <inheritdoc />
    public string Key => "BbcLiveTvRefresh";

    /// <inheritdoc />
    public string Description =>
        "Checks that each BBC channel is streaming, leaves out channels another tuner already has, then refreshes Jellyfin's channels and guide.";

    /// <inheritdoc />
    public string Category => "Live TV";

    /// <inheritdoc />
    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(progress);

        // Jellyfin answers 503 until start-up has finished, so at startup this can fail; the registration's own
        // retries then add the tuner and guide
        await _registration.RegisterAsync(false).ConfigureAwait(false);
        progress.Report(10);

        await _duplicates.Start().WaitAsync(cancellationToken).ConfigureAwait(false);
        progress.Report(80);

        if (Plugin.Instance?.Configuration.RefreshJellyfinGuide != true)
        {
            Activity.Add(ActivityKind.Refresh, "Scheduled channel refresh: streams and duplicates checked; Jellyfin's guide left alone (the setting is off)");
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
}
