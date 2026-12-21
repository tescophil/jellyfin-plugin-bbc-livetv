using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;

namespace Jellyfin.Plugin.BbcLiveTv.Bbc;

/// <summary>
/// Keeps each channel's logo as a file in <c>&lt;data&gt;/bbclivetv/logos</c>, so that with programme pictures
/// turned off each programme can show its channel's logo instead of a blank card.
/// <para>
/// The guide gives programmes the logo's file path, not a web address. Jellyfin's Refresh Guide downloads and saves
/// a copy of every programme picture that is a web address (one per programme, even when they all share one
/// address), which is what made it slow. A picture that is a file path is used where it is, so Refresh Guide
/// downloads nothing. The logos are built into the plugin, so nothing is downloaded here either. Each is saved on a
/// 16:9 card with a margin (<see cref="LogoCanvas"/>), so it isn't cropped or run to the card's edges.
/// </para>
/// </summary>
public static class ChannelLogoFiles
{
    private static readonly ConcurrentDictionary<string, string?> Written = new(StringComparer.Ordinal);

    /// <summary>
    /// Gets the path of the channel's logo file, writing it from the plugin first if needed.
    /// </summary>
    /// <param name="channel">The channel.</param>
    /// <returns>The file's path, or <c>null</c> when there is no logo or it could not be written.</returns>
    public static string? PathFor(BbcChannel channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        if (channel.Logo is null || Plugin.Instance is not { } plugin)
        {
            return null;
        }

        var folder = plugin.LogoFolder;
        return Written.GetOrAdd(channel.Logo, logo => Write(folder, logo));
    }

    private static string? Write(string folder, string logo)
    {
        byte[] bytes;
        using (var resource = typeof(ChannelLogoFiles).Assembly.GetManifestResourceStream("logos." + logo))
        {
            if (resource is null)
            {
                return null;
            }

            using var buffer = new MemoryStream();
            resource.CopyTo(buffer);
            bytes = buffer.ToArray();
        }

        // On a 16:9 card with a margin, like the Plex TV and Pluto TV plugins (see LogoCanvas). The card's version is
        // in the file name so Jellyfin loads a new look as a new picture.
        var card = LogoCanvas.Render(bytes);
        var name = card is null
            ? logo
            : string.Create(CultureInfo.InvariantCulture, $"{Path.GetFileNameWithoutExtension(logo)}-card{LogoCanvas.Version}.png");

        try
        {
            var path = Path.Combine(folder, name);
            if (File.Exists(path))
            {
                return path;
            }

            Directory.CreateDirectory(folder);
            var temp = path + ".tmp";
            File.WriteAllBytes(temp, card ?? bytes);
            File.Move(temp, path, true);
            return path;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
}
