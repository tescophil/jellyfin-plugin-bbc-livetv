using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.BbcLiveTv.Status;
using Jellyfin.Plugin.Shared.Subtitles;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.BbcLiveTv.Bbc;

/// <summary>
/// Finds out which BBC channels send subtitles, for the Channels tab.
/// </summary>
public sealed class SubtitleCheck
{
    private readonly BbcClient _bbc;
    private readonly SubtitleStore _store;
    private readonly ILogger<SubtitleCheck> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="SubtitleCheck"/> class.
    /// </summary>
    /// <param name="bbc">The BBC client.</param>
    /// <param name="store">Where the results are kept.</param>
    /// <param name="logger">Instance of the <see cref="ILogger{SubtitleCheck}"/> interface.</param>
    public SubtitleCheck(BbcClient bbc, SubtitleStore store, ILogger<SubtitleCheck> logger)
    {
        _bbc = bbc;
        _store = store;
        _logger = logger;
    }

    /// <summary>
    /// Checks the given channels. A channel that can't be read keeps its last result.
    /// </summary>
    /// <param name="channels">The channels.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task.</returns>
    public async Task RunAsync(IReadOnlyCollection<BbcChannel> channels, CancellationToken cancellationToken)
    {
        var scans = new ConcurrentDictionary<string, SubtitleScan>(StringComparer.OrdinalIgnoreCase);
        var notes = new ConcurrentDictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        using var limiter = new SemaphoreSlim(4);
        await Task.WhenAll(channels.Select(async channel =>
        {
            await limiter.WaitAsync(cancellationToken).ConfigureAwait(false);
            var scan = new SubtitleScan();
            try
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                limit.CancelAfter(TimeSpan.FromSeconds(30));
                (scan, notes[channel.Id]) = await _bbc.ScanSubtitlesAsync(channel, limit.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogDebug(ex, "BBC TV: couldn't check {Channel} for subtitles", channel.Name);
            }
            finally
            {
                scans[channel.Id] = scan;
                limiter.Release();
            }
        })).ConfigureAwait(false);

        _store.Update(scans, DateTime.UtcNow);
        Activity.Add(ActivityKind.Refresh, _store.Summary(channels.Select(c => c.Id)));
        if (channels.FirstOrDefault(c => scans[c.Id].Example is not null) is { } example)
        {
            Activity.Add(ActivityKind.Info, "Subtitle track as listed: " + scans[example.Id].Example, example.Name);
        }

        foreach (var (channel, message) in SubtitleScan.TextReport(channels.Select(c => (c.Name, scans[c.Id]))).Where(r => r.Channel is not null))
        {
            Activity.Add(ActivityKind.Info, message, channel);
        }

        var unknown = channels.Where(c => !scans[c.Id].Looked).Select(c => c.Name).ToList();
        if (unknown.Count > 0)
        {
            Activity.Add(ActivityKind.Warning, "Couldn't check for subtitles, as the DASH stream couldn't be read: " + string.Join(", ", unknown));
        }

        // What the BBC sends for one channel; the others are the same
        if (channels.FirstOrDefault(c => notes.ContainsKey(c.Id)) is { } first)
        {
            foreach (var note in notes[first.Id])
            {
                Activity.Add(ActivityKind.Info, note, first.Name);
            }
        }
    }
}
