using System;
using System.Collections.Generic;
using System.Globalization;

namespace Jellyfin.Plugin.BbcLiveTv.Configuration;

/// <summary>
/// The settings that change what Jellyfin gets from the plugin's channel list and guide, so a change to them needs
/// Jellyfin to refresh its channels.
/// </summary>
/// <param name="ShowChannelNumbers">Whether channels are numbered.</param>
/// <param name="ChannelNumbering">The numbering scheme.</param>
/// <param name="ChannelNumberOffset">The number added to the scheme's numbers.</param>
/// <param name="GuideHours">How many hours ahead the guide goes.</param>
/// <param name="EnableProgrammeImages">Whether the guide has programme images.</param>
/// <param name="RepackageStreams">Whether streams are repackaged, which changes the channels' addresses.</param>
/// <param name="Duplicates">The duplicate-check settings, as one string to compare.</param>
public sealed record GuideSettings(bool ShowChannelNumbers, string ChannelNumbering, int ChannelNumberOffset, int GuideHours, bool EnableProgrammeImages, bool RepackageStreams = true, string Duplicates = "")
{
    /// <summary>
    /// Takes the settings from the plugin's configuration.
    /// </summary>
    /// <param name="config">The plugin's configuration.</param>
    /// <returns>The settings.</returns>
    public static GuideSettings From(PluginConfiguration config)
        => new(
            config.ShowChannelNumbers,
            string.Equals(config.ChannelNumbering, ChannelNumberings.Sequential, StringComparison.OrdinalIgnoreCase) ? ChannelNumberings.Sequential : ChannelNumberings.Programme,
            config.ChannelNumberOffset,
            config.GuideHours,
            config.EnableProgrammeImages,
            config.RepackageStreams,
            string.Join(
                "|",
                config.DuplicateCheck,
                config.DuplicateRequireWorking,
                config.DuplicatePriority?.Trim(),
                config.DuplicateMatching,
                config.DuplicateCompareSchedules,
                config.DuplicateAlwaysKeep?.Trim(),
                config.DuplicateAlwaysSkip?.Trim()));

    /// <summary>
    /// Describes what changed from other settings to these, for the pending changes list.
    /// </summary>
    /// <param name="before">The settings before.</param>
    /// <returns>One line per change.</returns>
    public IReadOnlyList<string> ChangesFrom(GuideSettings before)
    {
        var changes = new List<string>();
        if (ShowChannelNumbers != before.ShowChannelNumbers)
        {
            changes.Add(ShowChannelNumbers ? "Channel numbers turned on" : "Channel numbers turned off");
        }

        if (ShowChannelNumbers && ChannelNumbering != before.ChannelNumbering)
        {
            changes.Add(ChannelNumbering == ChannelNumberings.Sequential ? "Channel numbers: sequential" : "Channel numbers: programme channel numbers");
        }

        if (ShowChannelNumbers && ChannelNumberOffset != before.ChannelNumberOffset)
        {
            changes.Add(string.Create(CultureInfo.InvariantCulture, $"Channel number offset: {before.ChannelNumberOffset} to {ChannelNumberOffset}"));
        }

        if (GuideHours != before.GuideHours)
        {
            changes.Add(string.Create(CultureInfo.InvariantCulture, $"Guide hours: {Hours(before.GuideHours)} to {Hours(GuideHours)}"));
        }

        if (EnableProgrammeImages != before.EnableProgrammeImages)
        {
            changes.Add(EnableProgrammeImages ? "Programme images turned on" : "Programme images turned off");
        }

        if (RepackageStreams != before.RepackageStreams)
        {
            changes.Add(RepackageStreams ? "Repackage streams turned on (new channel addresses)" : "Repackage streams turned off (new channel addresses)");
        }

        if (!string.Equals(Duplicates, before.Duplicates, StringComparison.Ordinal))
        {
            changes.Add("Duplicate check settings changed");
        }

        return changes;
    }

    private static string Hours(int hours) => hours > 0 ? hours.ToString(CultureInfo.InvariantCulture) : "everything";
}
