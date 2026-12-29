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

    [Fact]
    public void ChannelNumbers_ProgrammeScheme_WithOffset()
    {
        var config = new Configuration.PluginConfiguration { ShowChannelNumbers = true, ChannelNumberOffset = 500 };
        var numbers = Feeds.ChannelNumbers(config);
        Assert.Equal("601", numbers["bbc-one"]);
        Assert.Equal("601.1", numbers["bbc-one-scotland"]);
        Assert.Equal("523", numbers["bbc-three"]);
        Assert.Equal(16, numbers.Count);
    }

    [Fact]
    public void ChannelNumbers_Sequential_AlphabeticalOverEnabledChannels()
    {
        var config = new Configuration.PluginConfiguration
        {
            ShowChannelNumbers = true,
            ChannelNumbering = Configuration.ChannelNumberings.Sequential,
            ChannelNumberOffset = 10,
            DisabledChannels = ["bbc-alba"],
        };
        var numbers = Feeds.ChannelNumbers(config);
        Assert.Equal("11", numbers["bbc-four"]);
        Assert.Equal("12", numbers["bbc-news"]);
        Assert.False(numbers.ContainsKey("bbc-alba"));
        Assert.Equal("25", numbers["s4c"]);
    }

    [Fact]
    public void ChannelNumbers_Off_GivesNone()
        => Assert.Empty(Feeds.ChannelNumbers(new Configuration.PluginConfiguration()));

    [Fact]
    public void ChannelNumbers_OverridesReplaceTheScheme()
    {
        var config = new Configuration.PluginConfiguration
        {
            ShowChannelNumbers = true,
            ChannelNumberOffset = 500,
            ChannelNumberOverrides = ["bbc-one=1", "cbbc=70.5", "bbc-two=bad", "bbc-alba=9"],
            DisabledChannels = ["bbc-alba"],
        };
        var numbers = Feeds.ChannelNumbers(config);
        Assert.Equal("1", numbers["bbc-one"]);
        Assert.Equal("70.5", numbers["cbbc"]);
        Assert.Equal("602", numbers["bbc-two"]);
        Assert.False(numbers.ContainsKey("bbc-alba"));
    }

    [Fact]
    public void GuideSettings_DescribeWhatChanged()
    {
        var before = Configuration.GuideSettings.From(new Configuration.PluginConfiguration());
        var after = Configuration.GuideSettings.From(new Configuration.PluginConfiguration
        {
            ShowChannelNumbers = true,
            ChannelNumbering = Configuration.ChannelNumberings.Sequential,
            ChannelNumberOffset = 500,
            GuideHours = 12,
            MaxBitrate = 3000000,
        });
        Assert.Equal(
            ["Channel numbers turned on", "Channel numbers: sequential", "Channel number offset: 0 to 500", "Guide hours: 28 to 12"],
            after.ChangesFrom(before));
        Assert.Empty(after.ChangesFrom(after));
    }

    [Fact]
    public void DuplicateSettings_AreAPendingChange()
    {
        var before = Configuration.GuideSettings.From(new Configuration.PluginConfiguration());
        var after = Configuration.GuideSettings.From(new Configuration.PluginConfiguration { DuplicatePriority = "Pluto\nBBC\nPlex" });
        Assert.Equal(["Duplicate check settings changed"], after.ChangesFrom(before));
    }

    [Fact]
    public void Playlist_LeavesOutDuplicates()
    {
        var config = new Configuration.PluginConfiguration { ApiKey = "k" };
        var m3u = Feeds.BuildM3u(config, "http://x/BbcLiveTv", new System.Collections.Generic.HashSet<string> { "bbc-news" });
        Assert.DoesNotContain("tvg-id=\"bbc-news\"", m3u, System.StringComparison.Ordinal);
        Assert.Contains("tvg-id=\"bbc-one\"", m3u, System.StringComparison.Ordinal);
    }

    [Fact]
    public void Dedupe_BbcIsFirstByDefault()
    {
        Assert.Equal("BBC\nPluto\nPlex\nSamsung", Jellyfin.Plugin.Shared.LiveTvDedupe.DedupeSettings.DefaultPriority);
        Assert.Equal("bbc one", Jellyfin.Plugin.Shared.LiveTvDedupe.ChannelDedupe.Clean("BBC One HD", false));
    }
}
