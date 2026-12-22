using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using Jellyfin.Plugin.BbcLiveTv.Configuration;
using Jellyfin.Plugin.Shared.Guide;

namespace Jellyfin.Plugin.BbcLiveTv.Bbc;

/// <summary>
/// Builds the M3U playlist and XMLTV guide that Jellyfin's own M3U tuner and XMLTV guide provider read,
/// in the same way as iPlayarr's Live TV (https://github.com/Nikorag/iplayarr, GPL-3.0).
/// </summary>
public static partial class Feeds
{
    /// <summary>The words the plugin's guide provider looks for (see LiveTvRegistration).</summary>
    private static readonly SectionWords Sections = new("Film", "Sports", "News", "Children");

    /// <summary>
    /// Gets the channels that are turned on.
    /// </summary>
    /// <param name="config">The plugin's settings.</param>
    /// <returns>The channels.</returns>
    public static IEnumerable<BbcChannel> EnabledChannels(PluginConfiguration config)
        => BbcChannel.All.Where(channel => !config.DisabledChannels.Contains(channel.Id, StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// Works out the channel numbers shown in Jellyfin, following the plugin's numbering settings.
    /// </summary>
    /// <param name="config">The plugin's settings.</param>
    /// <returns>The number of each channel that's turned on, by channel id, or an empty map if numbers are off.</returns>
    public static IReadOnlyDictionary<string, string> ChannelNumbers(PluginConfiguration config)
    {
        if (!config.ShowChannelNumbers)
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        var numbers = SchemeNumbers(config);
        foreach (var (id, number) in NumberOverrides(config))
        {
            if (numbers.ContainsKey(id))
            {
                numbers[id] = number;
            }
        }

        return numbers;
    }

    /// <summary>
    /// Gets the channel numbers set by hand.
    /// </summary>
    /// <param name="config">The plugin's settings.</param>
    /// <returns>The numbers by channel id.</returns>
    public static IReadOnlyDictionary<string, string> NumberOverrides(PluginConfiguration config)
    {
        var overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in config.ChannelNumberOverrides ?? [])
        {
            var eq = entry.IndexOf('=', StringComparison.Ordinal);
            if (eq > 0 && IsValidNumber(entry[(eq + 1)..]))
            {
                overrides[entry[..eq].Trim()] = entry[(eq + 1)..].Trim();
            }
        }

        return overrides;
    }

    /// <summary>
    /// Checks a channel number typed by hand: a whole number, optionally with a sub-number such as 101.1.
    /// </summary>
    /// <param name="number">The number.</param>
    /// <returns>Whether it's valid.</returns>
    public static bool IsValidNumber(string? number) => number is not null && ChannelNumberPattern().IsMatch(number.Trim());

    /// <summary>
    /// Works out the channel numbers the numbering scheme gives, without numbers set by hand.
    /// </summary>
    /// <param name="config">The plugin's settings.</param>
    /// <returns>The number of each channel that's turned on, by channel id.</returns>
    public static Dictionary<string, string> SchemeNumbers(PluginConfiguration config)
    {
        var numbers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var offset = config.ChannelNumberOffset;
        if (string.Equals(config.ChannelNumbering, ChannelNumberings.Sequential, StringComparison.OrdinalIgnoreCase))
        {
            var i = 0;
            foreach (var channel in EnabledChannels(config).OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase))
            {
                numbers[channel.Id] = (++i + offset).ToString(CultureInfo.InvariantCulture);
            }

            return numbers;
        }

        foreach (var channel in EnabledChannels(config))
        {
            // The offset goes on the whole number, so 101.1 with 500 added is 601.1
            var dot = channel.Number.IndexOf('.', StringComparison.Ordinal);
            var main = int.Parse(dot < 0 ? channel.Number : channel.Number[..dot], CultureInfo.InvariantCulture) + offset;
            numbers[channel.Id] = main.ToString(CultureInfo.InvariantCulture) + (dot < 0 ? string.Empty : channel.Number[dot..]);
        }

        return numbers;
    }

    /// <summary>
    /// Builds the M3U playlist.
    /// </summary>
    /// <param name="config">The plugin's settings.</param>
    /// <param name="baseUrl">The URL the plugin's endpoints are under, e.g. http://localhost:8096/BbcLiveTv.</param>
    /// <param name="skipped">The ids of channels the duplicate check leaves out.</param>
    /// <returns>The playlist.</returns>
    public static string BuildM3u(PluginConfiguration config, string baseUrl, IReadOnlySet<string>? skipped = null)
    {
        var builder = new StringBuilder("#EXTM3U\n");
        var numbers = ChannelNumbers(config);
        foreach (var channel in EnabledChannels(config).Where(c => skipped is null || !skipped.Contains(c.Id)))
        {
            builder.Append(CultureInfo.InvariantCulture, $"#EXTINF:-1 tvg-id=\"{channel.Id}\"");
            if (numbers.TryGetValue(channel.Id, out var number))
            {
                builder.Append(CultureInfo.InvariantCulture, $" tvg-chno=\"{number}\"");
            }

            builder.Append(CultureInfo.InvariantCulture, $" tvg-name=\"{channel.Name}\"");
            if (channel.LogoUrl is not null)
            {
                builder.Append(CultureInfo.InvariantCulture, $" tvg-logo=\"{channel.LogoUrl}\"");
            }

            builder.Append(CultureInfo.InvariantCulture, $" group-title=\"BBC\",{channel.Name}\n");
            builder.Append(CultureInfo.InvariantCulture, $"{StreamUrl(baseUrl, channel.Id, config.RepackageStreams, config.ApiKey)}\n");
        }

        return builder.ToString();
    }

    /// <summary>
    /// Gets a channel's address in the M3U playlist. A repackaged stream ends in .ts, so Jellyfin treats it as a
    /// plain video stream that players can play directly, as it does the Pluto TV plugin's; the BBC's HLS playlist
    /// ends in .m3u8, which Jellyfin always remuxes to its own HLS.
    /// </summary>
    /// <param name="baseUrl">The plugin's base URL.</param>
    /// <param name="channelId">The channel's id.</param>
    /// <param name="repackage">Whether streams are repackaged.</param>
    /// <param name="key">The plugin's key.</param>
    /// <returns>The address.</returns>
    public static string StreamUrl(string baseUrl, string channelId, bool repackage, string key)
        => repackage ? $"{baseUrl}/live/{channelId}.ts?key={key}" : $"{baseUrl}/stream/{channelId}.m3u8?key={key}";

    /// <summary>
    /// Builds the XMLTV guide from the saved guide (fetched during the channel refresh).
    /// </summary>
    /// <param name="config">The plugin's settings.</param>
    /// <param name="guide">The saved guide.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <param name="skipped">The ids of channels the duplicate check leaves out.</param>
    /// <returns>The guide.</returns>
    public static async Task<string> BuildXmlTvAsync(PluginConfiguration config, GuideStore guide, CancellationToken cancellationToken, IReadOnlySet<string>? skipped = null)
    {
        ArgumentNullException.ThrowIfNull(guide);
        var channels = EnabledChannels(config).Where(c => skipped is null || !skipped.Contains(c.Id)).ToList();
        var schedules = await guide.ForGuideAsync(channels, config, cancellationToken).ConfigureAwait(false);
        var xml = BuildXmlTv(schedules, config.EnableProgrammeImages);
        var fetched = guide.Last?.Finished;
        Status.Activity.Add(
            Status.ActivityKind.Refresh,
            string.Create(CultureInfo.InvariantCulture, $"Sent Jellyfin the saved guide: {channels.Count} channels, {schedules.Sum(s => s.Programmes.Count)} programmes")
                + (fetched is { } at ? string.Create(CultureInfo.InvariantCulture, $" (fetched {at.ToLocalTime():g})") : string.Empty));
        return xml;
    }

    /// <summary>
    /// Builds the XMLTV guide from schedules.
    /// </summary>
    /// <param name="schedules">Each channel's programmes.</param>
    /// <param name="withImages">Whether to include programme images.</param>
    /// <returns>The guide.</returns>
    public static string BuildXmlTv(IEnumerable<(BbcChannel Channel, IReadOnlyList<BbcProgramme> Programmes)> schedules, bool withImages)
    {
        var list = schedules.ToList();
        var settings = new XmlWriterSettings { Indent = true, Encoding = new UTF8Encoding(false) };
        var output = new StringBuilder();
        using (var text = new Utf8StringWriter(output))
        using (var writer = XmlWriter.Create(text, settings))
        {
            writer.WriteStartDocument();
            writer.WriteStartElement("tv");
            writer.WriteAttributeString("generator-info-name", "Jellyfin BBC Live TV");

            foreach (var (channel, _) in list)
            {
                writer.WriteStartElement("channel");
                writer.WriteAttributeString("id", channel.Id);
                writer.WriteElementString("display-name", channel.Name);
                if (channel.LogoUrl is not null)
                {
                    writer.WriteStartElement("icon");
                    writer.WriteAttributeString("src", channel.LogoUrl);
                    writer.WriteEndElement();
                }

                writer.WriteEndElement();
            }

            foreach (var (channel, programmes) in list)
            {
                var categories = ProgrammeKinds.Categorise(channel.Name, channel.Group, programmes.Select(Facts).ToList(), Sections, trustFilms: true);
                for (var i = 0; i < programmes.Count; i++)
                {
                    WriteProgramme(writer, channel, programmes[i], categories[i], withImages);
                }
            }

            writer.WriteEndElement();
            writer.WriteEndDocument();
        }

        return output.ToString();
    }

    /// <summary>
    /// Reads series and episode numbers from an iPlayer episode title such as "Series 7: 7. Leopard".
    /// </summary>
    /// <param name="subtitle">The episode title.</param>
    /// <returns>The series (if given) and episode numbers, or <c>null</c>.</returns>
    public static (int? Series, int Episode)? ParseEpisodeNumbers(string? subtitle)
    {
        if (string.IsNullOrEmpty(subtitle))
        {
            return null;
        }

        var match = EpisodeRegex().Match(subtitle);
        if (!match.Success)
        {
            return null;
        }

        int? series = match.Groups["series"].Success ? int.Parse(match.Groups["series"].Value, CultureInfo.InvariantCulture) : null;
        return (series, int.Parse(match.Groups["episode"].Value, CultureInfo.InvariantCulture));
    }

    private static ProgrammeFacts Facts(BbcProgramme programme)
        => new(
            programme.Title,
            string.IsNullOrWhiteSpace(programme.Category) ? [] : [programme.Category],
            (programme.End - programme.Start).TotalMinutes,
            false,
            ParseEpisodeNumbers(programme.Subtitle) is not null);

    private static void WriteProgramme(XmlWriter writer, BbcChannel channel, BbcProgramme programme, IReadOnlyList<string> categories, bool withImages)
    {
        writer.WriteStartElement("programme");
        writer.WriteAttributeString("start", XmlTvTime(programme.Start));
        writer.WriteAttributeString("stop", XmlTvTime(programme.End));
        writer.WriteAttributeString("channel", channel.Id);

        WriteText(writer, "title", programme.Title);
        if (!string.IsNullOrEmpty(programme.Subtitle))
        {
            WriteText(writer, "sub-title", programme.Subtitle);
        }

        if (!string.IsNullOrEmpty(programme.Description))
        {
            WriteText(writer, "desc", programme.Description);
        }

        foreach (var category in categories)
        {
            WriteText(writer, "category", category);
        }

        if (withImages && programme.ImageUrl is not null)
        {
            writer.WriteStartElement("icon");
            writer.WriteAttributeString("src", programme.ImageUrl);
            writer.WriteEndElement();
        }
        else if (!withImages && ChannelLogoFiles.PathFor(channel) is { } logo)
        {
            // The channel's logo instead of a blank card. A file path, not a web address, so Jellyfin's
            // Refresh Guide uses the file where it is and downloads nothing per programme.
            // A film's main picture is the tall card, for Jellyfin's Movies list, and the 16:9 one is its thumbnail
            // ("still"), which Jellyfin uses where it shows wide cards.
            var tall = categories.Contains(Sections.Movie) ? ChannelLogoFiles.TallPathFor(channel) : null;
            writer.WriteStartElement("icon");
            writer.WriteAttributeString("src", tall ?? logo);
            writer.WriteEndElement();
            if (tall is not null)
            {
                writer.WriteStartElement("image");
                writer.WriteAttributeString("type", "still");
                writer.WriteString(logo);
                writer.WriteEndElement();
            }
        }

        // Lets Jellyfin tell episodes apart, so a series recording doesn't record the same episode twice
        if (!string.IsNullOrEmpty(programme.EpisodeId))
        {
            writer.WriteStartElement("episode-num");
            writer.WriteAttributeString("system", "dd_progid");
            writer.WriteString(programme.EpisodeId);
            writer.WriteEndElement();
        }

        if (ParseEpisodeNumbers(programme.Subtitle) is { } numbers)
        {
            writer.WriteStartElement("episode-num");
            writer.WriteAttributeString("system", "xmltv_ns");
            var series = numbers.Series is { } s ? (s - 1).ToString(CultureInfo.InvariantCulture) : string.Empty;
            writer.WriteString($"{series}.{(numbers.Episode - 1).ToString(CultureInfo.InvariantCulture)}.");
            writer.WriteEndElement();
        }

        if (programme.IsRepeat)
        {
            writer.WriteElementString("previously-shown", string.Empty);
        }

        if (programme.IsLive)
        {
            writer.WriteElementString("live", string.Empty);
        }

        writer.WriteEndElement();
    }

    private static void WriteText(XmlWriter writer, string name, string value)
    {
        writer.WriteStartElement(name);
        writer.WriteAttributeString("lang", "en");
        writer.WriteString(value);
        writer.WriteEndElement();
    }

    private static string XmlTvTime(DateTime utc)
        => DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + " +0000";

    [GeneratedRegex(@"^(?:Series (?<series>\d+): )?(?<episode>\d+)\. ")]
    private static partial Regex EpisodeRegex();

    [GeneratedRegex(@"^\d{1,5}(\.\d{1,3})?$", RegexOptions.CultureInvariant)]
    private static partial Regex ChannelNumberPattern();

    private sealed class Utf8StringWriter(StringBuilder builder) : System.IO.StringWriter(builder, CultureInfo.InvariantCulture)
    {
        public override Encoding Encoding => new UTF8Encoding(false);
    }
}
