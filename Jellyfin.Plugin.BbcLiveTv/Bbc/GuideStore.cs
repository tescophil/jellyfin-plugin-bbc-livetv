using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.BbcLiveTv.Configuration;
using Jellyfin.Plugin.BbcLiveTv.Status;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.BbcLiveTv.Bbc;

/// <summary>
/// The guide, fetched from iPlayer during the channel refresh (the plugin's scheduled task or Refresh Channels) and
/// saved, so Jellyfin's request for guide.xml is answered from the saved copy, as the Pluto TV and Plex TV plugins do.
/// Kept in guide.json in the plugin's data folder so it survives a restart.
/// </summary>
public sealed class GuideStore : IDisposable
{
    private readonly BbcClient _bbc;
    private readonly ILogger<GuideStore> _logger;
    private readonly string? _path;
    private readonly object _lock = new();
    private readonly SemaphoreSlim _run = new(1, 1);
    private Saved? _saved;
    private bool _loaded;

    /// <summary>
    /// Initializes a new instance of the <see cref="GuideStore"/> class.
    /// </summary>
    /// <param name="bbc">The BBC client.</param>
    /// <param name="logger">Instance of the <see cref="ILogger{GuideStore}"/> interface.</param>
    public GuideStore(BbcClient bbc, ILogger<GuideStore> logger)
        : this(bbc, logger, Plugin.Instance is { } plugin ? Path.Combine(plugin.DataFolderPath, "guide.json") : null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="GuideStore"/> class.
    /// </summary>
    /// <param name="bbc">The BBC client.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="path">The file to keep the guide in, or <c>null</c> to keep it in memory only.</param>
    public GuideStore(BbcClient bbc, ILogger<GuideStore> logger, string? path)
    {
        _bbc = bbc;
        _logger = logger;
        _path = path;
    }

    /// <summary>
    /// Gets a value indicating whether the guide is being fetched.
    /// </summary>
    public bool IsRunning => _run.CurrentCount == 0;

    /// <summary>
    /// Gets how far the fetch running now has got, 0 to 100.
    /// </summary>
    public double Progress { get; private set; }

    /// <summary>
    /// Gets the last fetch, or <c>null</c> if the guide has never been fetched.
    /// </summary>
    public GuideRun? Last => Load()?.Run;

    /// <summary>
    /// Gets the number of hours ahead the guide covers for a setting (0 is everything iPlayer has, about 7 days).
    /// </summary>
    /// <param name="config">The plugin's settings.</param>
    /// <returns>The hours.</returns>
    public static int Hours(PluginConfiguration config) => config.GuideHours > 0 ? config.GuideHours : 7 * 24;

    /// <inheritdoc />
    public void Dispose() => _run.Dispose();

    /// <summary>
    /// Fetches the guide for every channel that's turned on, covering the guide hours set now, and saves it.
    /// Waits for a fetch that's already running instead of starting another.
    /// </summary>
    /// <param name="config">The plugin's settings.</param>
    /// <param name="progress">Reports progress, 0 to 100.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The fetch.</returns>
    public async Task<GuideRun> UpdateAsync(PluginConfiguration config, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (!await _run.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            // Another refresh is fetching it: wait for that one and use its result
            await _run.WaitAsync(cancellationToken).ConfigureAwait(false);
            _run.Release();
            return Last ?? await UpdateAsync(config, progress, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            Progress = 0;
            var started = DateTime.UtcNow;
            var hours = Hours(config);
            var channels = Feeds.EnabledChannels(config).ToList();
            var done = 0;
            void OnChannel()
            {
                Progress = 100.0 * Interlocked.Increment(ref done) / Math.Max(1, channels.Count);
                progress?.Report(Progress);
            }

            var fetched = await FetchAsync(channels, hours, true, OnChannel, cancellationToken).ConfigureAwait(false);

            var programmes = fetched.Sum(s => s.Value.Count);
            var empty = channels.Where(c => fetched[c.Id].Count == 0).ToList();
            var seconds = (DateTime.UtcNow - started).TotalSeconds;
            var run = new GuideRun(DateTime.UtcNow, channels.Count, programmes, hours, seconds, empty.Select(c => c.Id).ToList());
            Store(new Saved(run, fetched));

            var message = string.Create(CultureInfo.InvariantCulture, $"Fetched and saved the guide: {channels.Count} channels, {programmes} programmes over {hours} hours ({seconds:0.#}s)")
                + (empty.Count == 0 ? string.Empty : "; no programmes for " + string.Join(", ", empty.Select(c => c.Name)));
            Activity.Add(empty.Count == 0 ? ActivityKind.Refresh : ActivityKind.Warning, message);
            return run;
        }
        finally
        {
            Progress = 100;
            _run.Release();
        }
    }

    /// <summary>
    /// Gets the saved guide for some channels, for Jellyfin's guide.xml request. A channel that isn't in the saved
    /// guide (the guide has never been fetched, or the channel was turned on since) is fetched now and saved.
    /// </summary>
    /// <param name="channels">The channels.</param>
    /// <param name="config">The plugin's settings.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>Each channel's programmes.</returns>
    public async Task<IReadOnlyList<(BbcChannel Channel, IReadOnlyList<BbcProgramme> Programmes)>> ForGuideAsync(IReadOnlyList<BbcChannel> channels, PluginConfiguration config, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(channels);
        ArgumentNullException.ThrowIfNull(config);
        var saved = Load();
        var missing = channels.Where(c => saved is null || !saved.Channels.ContainsKey(c.Id)).ToList();
        if (missing.Count > 0)
        {
            var hours = saved?.Run.Hours ?? Hours(config);
            var fetched = await FetchAsync(missing, hours, false, null, cancellationToken).ConfigureAwait(false);
            lock (_lock)
            {
                var all = new Dictionary<string, List<BbcProgramme>>(_saved?.Channels ?? new(), StringComparer.OrdinalIgnoreCase);
                foreach (var (id, programmes) in fetched)
                {
                    all[id] = programmes;
                }

                var run = _saved?.Run ?? new GuideRun(DateTime.UtcNow, channels.Count, all.Sum(a => a.Value.Count), hours, 0, []);
                saved = new Saved(run, all);
            }

            Store(saved);
            Activity.Add(ActivityKind.Info, "Fetched the guide now for " + string.Join(", ", missing.Select(c => c.Name)) + ", as it wasn't in the saved guide");
        }

        // Leave out programmes that have finished, keeping the last couple of hours as iPlayer's own guide does
        var from = DateTime.UtcNow.AddHours(-2);
        return channels
            .Select(c => (c, (IReadOnlyList<BbcProgramme>)(saved!.Channels.TryGetValue(c.Id, out var p) ? p.Where(x => x.End > from).ToList() : [])))
            .ToList();
    }

    private async Task<Dictionary<string, List<BbcProgramme>>> FetchAsync(IReadOnlyList<BbcChannel> channels, int hours, bool fresh, Action? onChannel, CancellationToken cancellationToken)
    {
        var start = DateTime.UtcNow.AddHours(-2);
        var end = DateTime.UtcNow.AddHours(hours);
        using var limiter = new SemaphoreSlim(4);
        var schedules = await Task.WhenAll(channels.Select(async channel =>
        {
            await limiter.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var programmes = await _bbc.GetScheduleAsync(channel, start, end, cancellationToken, fresh).ConfigureAwait(false);
                onChannel?.Invoke();
                return (channel.Id, Programmes: programmes.ToList());
            }
            finally
            {
                limiter.Release();
            }
        })).ConfigureAwait(false);

        return schedules.ToDictionary(s => s.Id, s => s.Programmes, StringComparer.OrdinalIgnoreCase);
    }

    private Saved? Load()
    {
        lock (_lock)
        {
            if (_loaded)
            {
                return _saved;
            }

            _loaded = true;
            if (_path is null || !File.Exists(_path))
            {
                return null;
            }

            try
            {
                _saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(_path));
                if (_saved is not null)
                {
                    _saved = _saved with { Channels = new Dictionary<string, List<BbcProgramme>>(_saved.Channels, StringComparer.OrdinalIgnoreCase) };
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "BBC Live TV: couldn't read the saved guide {Path}; it will be fetched again", _path);
            }

            return _saved;
        }
    }

    private void Store(Saved saved)
    {
        lock (_lock)
        {
            _saved = saved;
            _loaded = true;
            if (_path is null)
            {
                return;
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                var tmp = _path + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(saved));
                File.Move(tmp, _path, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "BBC Live TV: couldn't save the guide to {Path}", _path);
            }
        }
    }

    /// <summary>
    /// The saved guide.
    /// </summary>
    /// <param name="Run">The fetch that saved it.</param>
    /// <param name="Channels">Each channel's programmes, by channel id.</param>
    private sealed record Saved(GuideRun Run, Dictionary<string, List<BbcProgramme>> Channels);
}
