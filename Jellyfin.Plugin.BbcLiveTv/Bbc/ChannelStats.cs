using System;

namespace Jellyfin.Plugin.BbcLiveTv.Bbc;

/// <summary>
/// A channel's stream stats.
/// </summary>
/// <param name="LastOpened">When the stream was last opened.</param>
/// <param name="Opens">How many times it opened.</param>
/// <param name="Failures">How many times it failed to open.</param>
/// <param name="LastError">The last failure.</param>
/// <param name="LastErrorAt">When the last failure was.</param>
public sealed record ChannelStats(DateTime LastOpened, int Opens, int Failures, string? LastError, DateTime? LastErrorAt);
