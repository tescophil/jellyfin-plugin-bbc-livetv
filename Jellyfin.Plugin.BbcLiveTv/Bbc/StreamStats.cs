using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Jellyfin.Plugin.BbcLiveTv.Bbc;

/// <summary>
/// Remembers when each channel's stream was last opened from the BBC, how many times, and whether it worked, for the
/// status page. Kept in stream-stats.json in the plugin's data folder so the counts survive a restart.
/// </summary>
public sealed class StreamStats
{
    /// <summary>
    /// Opens of the same channel closer together than this count once: Jellyfin can open a stream more than once
    /// as it starts playing it.
    /// </summary>
    private static readonly TimeSpan _sameStream = TimeSpan.FromSeconds(30);

    private readonly object _lock = new();
    private readonly string? _path;
    private Dictionary<string, ChannelStats>? _stats;

    /// <summary>
    /// Initializes a new instance of the <see cref="StreamStats"/> class, kept in the plugin's data folder.
    /// </summary>
    public StreamStats()
        : this(Plugin.Instance is { } plugin ? Path.Combine(plugin.DataFolderPath, "stream-stats.json") : null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="StreamStats"/> class.
    /// </summary>
    /// <param name="path">The file to keep them in, or <c>null</c> to keep them in memory only.</param>
    public StreamStats(string? path)
    {
        _path = path;
    }

    /// <summary>
    /// Raised after a channel's stats change (a new stream or a failure), outside the lock.
    /// </summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Records a stream being opened.
    /// </summary>
    /// <param name="channelId">The channel's id.</param>
    /// <param name="error">Why it failed, or <c>null</c> if it worked.</param>
    /// <returns><c>true</c> if this is a new stream, <c>false</c> if it's Jellyfin opening one it has just opened.</returns>
    public bool Record(string channelId, string? error)
    {
        var isNew = RecordLocked(channelId, error);
        if (isNew)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return isNew;
    }

    private bool RecordLocked(string channelId, string? error)
    {
        lock (_lock)
        {
            var all = Loaded();
            var now = DateTime.UtcNow;
            all.TryGetValue(channelId, out var old);
            bool isNew;
            if (error is not null)
            {
                isNew = true;
                all[channelId] = old is null
                    ? new ChannelStats(now, 0, 1, error, now)
                    : old with { Failures = old.Failures + 1, LastError = error, LastErrorAt = now };
            }
            else if (old is null)
            {
                isNew = true;
                all[channelId] = new ChannelStats(now, 1, 0, null, null);
            }
            else
            {
                isNew = old.Opens == 0 || now - old.LastOpened > _sameStream || old.LastErrorAt > old.LastOpened;
                all[channelId] = isNew ? old with { LastOpened = now, Opens = old.Opens + 1 } : old;
            }

            if (isNew)
            {
                Save();
            }

            return isNew;
        }
    }

    /// <summary>
    /// Gets the stats for every channel.
    /// </summary>
    /// <returns>The stats by channel id.</returns>
    public IReadOnlyDictionary<string, ChannelStats> Snapshot()
    {
        lock (_lock)
        {
            return new Dictionary<string, ChannelStats>(Loaded(), StringComparer.OrdinalIgnoreCase);
        }
    }

    private Dictionary<string, ChannelStats> Loaded()
    {
        if (_stats is not null)
        {
            return _stats;
        }

        _stats = new Dictionary<string, ChannelStats>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (_path is not null && File.Exists(_path))
            {
                var read = JsonSerializer.Deserialize<Dictionary<string, ChannelStats>>(File.ReadAllText(_path));
                foreach (var (key, value) in read ?? [])
                {
                    _stats[key] = value;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            Status.Activity.Add(Status.ActivityKind.Warning, "Couldn't read the stream statistics, so they start again: " + ex.Message);
        }

        return _stats;
    }

    private void Save()
    {
        if (_path is null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_stats));
            File.Move(temp, _path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status.Activity.Add(Status.ActivityKind.Warning, "Couldn't save the stream statistics: " + ex.Message);
        }
    }
}
