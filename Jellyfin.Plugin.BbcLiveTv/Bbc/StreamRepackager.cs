using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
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
public sealed class StreamRepackager
{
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
    /// <returns>The arguments.</returns>
    public static IReadOnlyList<string> BuildArguments(string url, string channelId) =>
    [
        "-hide_banner", "-nostats", "-loglevel", "warning",
        "-user_agent", BbcClient.UserAgent,
        "-i", url,
        "-map", "0:v:0", "-map", "0:a:0?",
        "-c", "copy",
        "-metadata", $"comment=/BbcLiveTv/live/{channelId}.ts",
        "-f", "mpegts", "-mpegts_flags", "+resend_headers",
        "pipe:1",
    ];

    /// <summary>
    /// Copies the stream to <paramref name="output"/> until the viewer stops watching or the stream ends.
    /// </summary>
    /// <param name="url">The BBC's HLS playlist.</param>
    /// <param name="output">Where the MPEG-TS stream goes.</param>
    /// <param name="channelId">The channel's id.</param>
    /// <param name="label">The channel's name, for the log.</param>
    /// <param name="cancellationToken">Cancelled when the viewer stops watching.</param>
    /// <returns>ffmpeg's last error lines, or an empty string.</returns>
    public async Task<string> RunAsync(string url, Stream output, string channelId, string label, CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo
        {
            FileName = _encoder.EncoderPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in BuildArguments(url, channelId))
        {
            psi.ArgumentList.Add(arg);
        }

        using var process = new Process { StartInfo = psi };
        process.Start();
        _logger.LogInformation("BBC Live TV: repackaging {Channel} (ffmpeg pid {Pid})", label, process.Id);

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

                _logger.LogDebug("BBC Live TV: {Channel} ffmpeg: {Line}", label, line);
                lock (errors)
                {
                    errors.Enqueue(line);
                    if (errors.Count > 5)
                    {
                        errors.Dequeue();
                    }
                }
            }
        }

        var stderr = Task.Run(ReadErrorsAsync, CancellationToken.None);

        try
        {
            var buffer = new byte[188 * 512];
            var stdout = process.StandardOutput.BaseStream;
            int read;
            while ((read = await stdout.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException)
        {
            // The viewer stopped watching: Jellyfin closed the connection
        }
        finally
        {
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

        await stderr.ConfigureAwait(false);
        _logger.LogInformation("BBC Live TV: stopped repackaging {Channel}", label);
        lock (errors)
        {
            return cancellationToken.IsCancellationRequested ? string.Empty : string.Join(" / ", errors);
        }
    }
}
