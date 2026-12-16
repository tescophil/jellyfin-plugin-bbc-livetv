namespace Jellyfin.Plugin.BbcLiveTv.Configuration;

/// <summary>
/// The ways channels can be numbered.
/// </summary>
public static class ChannelNumberings
{
    /// <summary>
    /// The BBC's own channel numbers, as on Freeview.
    /// </summary>
    public const string Programme = "Programme";

    /// <summary>
    /// 1, 2, 3... in alphabetical order.
    /// </summary>
    public const string Sequential = "Sequential";
}
