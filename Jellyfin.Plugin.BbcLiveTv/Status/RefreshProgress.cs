using System;

namespace Jellyfin.Plugin.BbcLiveTv.Status;

/// <summary>
/// Turns Refresh Channels into one progress bar that only goes forward. Jellyfin's Refresh Guide task reports 0 to
/// 100% while it loads every tuner's channels and programmes (Pluto TV's and Plex TV's too), then 0 to 100% again
/// while it removes old channels, and again while it removes old programmes, so its own figure jumps back twice.
/// </summary>
public sealed class RefreshProgress
{
    /// <summary>
    /// The share of the bar for fetching the BBC guide, before Jellyfin's task starts.
    /// </summary>
    public const double FetchShare = 20;

    private static readonly string[] _stages =
    [
        "Jellyfin is loading the channels and programmes of all its tuners",
        "Jellyfin is removing channels that have gone",
        "Jellyfin is removing old programmes",
    ];

    private readonly object _lock = new();
    private int _stage;
    private double _last = -1;
    private double _shown;
    private double _start;

    /// <summary>
    /// Gets the percent the bar shows now.
    /// </summary>
    public double Current
    {
        get
        {
            lock (_lock)
            {
                return _shown;
            }
        }
    }

    /// <summary>
    /// Starts again from nothing, for a new Refresh Channels.
    /// </summary>
    public void Reset()
    {
        lock (_lock)
        {
            _stage = 0;
            _last = -1;
            _shown = 0;
            _start = 0;
        }
    }

    /// <summary>
    /// Notes that Jellyfin's Refresh Guide task has started.
    /// </summary>
    /// <param name="afterFetch">Whether it follows the plugin's guide fetch (Refresh Channels), which had the first part of the bar.</param>
    public void JellyfinStarted(bool afterFetch)
    {
        lock (_lock)
        {
            _stage = 0;
            _last = -1;
            _start = afterFetch ? FetchShare : 0;
            _shown = afterFetch ? Math.Max(_shown, FetchShare) : 0;
        }
    }

    /// <summary>
    /// Gets the bar while the plugin's own refresh task runs (stream and duplicate check, BBC guide fetch).
    /// </summary>
    /// <param name="taskPercent">How far the task has got, 0 to 100.</param>
    /// <param name="share">The share of the bar the task has: all of it when Jellyfin's Refresh Guide won't follow.</param>
    /// <returns>The bar's percent and what is happening.</returns>
    public (double Percent, string Stage) Plugin(double taskPercent, double share = FetchShare)
    {
        lock (_lock)
        {
            _shown = Math.Max(_shown, Math.Clamp(taskPercent, 0, 100) * share / 100);
            return (_shown, "Checking the streams and fetching the BBC guide");
        }
    }

    /// <summary>
    /// Gets the bar from Jellyfin's Refresh Guide task's own progress.
    /// </summary>
    /// <param name="jellyfinPercent">The task's progress, 0 to 100, as Jellyfin reports it.</param>
    /// <returns>The bar's percent and what is happening.</returns>
    public (double Percent, string Stage) Jellyfin(double jellyfinPercent)
    {
        lock (_lock)
        {
            var raw = Math.Clamp(jellyfinPercent, 0, 100);

            // A clear drop means Jellyfin has moved on to its next clean-up pass
            if (_last >= 0 && raw + 5 < _last && _stage < _stages.Length - 1)
            {
                _stage++;
            }

            _last = raw;

            // Loading takes most of the time; the two clean-up passes share the last tenth
            var mapped = _stage switch
            {
                0 => _start + (raw * (90 - _start) / 100),
                1 => 90 + (raw * 0.02),
                _ => 92 + (raw * 0.08),
            };
            _shown = Math.Max(_shown, Math.Min(mapped, 100));
            return (_shown, _stages[_stage]);
        }
    }
}
