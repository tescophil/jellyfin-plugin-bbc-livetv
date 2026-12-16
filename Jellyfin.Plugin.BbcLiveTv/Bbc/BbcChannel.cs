using System;
using System.Collections.Generic;
using System.Linq;

namespace Jellyfin.Plugin.BbcLiveTv.Bbc;

/// <summary>
/// A BBC live TV channel.
/// </summary>
/// <param name="Id">The plugin's own id for the channel.</param>
/// <param name="Name">The channel's name.</param>
/// <param name="Number">The channel's Freeview number (HD where there is one). The nations' versions of BBC One and
/// BBC Two share the national number on Freeview, so they get a sub-number (e.g. 101.1).</param>
/// <param name="Vpid">The live "vpid" that the BBC's media selector resolves to stream URLs.</param>
/// <param name="IblId">iPlayer's id for the channel, used to look up its schedule.</param>
/// <param name="IsRegional">Whether this is a nation's own version of a national channel.</param>
/// <param name="IsKids">Whether this is a children's channel.</param>
/// <param name="IsNews">Whether this is a news channel.</param>
/// <param name="Logo">The channel's logo's file name in images/channels.</param>
public sealed record BbcChannel(
    string Id,
    string Name,
    string Number,
    string Vpid,
    string IblId,
    bool IsRegional = false,
    bool IsKids = false,
    bool IsNews = false,
    string? Logo = null)
{
    /// <summary>
    /// Where the channel logos come from: the logos from https://github.com/tv-logo/tv-logos, padded onto a square
    /// so that they sit in proportion with other channels' logos in Jellyfin, kept in this plugin's repository.
    /// </summary>
    private const string LogoBase = "https://raw.githubusercontent.com/tescophil/jellyfin-plugin-bbc-livetv/main/images/channels/";

    /// <summary>
    /// Gets the URL of the channel's logo, if it has one.
    /// </summary>
    public string? LogoUrl => Logo is null ? null : LogoBase + Logo;

    /// <summary>
    /// Gets where the channel is for: the whole UK, or one nation.
    /// </summary>
    public string Region => Id switch
    {
        "bbc-scotland" or "bbc-alba" => "Scotland",
        "s4c" => "Wales",
        _ when Id.EndsWith("-scotland", StringComparison.Ordinal) => "Scotland",
        _ when Id.EndsWith("-wales", StringComparison.Ordinal) => "Wales",
        _ when Id.EndsWith("-northern-ireland", StringComparison.Ordinal) => "Northern Ireland",
        _ => "UK"
    };

    /// <summary>
    /// Gets the kind of channel, for the status page.
    /// </summary>
    public string Group => IsKids ? "Children's" : IsNews ? "News" : IsRegional ? "Nations" : "Entertainment";

    /// <summary>
    /// Gets every channel the plugin knows of.
    /// The national channels, their vpids and iPlayer ids follow iPlayarr (https://github.com/Nikorag/iplayarr, GPL-3.0).
    /// </summary>
    public static IReadOnlyList<BbcChannel> All { get; } =
    [
        new("bbc-one", "BBC One", "101", "bbc_one_hd", "bbc_one_london", Logo: "bbc-one-wide.png"),
        new("bbc-two", "BBC Two", "102", "bbc_two_hd", "bbc_two_england", Logo: "bbc-two-wide.png"),
        new("bbc-three", "BBC Three", "23", "bbc_three_hd", "bbc_three", Logo: "bbc-three-wide.png"),
        new("bbc-four", "BBC Four", "106", "bbc_four_hd", "bbc_four", Logo: "bbc-four-wide.png"),
        new("bbc-news", "BBC News", "231", "bbc_news_channel_hd", "bbc_news24", IsNews: true, Logo: "bbc-news-wide.png"),
        new("bbc-parliament", "BBC Parliament", "232", "bbc_parliament", "bbc_parliament", IsNews: true, Logo: "bbc-parliament-wide.png"),
        new("cbbc", "CBBC", "203", "cbbc_hd", "cbbc", IsKids: true, Logo: "bbc-cbbc-wide.png"),
        new("cbeebies", "CBeebies", "204", "cbeebies_hd", "cbeebies", IsKids: true, Logo: "bbc-cbeebies-wide.png"),
        new("bbc-scotland", "BBC Scotland", "116", "bbc_scotland_hd", "bbc_scotland", Logo: "bbc-scotland-wide.png"),
        new("bbc-alba", "BBC ALBA", "7", "bbc_alba", "bbc_alba", Logo: "bbc-alba-wide.png"),
        new("s4c", "S4C", "104", "s4cpbs", "s4cpbs", Logo: "s4c-wide.png"),

        // The nations' own BBC One and BBC Two.
        new("bbc-one-scotland", "BBC One Scotland", "101.1", "bbc_one_scotland_hd", "bbc_one_scotland", IsRegional: true, Logo: "bbc-one-scotland-wide.png"),
        new("bbc-one-wales", "BBC One Wales", "101.2", "bbc_one_wales_hd", "bbc_one_wales", IsRegional: true, Logo: "bbc-one-wales-wide.png"),
        new("bbc-one-northern-ireland", "BBC One Northern Ireland", "101.3", "bbc_one_northern_ireland_hd", "bbc_one_northern_ireland", IsRegional: true, Logo: "bbc-one-northern-ireland-wide.png"),
        new("bbc-two-wales", "BBC Two Wales", "102.2", "bbc_two_wales_digital", "bbc_two_wales_digital", IsRegional: true, Logo: "bbc-two-wales-wide.png"),
        new("bbc-two-northern-ireland", "BBC Two Northern Ireland", "102.3", "bbc_two_northern_ireland_hd", "bbc_two_northern_ireland_digital", IsRegional: true, Logo: "bbc-two-northern-ireland-wide.png"),
    ];

    /// <summary>
    /// Finds the channel behind one of Jellyfin's Live TV channels, from the id Jellyfin's M3U tuner gave it
    /// (the playlist's tvg-id, possibly with a prefix).
    /// </summary>
    /// <param name="externalId">The Live TV channel's external id.</param>
    /// <returns>The channel, or <c>null</c> if it isn't a BBC channel.</returns>
    public static BbcChannel? FromExternalId(string? externalId)
        => string.IsNullOrEmpty(externalId)
            ? null
            : All.FirstOrDefault(channel => string.Equals(externalId, channel.Id, StringComparison.OrdinalIgnoreCase)
                || externalId.EndsWith("_" + channel.Id, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Finds a channel by its id.
    /// </summary>
    /// <param name="id">The channel's id.</param>
    /// <returns>The channel, or <c>null</c> if there is none.</returns>
    public static BbcChannel? Find(string? id)
        => All.FirstOrDefault(channel => string.Equals(channel.Id, id, StringComparison.OrdinalIgnoreCase));
}
