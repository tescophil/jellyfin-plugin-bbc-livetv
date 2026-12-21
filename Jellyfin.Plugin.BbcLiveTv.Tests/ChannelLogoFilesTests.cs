using System.Linq;
using Jellyfin.Plugin.BbcLiveTv.Bbc;
using Xunit;

namespace Jellyfin.Plugin.BbcLiveTv.Tests;

public class ChannelLogoFilesTests
{
    [Fact]
    public void EveryChannelLogoIsBuiltIntoThePlugin()
    {
        var assembly = typeof(ChannelLogoFiles).Assembly;
        foreach (var channel in BbcChannel.All.Where(c => c.Logo is not null))
        {
            using var stream = assembly.GetManifestResourceStream("logos." + channel.Logo);
            Assert.True(stream is { Length: > 0 }, channel.Logo);
        }
    }

}
