using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Jellyfin.Plugin.BbcLiveTv.Bbc;

/// <summary>
/// One piece of a channel's captions stream: an MP4 fragment that holds an EBU-TT-D document. Its times count from the
/// start of 1970 on the BBC's media clock, whatever the piece.
/// </summary>
public static class CaptionPiece
{
    private const string White = "#ffffff";

    /// <summary>
    /// Reads a piece.
    /// </summary>
    /// <param name="data">The MP4 fragment.</param>
    /// <returns>The subtitles with words in them, or <c>null</c> if there is no document. Quiet pieces have none.</returns>
    public static IReadOnlyList<Caption>? Parse(byte[] data)
    {
        var text = Encoding.UTF8.GetString(data);
        var from = text.IndexOf("<tt", StringComparison.Ordinal);
        var to = text.LastIndexOf("</tt>", StringComparison.Ordinal);
        if (from < 0 || to < from)
        {
            return null;
        }

        XElement document;
        try
        {
            document = XElement.Parse(text[from..(to + 5)], LoadOptions.PreserveWhitespace);
        }
        catch (XmlException)
        {
            return null;
        }

        var colours = document.Descendants().Where(e => e.Name.LocalName == "style" && Attribute(e, "id") is not null && Attribute(e, "color") is not null)
            .GroupBy(e => Attribute(e, "id")!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => Attribute(g.First(), "color")!.ToLowerInvariant(), StringComparer.Ordinal);
        var captions = new List<Caption>();
        foreach (var p in document.Descendants().Where(e => e.Name.LocalName == "p"))
        {
            if (Seconds(Attribute(p, "begin")) is not { } start || Seconds(Attribute(p, "end")) is not { } end || end <= start)
            {
                continue;
            }

            var parts = new List<(string Text, string? Colour)>();
            Collect(p, null, colours, parts);
            var words = string.Concat(parts.Select(x => x.Text));
            if (!string.IsNullOrWhiteSpace(words))
            {
                captions.Add(new Caption(start, end, words, parts.Exists(x => x.Colour is not null) ? parts : null));
            }
        }

        return captions;
    }

    private static void Collect(XElement element, string? colour, Dictionary<string, string> colours, List<(string Text, string? Colour)> parts)
    {
        foreach (var style in (Attribute(element, "style") ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            colour = colours.GetValueOrDefault(style, colour ?? White);
        }

        foreach (var node in element.Nodes())
        {
            switch (node)
            {
                case XText text when text.Value.Trim().Length > 0:
                    Append(text.Value.Replace('\n', ' '));
                    break;
                case XElement { Name.LocalName: "br" }:
                    Append("\n");
                    break;
                case XElement { Name.LocalName: "span" } span:
                    Collect(span, colour, colours, parts);
                    break;
                default:
                    break;
            }
        }

        void Append(string words)
        {
            var own = colour == White ? null : colour;
            if (parts.Count > 0 && parts[^1].Colour == own)
            {
                parts[^1] = (parts[^1].Text + words, own);
            }
            else
            {
                parts.Add((words, own));
            }
        }
    }

    private static string? Attribute(XElement element, string name)
        => element.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value;

    /// <summary>
    /// Reads a time such as "499500:40:03.840": hours, minutes and seconds.
    /// </summary>
    private static double? Seconds(string? time)
    {
        var parts = time?.Split(':');
        return parts is { Length: 3 }
            && long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var hours)
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minutes)
            && double.TryParse(parts[2], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds)
            ? (hours * 3600) + (minutes * 60) + seconds
            : null;
    }
}
