using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.BbcLiveTv.Configuration;

/// <summary>
/// The plugin's settings.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>
    /// Gets or sets the ids of the channels to hide from Live TV.
    /// </summary>
    public string[] DisabledChannels { get; set; } = [];

    /// <summary>
    /// Gets or sets a value indicating whether the nations' own BBC One and BBC Two (Scotland, Wales and
    /// Northern Ireland) are offered alongside the national channels.
    /// </summary>
    public bool IncludeRegionalChannels { get; set; }

    /// <summary>
    /// Gets or sets the highest stream bitrate to use, in bits per second. 0 picks the best quality offered.
    /// </summary>
    public int MaxBitrate { get; set; }

    /// <summary>
    /// Gets or sets how many hours ahead the guide covers. 0 follows Jellyfin's own "Guide data days" setting.
    /// </summary>
    public int GuideHours { get; set; } = 28;

    /// <summary>
    /// Gets or sets a value indicating whether the guide shows programme images.
    /// </summary>
    public bool EnableProgrammeImages { get; set; } = true;
}
