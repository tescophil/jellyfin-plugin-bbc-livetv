using System;
using System.Collections.Generic;
using System.Globalization;
using Jellyfin.Plugin.BbcLiveTv.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.BbcLiveTv;

/// <summary>
/// Adds the BBC's live TV channels, with their iPlayer schedules, to Jellyfin's Live TV.
/// </summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    /// <summary>
    /// Initializes a new instance of the <see cref="Plugin"/> class.
    /// </summary>
    /// <param name="applicationPaths">Instance of the <see cref="IApplicationPaths"/> interface.</param>
    /// <param name="xmlSerializer">Instance of the <see cref="IXmlSerializer"/> interface.</param>
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    /// <inheritdoc />
    public override string Name => "BBC TV";

    /// <inheritdoc />
    public override Guid Id => Guid.Parse("fbc49284-c2ba-4dac-856c-6934c7dcf709");

    /// <inheritdoc />
    public override string Description => "Watch the BBC's live TV channels in Jellyfin Live TV, with the iPlayer programme guide. UK only.";

    /// <summary>
    /// Gets the current plugin instance.
    /// </summary>
    public static Plugin? Instance { get; private set; }

    /// <summary>
    /// Gets the folder for the channel logo files (data/bbclivetv/logos). Outside the plugin's install folder,
    /// whose name changes with every update, so the paths in Jellyfin's guide stay valid.
    /// </summary>
    public string LogoFolder => System.IO.Path.Combine(ApplicationPaths.DataPath, "bbclivetv", "logos");

    /// <summary>
    /// Gets the folder where subtitles are kept until the recording they belong to is finished.
    /// </summary>
    public string RecordingSubtitlesFolder => System.IO.Path.Combine(ApplicationPaths.DataPath, "bbclivetv", "recording-subtitles");

    /// <inheritdoc />
    public IEnumerable<PluginPageInfo> GetPages()
    {
        return
        [
            new PluginPageInfo
            {
                Name = "BbcLiveTv",
                DisplayName = "BBC TV",
                EmbeddedResourcePath = string.Format(CultureInfo.InvariantCulture, "{0}.Configuration.status.html", GetType().Namespace),
                EnableInMainMenu = true,
                MenuIcon = "live_tv",
            }
        ];
    }
}
