using System;

namespace Jellyfin.Plugin.BbcLiveTv.Status;

/// <summary>
/// Works out a process's CPU use from its total CPU time, as a percent of the whole machine (all cores together, so
/// 100% means every core busy). Between two readings it uses the change since the last one; the first reading is the
/// average since the process started. Readings closer than 2 seconds reuse the last value.
/// </summary>
public sealed class CpuSampler
{
    private readonly Func<TimeSpan> _cpuTime;
    private readonly object _lock = new();
    private DateTime _lastAt;
    private TimeSpan _lastCpu;
    private double? _lastPercent;

    /// <summary>
    /// Initializes a new instance of the <see cref="CpuSampler"/> class.
    /// </summary>
    /// <param name="cpuTime">Reads the process's total CPU time.</param>
    /// <param name="startedUtc">When the process started.</param>
    public CpuSampler(Func<TimeSpan> cpuTime, DateTime startedUtc)
    {
        _cpuTime = cpuTime;
        _lastAt = startedUtc;
        _lastCpu = TimeSpan.Zero;
    }

    /// <summary>
    /// Gets the process's CPU use.
    /// </summary>
    /// <returns>The percent of the whole machine.</returns>
    public double Percent()
    {
        lock (_lock)
        {
            var now = DateTime.UtcNow;
            if (_lastPercent is not null && (now - _lastAt).TotalSeconds < 2)
            {
                return _lastPercent.Value;
            }

            var cpu = _cpuTime();
            var wall = (now - _lastAt).TotalSeconds;
            var used = (cpu - _lastCpu).TotalSeconds;
            var percent = wall <= 0 ? 0 : Math.Clamp(used / wall / Environment.ProcessorCount * 100, 0, 100);
            _lastAt = now;
            _lastCpu = cpu;
            _lastPercent = percent;
            return percent;
        }
    }
}
