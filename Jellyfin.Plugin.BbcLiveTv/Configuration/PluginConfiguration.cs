using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.BbcLiveTv.Configuration;

/// <summary>
/// The plugin's settings.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>
    /// Gets or sets the key that the plugin's playlist, guide and stream URLs must carry.
    /// Made when the plugin first starts.
    /// </summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the plugin version that last set up the tuner, so an update refreshes the guide.
    /// </summary>
    public string LastVersion { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the id of the M3U tuner the plugin added to Jellyfin.
    /// </summary>
    public string TunerHostId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the id of the XMLTV guide provider the plugin added to Jellyfin.
    /// </summary>
    public string ListingsProviderId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the ids of the channels to hide from Live TV.
    /// </summary>
    public string[] DisabledChannels { get; set; } = [];

    /// <summary>
    /// Gets or sets a value indicating whether channels get numbers in Jellyfin (shown before their names).
    /// </summary>
    public bool ShowChannelNumbers { get; set; }

    /// <summary>
    /// Gets or sets how channels are numbered: "Programme" uses the BBC's own channel numbers (Freeview's),
    /// "Sequential" numbers the channels 1, 2, 3... in alphabetical order.
    /// </summary>
    public string ChannelNumbering { get; set; } = ChannelNumberings.Programme;

    /// <summary>
    /// Gets or sets a number added to every channel number, e.g. 500 to put the BBC channels after another tuner's.
    /// </summary>
    public int ChannelNumberOffset { get; set; }

    /// <summary>
    /// Gets or sets channel numbers set by hand in the Channels tab, as "channel-id=number". They replace the
    /// numbering scheme's number for that channel (the offset isn't added).
    /// </summary>
    public string[] ChannelNumberOverrides { get; set; } = [];

    /// <summary>
    /// Gets or sets the channel list changes made in the Channels tab that Jellyfin hasn't picked up yet: they wait
    /// for the next guide refresh.
    /// </summary>
    public string[] PendingChannelChanges { get; set; } = [];

    /// <summary>
    /// Gets or sets the highest stream bitrate to use, in bits per second. 0 picks the best quality offered.
    /// </summary>
    public int MaxBitrate { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the subtitles of channels that have them are saved as an .srt file next to each recording.
    /// </summary>
    public bool SaveRecordingSubtitles { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether a re-encode of a channel for a player is stopped, with a message, when the server can't do it in real time.
    /// </summary>
    public bool StopHeavyTranscodes { get; set; } = true;

    /// <summary>
    /// Gets or sets how many hours ahead the guide covers. 0 follows Jellyfin's own "Guide data days" setting.
    /// </summary>
    public int GuideHours { get; set; } = 28;

    /// <summary>
    /// Gets or sets a value indicating whether the guide shows programme images. Off by default: programmes then
    /// show their channel's logo (see <see cref="Bbc.ChannelLogoFiles"/>).
    /// </summary>
    public bool EnableProgrammeImages { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the plugin's daily channel refresh task also runs Jellyfin's Refresh
    /// Guide task, so channel and guide changes reach Live TV without clicking Refresh Channels.
    /// </summary>
    public bool RefreshJellyfinGuide { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether channels a higher-priority tuner already has working are left out
    /// (the duplicate check shared with the Pluto TV and Plex TV plugins).
    /// </summary>
    public bool DuplicateCheck { get; set; } = true;

    /// <summary>
    /// Gets or sets the duplicate-check priority list, highest first, one per line. Each line is matched against
    /// each tuner's name and address in Live TV.
    /// </summary>
    public string DuplicatePriority { get; set; } = Shared.LiveTvDedupe.DedupeSettings.DefaultPriority;

    /// <summary>
    /// Gets or sets a value indicating whether a channel is only left out when the other copy works.
    /// </summary>
    public bool DuplicateRequireWorking { get; set; } = true;

    /// <summary>
    /// Gets or sets how channel names are matched: "Strict" or "Loose".
    /// </summary>
    public string DuplicateMatching { get; set; } = "Strict";

    /// <summary>
    /// Gets or sets a value indicating whether the duplicate check also matches similar names when they show the same programmes.
    /// </summary>
    public bool DuplicateCompareSchedules { get; set; } = true;

    /// <summary>
    /// Gets or sets the channels never left out, one name per line.
    /// </summary>
    public string DuplicateAlwaysKeep { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the channels always left out, one name per line.
    /// </summary>
    public string DuplicateAlwaysSkip { get; set; } = string.Empty;
}
