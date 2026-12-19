using System;
using System.Collections.Generic;
using Jellyfin.Plugin.Shared.LiveTvDedupe;

namespace Jellyfin.Plugin.BbcLiveTv.Bbc;

/// <summary>
/// The result of a duplicate check.
/// </summary>
/// <param name="Finished">When the check finished.</param>
/// <param name="Skipped">The channels left out, and why.</param>
/// <param name="Kept">Channels that matched a higher-priority copy but were kept, because that copy didn't work.</param>
/// <param name="Sources">The other tuners seen, with their priority compared with this plugin.</param>
/// <param name="Notes">Problems worth showing, such as a tuner whose channels couldn't be read.</param>
public sealed record DuplicateResult(
    DateTime Finished,
    IReadOnlyList<DedupeSkip> Skipped,
    IReadOnlyList<DedupeKept> Kept,
    IReadOnlyList<string> Sources,
    IReadOnlyList<string> Notes);
