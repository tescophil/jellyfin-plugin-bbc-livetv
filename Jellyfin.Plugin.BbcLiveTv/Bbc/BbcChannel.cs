using System;
using System.Collections.Generic;
using System.Linq;

namespace Jellyfin.Plugin.BbcLiveTv.Bbc;

/// <summary>
/// A BBC live TV channel.
/// </summary>
/// <param name="Id">The plugin's own id for the channel.</param>
/// <param name="Name">The channel's name.</param>
/// <param name="Number">The channel number shown in the guide.</param>
/// <param name="Vpid">The live "vpid" that the BBC's media selector resolves to stream URLs.</param>
/// <param name="IblId">iPlayer's id for the channel, used to look up its schedule.</param>
/// <param name="IsRegional">Whether this is a nation's own version of a national channel.</param>
/// <param name="IsKids">Whether this is a children's channel.</param>
/// <param name="IsNews">Whether this is a news channel.</param>
public sealed record BbcChannel(
    string Id,
    string Name,
    string Number,
    string Vpid,
    string IblId,
    bool IsRegional = false,
    bool IsKids = false,
    bool IsNews = false)
{
    /// <summary>
    /// Gets every channel the plugin knows of.
    /// The national channels, their vpids and iPlayer ids follow iPlayarr (https://github.com/Nikorag/iplayarr, GPL-3.0).
    /// </summary>
    public static IReadOnlyList<BbcChannel> All { get; } =
    [
        new("bbc-one", "BBC One", "1", "bbc_one_hd", "bbc_one_london"),
        new("bbc-two", "BBC Two", "2", "bbc_two_hd", "bbc_two_england"),
        new("bbc-three", "BBC Three", "3", "bbc_three_hd", "bbc_three"),
        new("bbc-four", "BBC Four", "4", "bbc_four_hd", "bbc_four"),
        new("bbc-news", "BBC News", "5", "bbc_news_channel_hd", "bbc_news24", IsNews: true),
        new("bbc-parliament", "BBC Parliament", "6", "bbc_parliament", "bbc_parliament", IsNews: true),
        new("cbbc", "CBBC", "7", "cbbc_hd", "cbbc", IsKids: true),
        new("cbeebies", "CBeebies", "8", "cbeebies_hd", "cbeebies", IsKids: true),
        new("bbc-scotland", "BBC Scotland", "9", "bbc_scotland_hd", "bbc_scotland"),
        new("bbc-alba", "BBC ALBA", "10", "bbc_alba", "bbc_alba"),
        new("s4c", "S4C", "11", "s4cpbs", "s4cpbs"),

        // The nations' own BBC One and BBC Two. Offered only when regional channels are turned on.
        new("bbc-one-scotland", "BBC One Scotland", "101", "bbc_one_scotland_hd", "bbc_one_scotland", IsRegional: true),
        new("bbc-one-wales", "BBC One Wales", "102", "bbc_one_wales_hd", "bbc_one_wales", IsRegional: true),
        new("bbc-one-northern-ireland", "BBC One Northern Ireland", "103", "bbc_one_northern_ireland_hd", "bbc_one_northern_ireland", IsRegional: true),
        new("bbc-two-wales", "BBC Two Wales", "104", "bbc_two_wales_digital", "bbc_two_wales_digital", IsRegional: true),
        new("bbc-two-northern-ireland", "BBC Two Northern Ireland", "105", "bbc_two_northern_ireland_hd", "bbc_two_northern_ireland_digital", IsRegional: true),
    ];

    /// <summary>
    /// Finds a channel by its id.
    /// </summary>
    /// <param name="id">The channel's id.</param>
    /// <returns>The channel, or <c>null</c> if there is none.</returns>
    public static BbcChannel? Find(string? id)
        => All.FirstOrDefault(channel => string.Equals(channel.Id, id, StringComparison.OrdinalIgnoreCase));
}
