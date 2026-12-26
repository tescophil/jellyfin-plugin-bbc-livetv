using System;
using System.Linq;
using Jellyfin.Plugin.BbcLiveTv.Bbc;
using Xunit;

namespace Jellyfin.Plugin.BbcLiveTv.Tests;

public class BbcClientTests
{
    private static readonly Uri Master = new("https://cdn.example/x=4/i=urn:bbc:pips:service:bbc_one_hd/iptv_hd_abr_v1.m3u8");

    private const string Muxed = """
        #EXTM3U
        #EXT-X-VERSION:3
        #EXT-X-STREAM-INF:PROGRAM-ID=1,BANDWIDTH=128000,CODECS="mp4a.40.2"
        iptv_hd_abr_v1-audio=128000.m3u8
        #EXT-X-STREAM-INF:PROGRAM-ID=1,BANDWIDTH=1604000,CODECS="mp4a.40.2,avc1.4D401F",RESOLUTION=960x540
        iptv_hd_abr_v1-audio=128000-video=1604000.m3u8
        #EXT-X-STREAM-INF:PROGRAM-ID=1,BANDWIDTH=5070000,CODECS="mp4a.40.2,avc1.640020",RESOLUTION=1280x720
        iptv_hd_abr_v1-audio=128000-video=5070000.m3u8
        #EXT-X-STREAM-INF:PROGRAM-ID=1,BANDWIDTH=2812000,CODECS="mp4a.40.2,avc1.4D401F",RESOLUTION=960x540
        https://cdn.example/x=4/i=urn:bbc:pips:service:bbc_one_hd/iptv_hd_abr_v1-audio=128000-video=2812000.m3u8
        """;

    [Fact]
    public void PicksTheBestVideoVariant()
        => Assert.Equal(
            "https://cdn.example/x=4/i=urn:bbc:pips:service:bbc_one_hd/iptv_hd_abr_v1-audio=128000-video=5070000.m3u8",
            BbcClient.PickVariant(Master, Muxed, 0));

    [Fact]
    public void RespectsTheBitrateCap()
        => Assert.EndsWith("video=2812000.m3u8", BbcClient.PickVariant(Master, Muxed, 3000000), StringComparison.Ordinal);

    [Fact]
    public void FallsBackToTheLowestVariantWhenAllExceedTheCap()
        => Assert.EndsWith("video=1604000.m3u8", BbcClient.PickVariant(Master, Muxed, 100), StringComparison.Ordinal);

    [Fact]
    public void LeavesSeparateAudioToFfmpeg()
    {
        var playlist = "#EXTM3U\n#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID=\"a\",URI=\"audio.m3u8\"\n#EXT-X-STREAM-INF:BANDWIDTH=5000000,RESOLUTION=1280x720,AUDIO=\"a\"\nvideo.m3u8\n";
        Assert.Equal(Master.ToString(), BbcClient.PickVariant(Master, playlist, 0));
    }

    [Fact]
    public void ReadsTheSchedule()
    {
        var json = """
            {"schedule":{"elements":[
              {"id":"b1","type":"broadcast","scheduled_start":"2026-12-13T18:00:00.000Z","scheduled_end":"2026-12-13T18:30:00.000Z","repeat":true,
               "episode":{"title":"BBC News at Six","subtitle":"13/12/2026","tleo_id":"b007mpt4","synopses":{"small":"Short.","medium":"Medium."},
                          "labels":{"category":"News"},"images":{"standard":"https://ichef.bbci.co.uk/images/ic/{recipe}/p0.jpg"}}},
              {"id":"b2","scheduled_start":"x","episode":{"title":"Broken"}},
              {"id":"b3","scheduled_start":"2026-12-13T18:30:00Z","scheduled_end":"2026-12-13T19:00:00Z","episode":{}}
            ]}}
            """;
        var programme = Assert.Single(BbcClient.ParseSchedule(json));
        Assert.Equal("BBC News at Six", programme.Title);
        Assert.Equal("13/12/2026", programme.Subtitle);
        Assert.Equal("Medium.", programme.Description);
        Assert.Equal("News", programme.Category);
        Assert.Equal("https://ichef.bbci.co.uk/images/ic/640x360/p0.jpg", programme.ImageUrl);
        Assert.Equal(new DateTime(2026, 12, 13, 18, 0, 0, DateTimeKind.Utc), programme.Start);
        Assert.Equal(DateTimeKind.Utc, programme.Start.Kind);
        Assert.True(programme.IsRepeat);
        Assert.Equal("b007mpt4", programme.SeriesId);
    }

    [Fact]
    public void EveryChannelHasALogo()
        => Assert.All(BbcChannel.All, c => Assert.StartsWith("https://raw.githubusercontent.com/tescophil/jellyfin-plugin-bbc-livetv/main/images/channels/", c.LogoUrl, StringComparison.Ordinal));

    [Fact]
    public void PlaysOnlyTheChosenVariantWithAnAbsoluteUrl()
    {
        var playlist = BbcClient.BuildPlaylist(Master, Muxed, 0);
        Assert.Equal(
            "#EXTM3U\n#EXT-X-STREAM-INF:PROGRAM-ID=1,BANDWIDTH=5070000,CODECS=\"mp4a.40.2,avc1.640020\",RESOLUTION=1280x720\n"
            + "https://cdn.example/x=4/i=urn:bbc:pips:service:bbc_one_hd/iptv_hd_abr_v1-audio=128000-video=5070000.m3u8\n",
            playlist);
    }

    [Fact]
    public void MakesEveryUrlAbsoluteWhenAudioIsSeparate()
    {
        var playlist = BbcClient.BuildPlaylist(Master, "#EXTM3U\n#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID=\"a\",URI=\"audio.m3u8\"\n#EXT-X-STREAM-INF:BANDWIDTH=5000000,RESOLUTION=1280x720,AUDIO=\"a\"\nvideo.m3u8\n", 0);
        Assert.Contains("URI=\"https://cdn.example/x=4/i=urn:bbc:pips:service:bbc_one_hd/audio.m3u8\"", playlist, StringComparison.Ordinal);
        Assert.Contains("\nhttps://cdn.example/x=4/i=urn:bbc:pips:service:bbc_one_hd/video.m3u8\n", playlist, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Series 7: 7. Leopard", 7, 7)]
    [InlineData("40. Go Jetters", null, 40)]
    public void ReadsEpisodeNumbers(string subtitle, int? series, int episode)
        => Assert.Equal((series, episode), Feeds.ParseEpisodeNumbers(subtitle));

    [Theory]
    [InlineData("13/12/2026")]
    [InlineData("The Duke of Windsor")]
    [InlineData(null)]
    public void IgnoresTitlesWithoutEpisodeNumbers(string? subtitle)
        => Assert.Null(Feeds.ParseEpisodeNumbers(subtitle));

    [Fact]
    public void BuildsTheM3uPlaylist()
    {
        var config = new Configuration.PluginConfiguration { ApiKey = "k", DisabledChannels = ["bbc-two"] };
        var m3u = Feeds.BuildM3u(config, "http://localhost:8096/BbcLiveTv");
        Assert.StartsWith("#EXTM3U\n#EXTINF:-1 tvg-id=\"bbc-one\" tvg-name=\"BBC One\" tvg-logo=\"https://raw.githubusercontent.com/", m3u, StringComparison.Ordinal);
        Assert.Contains("tvg-chno=\"101\"", Feeds.BuildM3u(new Configuration.PluginConfiguration { ApiKey = "k", ShowChannelNumbers = true }, "http://x"), StringComparison.Ordinal);
        Assert.DoesNotContain("tvg-chno", m3u, StringComparison.Ordinal);
        Assert.Contains("\nhttp://localhost:8096/BbcLiveTv/live/bbc-one.ts?key=k\n", m3u, StringComparison.Ordinal);
        Assert.DoesNotContain("tvg-id=\"bbc-two\"", m3u, StringComparison.Ordinal);
        Assert.Contains("bbc-one-wales", m3u, StringComparison.Ordinal);
    }

    [Fact]
    public void AlwaysRepackagesEvenWhenOldSettingsHaveItOff()
    {
        const string Saved = "<PluginConfiguration><ApiKey>k</ApiKey><RepackageStreams>false</RepackageStreams><GuideHours>12</GuideHours></PluginConfiguration>";
        using var reader = new System.IO.StringReader(Saved);
        var config = (Configuration.PluginConfiguration)new System.Xml.Serialization.XmlSerializer(typeof(Configuration.PluginConfiguration)).Deserialize(reader)!;
        Assert.Equal(("k", 12), (config.ApiKey, config.GuideHours));
        var m3u = Feeds.BuildM3u(config, "http://localhost:8096/BbcLiveTv");
        Assert.Contains("/live/bbc-one.ts?key=k", m3u, StringComparison.Ordinal);
        Assert.DoesNotContain(".m3u8", m3u, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildsTheXmlTvGuide()
    {
        var channel = BbcChannel.Find("cbbc")!;
        var programme = new BbcProgramme("b1", new DateTime(2026, 12, 13, 9, 30, 0, DateTimeKind.Utc), new DateTime(2026, 12, 13, 10, 0, 0, DateTimeKind.Utc),
            "Deadly 60", "Series 7: 7. Leopard", "Steve & the leopard", null, "Factual", "https://img/x.jpg", "b00x", true, false, "p0abc");
        var xml = Feeds.BuildXmlTv([(channel, [programme])], true);
        var doc = System.Xml.Linq.XDocument.Parse(xml);
        var p = doc.Root!.Element("programme")!;
        Assert.Equal("20261213093000 +0000", p.Attribute("start")!.Value);
        Assert.Equal("cbbc", p.Attribute("channel")!.Value);
        Assert.Equal("Steve & the leopard", p.Element("desc")!.Value);
        Assert.Equal(["Factual", "Children"], p.Elements("category").Select(c => c.Value));
        Assert.Equal("6.6.", p.Elements("episode-num").Single(e => e.Attribute("system")!.Value == "xmltv_ns").Value);
        Assert.Equal("p0abc", p.Elements("episode-num").Single(e => e.Attribute("system")!.Value == "dd_progid").Value);
        Assert.NotNull(p.Element("previously-shown"));
        Assert.Equal("https://img/x.jpg", p.Element("icon")!.Attribute("src")!.Value);
        Assert.Equal("CBBC", doc.Root.Element("channel")!.Element("display-name")!.Value);
    }

    [Fact]
    public void ChannelIdsAreUnique()
        => Assert.Equal(BbcChannel.All.Count, BbcChannel.All.Select(c => c.Id).Distinct().Count());
}
