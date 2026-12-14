using System;
using System.Collections.Generic;
using System.Linq;

namespace Jellyfin.Plugin.BbcLiveTv.Status;

/// <summary>
/// The last 1000 things the plugin did (tuner set up, guide built, streams opened, problems), kept in memory for the
/// Log tab of the status page.
/// </summary>
public static class Activity
{
    /// <summary>
    /// How many entries are kept.
    /// </summary>
    public const int Capacity = 1000;

    private static readonly LinkedList<ActivityEntry> _entries = new();
    private static readonly object _lock = new();
    private static long _nextId = 1;

    /// <summary>
    /// Adds an entry.
    /// </summary>
    /// <param name="kind">What kind of thing it's about.</param>
    /// <param name="message">What happened.</param>
    /// <param name="channel">The channel it's about, if any.</param>
    public static void Add(ActivityKind kind, string message, string? channel = null)
    {
        lock (_lock)
        {
            _entries.AddLast(new ActivityEntry(_nextId++, DateTime.UtcNow, kind, channel ?? string.Empty, message));
            while (_entries.Count > Capacity)
            {
                _entries.RemoveFirst();
            }
        }
    }

    /// <summary>
    /// Gets the entries newer than the given one, oldest first.
    /// </summary>
    /// <param name="afterId">The last entry already seen, or 0.</param>
    /// <returns>The entries.</returns>
    public static IReadOnlyList<ActivityEntry> Since(long afterId)
    {
        lock (_lock)
        {
            return _entries.Where(e => e.Id > afterId).ToList();
        }
    }

    /// <summary>
    /// Empties the log.
    /// </summary>
    public static void Clear()
    {
        lock (_lock)
        {
            _entries.Clear();
        }
    }
}
