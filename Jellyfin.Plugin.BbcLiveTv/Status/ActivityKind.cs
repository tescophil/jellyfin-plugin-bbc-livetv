namespace Jellyfin.Plugin.BbcLiveTv.Status;

/// <summary>
/// What kind of thing an activity log entry is about. The status page colours entries by it.
/// </summary>
public enum ActivityKind
{
    /// <summary>General information.</summary>
    Info,

    /// <summary>Adding the tuner and guide to Live TV.</summary>
    Setup,

    /// <summary>Building the guide.</summary>
    Refresh,

    /// <summary>Opening a channel's stream.</summary>
    Stream,

    /// <summary>Something that may need a look.</summary>
    Warning,

    /// <summary>Something that failed.</summary>
    Error
}
