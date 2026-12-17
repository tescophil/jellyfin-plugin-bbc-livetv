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
    /// Gets or sets a value indicating whether streams reach Jellyfin as one continuous MPEG-TS stream, repackaged
    /// from the BBC's HLS by Jellyfin's ffmpeg (copied, not re-encoded), rather than as the BBC's HLS playlist.
    /// </summary>
    public bool RepackageStreams { get; set; } = true;

    /// <summary>
    /// Gets or sets how many hours ahead the guide covers. 0 follows Jellyfin's own "Guide data days" setting.
    /// </summary>
    public int GuideHours { get; set; } = 28;

    /// <summary>
    /// Gets or sets a value indicating whether the guide shows programme images.
    /// </summary>
    public bool EnableProgrammeImages { get; set; } = true;
}
