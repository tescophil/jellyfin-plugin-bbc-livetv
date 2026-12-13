using System;
using System.Collections.Generic;

#pragma warning disable SA1402 // The status page's DTOs belong together

namespace Jellyfin.Plugin.BbcLiveTv.Api;

/// <summary>
/// The status page's data.
/// </summary>
public class StatusDto
{
    /// <summary>Gets or sets the server's time.</summary>
    public DateTime ServerTime { get; set; }

    /// <summary>Gets or sets the channels.</summary>
    public IReadOnlyList<ChannelDto> Channels { get; set; } = [];

    /// <summary>Gets or sets who's watching what.</summary>
    public IReadOnlyList<WatchingDto> Watching { get; set; } = [];

    /// <summary>Gets or sets the recordings in progress.</summary>
    public IReadOnlyList<RecordingDto> Recordings { get; set; } = [];

    /// <summary>Gets or sets the next scheduled recordings.</summary>
    public IReadOnlyList<RecordingDto> Scheduled { get; set; } = [];

    /// <summary>Gets or sets the series recordings.</summary>
    public IReadOnlyList<SeriesDto> SeriesRecordings { get; set; } = [];
}

/// <summary>
/// A channel on the status page.
/// </summary>
public class ChannelDto
{
    /// <summary>Gets or sets the channel's id.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Gets or sets the channel's name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the channel's number.</summary>
    public string Number { get; set; } = string.Empty;

    /// <summary>Gets or sets the channel's logo.</summary>
    public string? LogoUrl { get; set; }

    /// <summary>Gets or sets how many people are watching it.</summary>
    public int Viewers { get; set; }

    /// <summary>Gets or sets a value indicating whether it's being recorded.</summary>
    public bool IsRecording { get; set; }

    /// <summary>Gets or sets when its stream was last opened.</summary>
    public DateTime? LastOpened { get; set; }

    /// <summary>Gets or sets how many times its stream opened since Jellyfin started.</summary>
    public int Opens { get; set; }

    /// <summary>Gets or sets how many times its stream failed to open since Jellyfin started.</summary>
    public int Failures { get; set; }

    /// <summary>Gets or sets the last failure.</summary>
    public string? LastError { get; set; }

    /// <summary>Gets or sets when the last failure was.</summary>
    public DateTime? LastErrorAt { get; set; }
}

/// <summary>
/// Someone watching a channel.
/// </summary>
public class WatchingDto
{
    /// <summary>Gets or sets the channel's id.</summary>
    public string ChannelId { get; set; } = string.Empty;

    /// <summary>Gets or sets the channel's name.</summary>
    public string ChannelName { get; set; } = string.Empty;

    /// <summary>Gets or sets the channel's Jellyfin item id.</summary>
    public Guid ItemId { get; set; }

    /// <summary>Gets or sets what's on.</summary>
    public string? Programme { get; set; }

    /// <summary>Gets or sets the user's name.</summary>
    public string UserName { get; set; } = string.Empty;

    /// <summary>Gets or sets the device's name.</summary>
    public string DeviceName { get; set; } = string.Empty;

    /// <summary>Gets or sets the app.</summary>
    public string Client { get; set; } = string.Empty;

    /// <summary>Gets or sets the address they're watching from.</summary>
    public string RemoteEndPoint { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether they've paused.</summary>
    public bool IsPaused { get; set; }

    /// <summary>Gets or sets how it's played (direct stream or transcode).</summary>
    public string PlayMethod { get; set; } = string.Empty;

    /// <summary>Gets or sets what it's transcoded to, if it is.</summary>
    public string? Transcoding { get; set; }
}

/// <summary>
/// A recording, in progress or scheduled.
/// </summary>
public class RecordingDto
{
    /// <summary>Gets or sets the timer's id.</summary>
    public string TimerId { get; set; } = string.Empty;

    /// <summary>Gets or sets the channel's id.</summary>
    public string ChannelId { get; set; } = string.Empty;

    /// <summary>Gets or sets the channel's name.</summary>
    public string ChannelName { get; set; } = string.Empty;

    /// <summary>Gets or sets the programme's name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the episode's title.</summary>
    public string? EpisodeTitle { get; set; }

    /// <summary>Gets or sets when it starts.</summary>
    public DateTime Start { get; set; }

    /// <summary>Gets or sets when it ends.</summary>
    public DateTime End { get; set; }

    /// <summary>Gets or sets a value indicating whether it's recording now.</summary>
    public bool IsRecording { get; set; }

    /// <summary>Gets or sets a value indicating whether it's part of a series recording.</summary>
    public bool IsSeries { get; set; }
}

/// <summary>
/// A series recording.
/// </summary>
public class SeriesDto
{
    /// <summary>Gets or sets the programme's name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the channel's name.</summary>
    public string ChannelName { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether only new episodes are recorded.</summary>
    public bool NewOnly { get; set; }
}
