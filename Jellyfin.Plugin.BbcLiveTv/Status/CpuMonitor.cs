using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.Shared.Cpu;

namespace Jellyfin.Plugin.BbcLiveTv.Status;

/// <summary>
/// Finds the ffmpeg processes that fetch the BBC channels, for the status page. They have the plugin's stream address on
/// their command line, which can only be read on Linux (including Docker).
/// </summary>
public static partial class CpuMonitor
{
    /// <summary>
    /// Gets the CPU use of the ffmpeg processes fetching each BBC channel.
    /// </summary>
    /// <param name="reading">The CPU reading.</param>
    /// <returns>The percent of the whole machine by channel id, or <c>null</c> where command lines can't be read.</returns>
    public static IReadOnlyDictionary<string, double>? FeedByChannel(CpuReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);
        if (reading.Ready && reading.Machine is null)
        {
            return null;
        }

        return reading.Ffmpegs
            .Select(f => (Match: StreamUrl().Match(f.CommandLine), f.Percent))
            .Where(f => f.Match.Success)
            .GroupBy(f => f.Match.Groups[1].Value, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Sum(f => f.Percent), StringComparer.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"/BbcLiveTv/(?:stream|live)/([A-Za-z0-9-]+)\.(?:m3u8|ts)", RegexOptions.CultureInvariant)]
    private static partial Regex StreamUrl();
}
