using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace Jellyfin.Plugin.BbcLiveTv.Bbc;

/// <summary>
/// Remembers when each channel's stream was last opened from the BBC and whether it worked, for the status page.
/// </summary>
public sealed class StreamStats
{
    private readonly ConcurrentDictionary<string, ChannelStats> _stats = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Records a stream being opened.
    /// </summary>
    /// <param name="channelId">The channel's id.</param>
    /// <param name="error">Why it failed, or <c>null</c> if it worked.</param>
    public void Record(string channelId, string? error)
    {
        _stats.AddOrUpdate(
            channelId,
            _ => new ChannelStats(DateTime.UtcNow, error is null ? 1 : 0, error is null ? 0 : 1, error, error is null ? null : DateTime.UtcNow),
            (_, old) => error is null
                ? old with { LastOpened = DateTime.UtcNow, Opens = old.Opens + 1 }
                : old with { LastOpened = DateTime.UtcNow, Failures = old.Failures + 1, LastError = error, LastErrorAt = DateTime.UtcNow });
    }

    /// <summary>
    /// Gets the stats for every channel opened since Jellyfin started.
    /// </summary>
    /// <returns>The stats by channel id.</returns>
    public IReadOnlyDictionary<string, ChannelStats> Snapshot() => new Dictionary<string, ChannelStats>(_stats, StringComparer.OrdinalIgnoreCase);
}
