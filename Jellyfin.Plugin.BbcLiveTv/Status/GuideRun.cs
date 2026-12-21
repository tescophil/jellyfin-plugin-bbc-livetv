using System;
using System.Collections.Generic;

namespace Jellyfin.Plugin.BbcLiveTv.Status;

/// <summary>
/// The last time the plugin fetched and saved the guide, for the Channels tab.
/// </summary>
/// <param name="Finished">When the guide was fetched (UTC).</param>
/// <param name="Channels">How many channels it covered.</param>
/// <param name="Programmes">How many programmes it held.</param>
/// <param name="Hours">How many hours ahead it covered.</param>
/// <param name="Seconds">How long fetching it took.</param>
/// <param name="EmptyChannels">The ids of channels the BBC gave no programmes for.</param>
public sealed record GuideRun(DateTime Finished, int Channels, int Programmes, int Hours, double Seconds, IReadOnlyList<string> EmptyChannels);
