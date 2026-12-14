using System.Collections.Generic;

namespace Jellyfin.Plugin.BbcLiveTv.Api;

/// <summary>
/// Channels to turn on or off from the status page.
/// </summary>
public class ChannelSelection
{
    /// <summary>
    /// Gets or sets the channels' ids.
    /// </summary>
    public IReadOnlyList<string> Ids { get; set; } = [];

    /// <summary>
    /// Gets or sets a value indicating whether to turn them on.
    /// </summary>
    public bool Enabled { get; set; }
}
