using System;
using System.Collections.Generic;

namespace Jellyfin.Plugin.BbcLiveTv.Status;

/// <summary>
/// The last time Jellyfin read the plugin's guide, for the Channels tab.
/// </summary>
/// <param name="Finished">When the guide was built (UTC).</param>
/// <param name="Channels">How many channels it covered.</param>
/// <param name="Programmes">How many programmes it held.</param>
/// <param name="Hours">How many hours ahead it covered.</param>
/// <param name="Seconds">How long building it took.</param>
/// <param name="EmptyChannels">The ids of channels the BBC gave no programmes for.</param>
public sealed record GuideRun(DateTime Finished, int Channels, int Programmes, int Hours, double Seconds, IReadOnlyList<string> EmptyChannels)
{
    /// <summary>
    /// Gets or sets the last guide build since Jellyfin started, or <c>null</c>.
    /// </summary>
    public static GuideRun? Last { get; set; }
}
