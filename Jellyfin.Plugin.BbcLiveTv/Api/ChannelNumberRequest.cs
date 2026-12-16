namespace Jellyfin.Plugin.BbcLiveTv.Api;

/// <summary>
/// A channel number set by hand in the Channels tab.
/// </summary>
public class ChannelNumberRequest
{
    /// <summary>
    /// Gets or sets the channel's id.
    /// </summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the channel's number, or empty to use the numbering scheme's.
    /// </summary>
    public string? Number { get; set; }
}
