using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.BbcLiveTv.Status;

/// <summary>
/// Measures CPU use for the status page: the ffmpeg processes Jellyfin runs to play and record the BBC channels
/// (found by the plugin's stream address on their command line), and the whole machine. Both read /proc, so they
/// are only available on Linux (including Docker); elsewhere they report nothing.
/// </summary>
public static partial class CpuMonitor
{
    private static readonly ConcurrentDictionary<int, (DateTime Started, CpuSampler Sampler)> _samplers = new();
    private static readonly object _machineLock = new();
    private static DateTime _machineAt;
    private static (long Busy, long Total)? _machineLast;
    private static double? _machinePercent;

    /// <summary>
    /// Gets the CPU use of the ffmpeg processes playing or recording each BBC channel.
    /// </summary>
    /// <returns>The percent of the whole machine by channel id, or <c>null</c> where processes can't be listed.</returns>
    public static IReadOnlyDictionary<string, double>? ByChannel()
    {
        if (!Directory.Exists("/proc"))
        {
            return null;
        }

        var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<int>();
        try
        {
            foreach (var dir in Directory.EnumerateDirectories("/proc"))
            {
                if (!int.TryParse(Path.GetFileName(dir), NumberStyles.None, CultureInfo.InvariantCulture, out var pid))
                {
                    continue;
                }

                string commandLine;
                try
                {
                    commandLine = Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(dir, "cmdline"))).Replace('\0', ' ');
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                var match = StreamUrl().Match(commandLine);
                if (!match.Success || !commandLine.Contains("ffmpeg", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var percent = ProcessPercent(pid);
                if (percent is null)
                {
                    continue;
                }

                seen.Add(pid);
                var channel = match.Groups[1].Value;
                result[channel] = (result.TryGetValue(channel, out var sum) ? sum : 0) + percent.Value;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        foreach (var pid in _samplers.Keys.Where(p => !seen.Contains(p)).ToList())
        {
            _samplers.TryRemove(pid, out _);
        }

        return result;
    }

    /// <summary>
    /// Gets the CPU use of the whole machine, all cores together, from /proc/stat.
    /// </summary>
    /// <returns>The percent, or <c>null</c> where /proc/stat isn't there.</returns>
    public static double? MachinePercent()
    {
        lock (_machineLock)
        {
            if (_machinePercent is not null && (DateTime.UtcNow - _machineAt).TotalSeconds < 2)
            {
                return _machinePercent;
            }

            try
            {
                var line = File.ReadLines("/proc/stat").FirstOrDefault(l => l.StartsWith("cpu ", StringComparison.Ordinal));
                if (line is null)
                {
                    return null;
                }

                // cpu user nice system idle iowait irq softirq steal ...
                var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1)
                    .Select(v => long.Parse(v, CultureInfo.InvariantCulture)).ToArray();
                var total = fields.Take(Math.Min(fields.Length, 8)).Sum();
                var idle = fields[3] + (fields.Length > 4 ? fields[4] : 0);
                var now = (Busy: total - idle, Total: total);
                var percent = _machineLast is { } last && now.Total > last.Total
                    ? 100.0 * (now.Busy - last.Busy) / (now.Total - last.Total)
                    : now.Total > 0 ? 100.0 * now.Busy / now.Total : 0;
                _machineLast = now;
                _machineAt = DateTime.UtcNow;
                _machinePercent = Math.Clamp(percent, 0, 100);
                return _machinePercent;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or OverflowException or IndexOutOfRangeException)
            {
                return null;
            }
        }
    }

    private static double? ProcessPercent(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            var started = process.StartTime.ToUniversalTime();
            var entry = _samplers.AddOrUpdate(
                pid,
                _ => (started, NewSampler(pid, started)),
                (_, old) => old.Started == started ? old : (started, NewSampler(pid, started)));
            return entry.Sampler.Percent();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return null;
        }
    }

    private static CpuSampler NewSampler(int pid, DateTime started)
        => new(
            () =>
            {
                using var process = Process.GetProcessById(pid);
                return process.TotalProcessorTime;
            },
            started);

    [GeneratedRegex(@"/BbcLiveTv/(?:stream|live)/([A-Za-z0-9-]+)\.(?:m3u8|ts)", RegexOptions.CultureInvariant)]
    private static partial Regex StreamUrl();
}
