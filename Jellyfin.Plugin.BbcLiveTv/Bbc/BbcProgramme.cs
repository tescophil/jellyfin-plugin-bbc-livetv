using System;

namespace Jellyfin.Plugin.BbcLiveTv.Bbc;

/// <summary>
/// One broadcast in a channel's iPlayer schedule.
/// </summary>
/// <param name="Id">iPlayer's id for the broadcast.</param>
/// <param name="Start">When it starts.</param>
/// <param name="End">When it ends.</param>
/// <param name="Title">The programme's title.</param>
/// <param name="Subtitle">The episode's title, if any.</param>
/// <param name="Description">The programme's synopsis.</param>
/// <param name="ShortDescription">A shorter synopsis.</param>
/// <param name="Category">iPlayer's category label.</param>
/// <param name="ImageUrl">A 16:9 image for the programme.</param>
/// <param name="SeriesId">iPlayer's id for the programme's brand or series.</param>
/// <param name="IsRepeat">Whether the broadcast is a repeat.</param>
/// <param name="IsLive">Whether the broadcast is live.</param>
/// <param name="EpisodeId">iPlayer's id for the episode, the same for every showing of it.</param>
public sealed record BbcProgramme(
    string Id,
    DateTime Start,
    DateTime End,
    string Title,
    string? Subtitle,
    string? Description,
    string? ShortDescription,
    string? Category,
    string? ImageUrl,
    string? SeriesId,
    bool IsRepeat,
    bool IsLive,
    string? EpisodeId = null);
