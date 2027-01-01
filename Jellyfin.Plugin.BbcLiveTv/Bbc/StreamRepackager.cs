using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Shared.Picture;
using Jellyfin.Plugin.Shared.Streaming;
using MediaBrowser.Controller.MediaEncoding;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.BbcLiveTv.Bbc;

/// <summary>
/// Turns a BBC HLS stream into one continuous MPEG-TS byte stream with Jellyfin's own ffmpeg, the way the Pluto TV
/// plugin serves its channels.
/// </summary>
/// <remarks>
/// Given the BBC's HLS playlist, Jellyfin's ffmpeg follows it itself, and some players (LG webOS TVs) pause a few
/// seconds after a channel starts. Given a plain MPEG-TS stream, as from the Pluto TV plugin, they don't. Video and
/// audio are copied, so this costs next to no CPU.
/// </remarks>
public sealed partial class StreamRepackager
{
    private static readonly ConcurrentDictionary<string, PictureScan> Pictures = new(StringComparer.OrdinalIgnoreCase);

    private readonly IMediaEncoder _encoder;
    private readonly ILogger<StreamRepackager> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="StreamRepackager"/> class.
    /// </summary>
    /// <param name="encoder">Instance of the <see cref="IMediaEncoder"/> interface.</param>
    /// <param name="logger">Instance of the <see cref="ILogger{StreamRepackager}"/> interface.</param>
    public StreamRepackager(IMediaEncoder encoder, ILogger<StreamRepackager> logger)
    {
        _encoder = encoder;
        _logger = logger;
    }

    /// <summary>
    /// Gets a value indicating whether Jellyfin's ffmpeg is there to repackage with.
    /// </summary>
    public bool Available => !string.IsNullOrWhiteSpace(_encoder.EncoderPath) && File.Exists(_encoder.EncoderPath);

    /// <summary>
    /// Builds ffmpeg's arguments.
    /// </summary>
    /// <param name="url">The BBC's HLS playlist.</param>
    /// <param name="channelId">The channel's id, put in ffmpeg's command line for the status page's CPU figures.</param>
    /// <param name="streamId">This stream's id, sent along as its service name so that Now and Next can tell which one a player has.</param>
    /// <returns>The arguments.</returns>
    public static IReadOnlyList<string> BuildArguments(string url, string channelId, string streamId) =>
    [
        // "info" for the line that says at what timestamp the BBC's stream starts; "level" to tell it from the errors
        "-hide_banner", "-nostats", "-loglevel", "level+info",
        "-user_agent", BbcClient.UserAgent,
        "-i", url,
        "-map", "0:v:0", "-map", "0:a:0?",
        "-c", "copy",
        "-metadata", $"comment=/BbcLiveTv/live/{channelId}.ts",
        "-metadata", $"service_name={streamId}",
        "-f", "mpegts", "-mpegts_flags", "+resend_headers",
        "pipe:1",
    ];

    /// <summary>
    /// Gets the picture a channel sends now.
    /// </summary>
    /// <param name="channelId">The channel's id.</param>
    /// <returns>The picture, or null when the channel isn't streaming or it isn't known yet.</returns>
    public static StreamPicture? PictureOf(string channelId) => Pictures.TryGetValue(channelId, out var scan) ? scan.Last : null;

    /// <summary>
    /// Copies the stream to <paramref name="output"/> until the viewer stops watching or the stream ends.
    /// </summary>
    /// <param name="url">The BBC's HLS playlist.</param>
    /// <param name="output">Where the MPEG-TS stream goes.</param>
    /// <param name="channelId">The channel's id.</param>
    /// <param name="label">The channel's name, for the log.</param>
    /// <param name="captions">Makes the follower of the channel's captions.</param>
    /// <param name="wordsSeen">Told once, when the first subtitle arrives.</param>
    /// <param name="opening">Gets the start of the stream when Jellyfin doesn't know the channel yet: see <see cref="FirstOpen"/>.</param>
    /// <param name="cancellationToken">Cancelled when the viewer stops watching.</param>
    /// <returns>ffmpeg's last error lines, or an empty string.</returns>
    public async Task<string> RunAsync(string url, Stream output, string channelId, string label, Func<LiveSubtitles, CaptionFollower> captions, Action wordsSeen, ChannelOpening opening, CancellationToken cancellationToken)
    {
        using var live = new LiveSubtitles("BBC", wordsSeen) { Language = "en" };
        var follower = captions(live);
        var psi = new ProcessStartInfo
        {
            FileName = _encoder.EncoderPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in BuildArguments(url, channelId, live.Id))
        {
            psi.ArgumentList.Add(arg);
        }

        using var process = new Process { StartInfo = psi };
        process.Start();
        _logger.LogInformation("BBC TV: repackaging {Channel} (ffmpeg pid {Pid})", label, process.Id);

        var errors = new Queue<string>();
        async Task ReadErrorsAsync()
        {
            string? line;
            while ((line = await process.StandardError.ReadLineAsync(CancellationToken.None).ConfigureAwait(false)) is not null)
            {
                if (line.Length == 0)
                {
                    continue;
                }

                _logger.LogDebug("BBC TV: {Channel} ffmpeg: {Line}", label, line);
                if (line.Contains("[info]", StringComparison.Ordinal))
                {
                    if (StartRegex().Match(line) is { Success: true } start)
                    {
                        follower.Started(double.Parse(start.Groups[1].Value, CultureInfo.InvariantCulture));
                    }

                    continue;
                }

                lock (errors)
                {
                    errors.Enqueue(LevelRegex().Replace(line, string.Empty));
                    if (errors.Count > 5)
                    {
                        errors.Dequeue();
                    }
                }
            }
        }

        var stderr = Task.Run(ReadErrorsAsync, CancellationToken.None);

        async Task FollowAsync(CancellationToken stop)
        {
            try
            {
                await follower.RunAsync(stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // The stream ended
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "BBC TV: following the subtitles of {Channel} failed", label);
            }
        }

        using var following = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var subtitles = Task.Run(() => FollowAsync(following.Token), CancellationToken.None);
        var tracker = new TsPtsTracker();
        var picture = new PictureScan();
        Pictures[channelId] = picture;
        void Took(ReadOnlyMemory<byte> data)
        {
            picture.Feed(data.Span);
            tracker.Feed(data.Span);
            if (tracker is { FirstSeconds: { } first, LastSeconds: { } last })
            {
                follower.Sent(first, last);
            }
        }

        async Task SendAsync(ReadOnlyMemory<byte> data, CancellationToken stop)
        {
            await output.WriteAsync(data, stop).ConfigureAwait(false);
            await output.FlushAsync(stop).ConfigureAwait(false);
        }

        try
        {
            var buffer = new byte[188 * 512];
            var stdout = process.StandardOutput.BaseStream;
            int read;
            await opening.SendStartAsync(stdout, buffer, Took, SendAsync, cancellationToken).ConfigureAwait(false);
            while ((read = await stdout.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                Took(buffer.AsMemory(0, read));
                await SendAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException)
        {
            // The viewer stopped watching: Jellyfin closed the connection
        }
        finally
        {
            Pictures.TryRemove(KeyValuePair.Create(channelId, picture));
            if (!process.HasExited)
            {
                try
                {
                    process.Kill(true);
                }
                catch (InvalidOperationException)
                {
                }
            }

            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        }

        await following.CancelAsync().ConfigureAwait(false);
        await subtitles.ConfigureAwait(false);
        await stderr.ConfigureAwait(false);
        _logger.LogInformation("BBC TV: stopped repackaging {Channel}", label);
        lock (errors)
        {
            return cancellationToken.IsCancellationRequested ? string.Empty : string.Join(" / ", errors);
        }
    }

    // "[in#0 @ 0x55] [error] " says nothing to a reader
    [GeneratedRegex(@"\[(?:warning|error|fatal|panic)\] ")]
    private static partial Regex LevelRegex();

    [GeneratedRegex(@"Duration: .*start: (-?\d+\.\d+)")]
    private static partial Regex StartRegex();
}
