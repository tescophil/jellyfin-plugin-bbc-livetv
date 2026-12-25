using System.Collections.Generic;

namespace Jellyfin.Plugin.BbcLiveTv.Bbc;

/// <summary>
/// One subtitle.
/// </summary>
/// <param name="Start">When it appears, on the BBC's media clock.</param>
/// <param name="End">When it goes.</param>
/// <param name="Text">The words.</param>
/// <param name="Parts">The words in parts of one colour each, when some are not white: the BBC colours speakers.</param>
public sealed record Caption(double Start, double End, string Text, IReadOnlyList<(string Text, string? Colour)>? Parts);
