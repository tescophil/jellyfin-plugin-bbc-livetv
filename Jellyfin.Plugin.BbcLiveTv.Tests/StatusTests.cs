using System.IO;
using Jellyfin.Plugin.BbcLiveTv.Bbc;
using Xunit;

namespace Jellyfin.Plugin.BbcLiveTv.Tests;

public class StatusTests
{
    [Fact]
    public void StreamStats_CountsQuickReopensOnce_AndKeepsThemOnDisk()
    {
        var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName(), "stream-stats.json");
        var stats = new StreamStats(path);
        Assert.True(stats.Record("bbc-one", null));
        Assert.False(stats.Record("bbc-one", null));
        Assert.True(stats.Record("bbc-two", "geolocation"));

        var reloaded = new StreamStats(path).Snapshot();
        Assert.Equal(1, reloaded["bbc-one"].Opens);
        Assert.Equal(0, reloaded["bbc-two"].Opens);
        Assert.Equal("geolocation", reloaded["bbc-two"].LastError);
        Directory.Delete(Path.GetDirectoryName(path)!, true);
    }

    [Theory]
    [InlineData("bbc-one", "UK", "Entertainment")]
    [InlineData("bbc-alba", "Scotland", "Entertainment")]
    [InlineData("s4c", "Wales", "Entertainment")]
    [InlineData("bbc-one-northern-ireland", "Northern Ireland", "Nations")]
    [InlineData("cbeebies", "UK", "Children's")]
    [InlineData("bbc-news", "UK", "News")]
    public void Channel_HasRegionAndGroup(string id, string region, string group)
    {
        var channel = BbcChannel.Find(id)!;
        Assert.Equal(region, channel.Region);
        Assert.Equal(group, channel.Group);
    }
}
