using System;

namespace Jellyfin.Plugin.BbcLiveTv.Status;

/// <summary>
/// One line of the plugin's activity log.
/// </summary>
/// <param name="Id">The entry's number, counting up.</param>
/// <param name="Time">When it happened (UTC).</param>
/// <param name="Kind">What kind of thing it's about.</param>
/// <param name="Channel">The channel it's about, or empty.</param>
/// <param name="Message">What happened.</param>
public sealed record ActivityEntry(long Id, DateTime Time, ActivityKind Kind, string Channel, string Message);
