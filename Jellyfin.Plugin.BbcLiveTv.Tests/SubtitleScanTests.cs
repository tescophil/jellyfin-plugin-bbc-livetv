using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.BbcLiveTv.Bbc;
using Jellyfin.Plugin.Shared.Subtitles;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.BbcLiveTv.Tests;

public class SubtitleScanTests
{
    [Fact]
    public async Task FindsSubtitlesThatAreOnlyInTheDashStream()
    {
        var web = new Web();
        var (scan, notes) = await new BbcClient(web, NullLogger<BbcClient>.Instance).ScanSubtitlesAsync(BbcChannel.All[0], CancellationToken.None);
        var track = Assert.Single(scan.Tracks);
        Assert.Equal(("TTML", "en-GB", "DASH"), (track.Format, track.Language, track.Source));
        Assert.Contains("https://cdn/live.m3u8", web.Asked);
        Assert.Equal(
            ["HLS playlist has: no separate tracks", "BBC offers for iptv-all: video hls x1", "BBC offers for pc: video dash x2", "DASH manifest (pc) has: application/mp4 stpp"],
            notes);
    }

    [Fact]
    public async Task NothingFoundWithoutADashManifestIsNotAnAnswer()
    {
        var web = new Web { NoDash = true };
        var (scan, notes) = await new BbcClient(web, NullLogger<BbcClient>.Instance).ScanSubtitlesAsync(BbcChannel.All[0], CancellationToken.None);
        Assert.False(scan.Looked);
        Assert.Contains("http://cdn/plain.mpd", web.Asked);
        Assert.Equal(3, notes.Count);
    }

    // The shape of what the BBC offered on 24 December 2026, by the log: captions as DASH streams of their own
    private const string Offer = """{"media":[{"kind":"video","connection":[{"transferFormat":"dash","protocol":"https","priority":"1","href":"https://cdn/live.mpd"},{"transferFormat":"hls","protocol":"https","priority":"1","href":"https://cdn/live.m3u8"}]},{"kind":"captions","type":"TYPE","connection":[{"transferFormat":"dash","protocol":"https","priority":"2","href":"https://cdn/gone.mpd"},{"transferFormat":"dash","protocol":"https","priority":"5","href":"https://cdn/captions.mpd"}]}]}""";

    [Fact]
    public async Task FindsSubtitlesInACaptionsStreamOfTheirOwn()
    {
        var web = new Web
        {
            Offer = Offer,
            Captions = """<MPD type="dynamic"><Period><AdaptationSet lang="en-GB" mimeType="application/mp4"><SegmentTemplate media="$Number$.m4s" timescale="1000" duration="3840"/><Representation id="c" codecs="stpp.ttml.im1t"/></AdaptationSet></Period></MPD>""",
        };
        var (scan, notes) = await new BbcClient(web, NullLogger<BbcClient>.Instance).ScanSubtitlesAsync(BbcChannel.All[0], CancellationToken.None);
        var track = Assert.Single(scan.Tracks);
        Assert.Equal(("TTML", "en-GB", "DASH"), (track.Format, track.Language, track.Source));
        Assert.DoesNotContain("https://cdn/live.mpd", web.Asked); // the picture's manifest says nothing about them
        Assert.Equal(
            "Captions manifest (iptv-all) has: application/mp4 stpp; MPD: type=dynamic; SegmentTemplate: media=$Number$.m4s timescale=1000 duration=3840; Representation: id=c codecs=stpp.ttml.im1t",
            notes[^1]);
    }

    [Theory]
    [InlineData("application/ttml+xml", null, "TTML")]
    [InlineData("application/ttaf+xml", "<MPD><Period/></MPD>", "TTML")]
    [InlineData("", "not a manifest", "Captions")]
    public async Task TakesTheBbcsWordForItWhenTheManifestDoesNotHelp(string type, string? manifest, string format)
    {
        var web = new Web { Offer = Offer.Replace("TYPE", type, StringComparison.Ordinal), Captions = manifest };
        var (scan, _) = await new BbcClient(web, NullLogger<BbcClient>.Instance).ScanSubtitlesAsync(BbcChannel.All[0], CancellationToken.None);
        Assert.True(scan.Looked);
        Assert.Equal((format, "DASH"), (Assert.Single(scan.Tracks).Format, scan.Tracks[0].Source));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not json")]
    [InlineData("""{"result":"geolocation"}""")]
    public void NoManifestsInAnUnusableAnswer(string? json) => Assert.Empty(BbcClient.DashManifests(json));

    private sealed class Web : HttpMessageHandler, IHttpClientFactory
    {
        public bool NoDash { get; init; }

        public string? Offer { get; init; }

        public string? Captions { get; init; }

        public List<string> Asked { get; } = [];

        public HttpClient CreateClient(string name) => new(this, false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            Asked.Add(url);
            var body = url switch
            {
                _ when Offer is not null && url.Contains("/iptv-all/", StringComparison.Ordinal) => Offer,
                "https://cdn/captions.mpd" => Captions,
                _ when url.Contains("/iptv-all/", StringComparison.Ordinal) => """{"media":[{"kind":"video","connection":[{"transferFormat":"hls","protocol":"https","priority":"1","href":"https://cdn/live.m3u8"}]}]}""",
                _ when url.Contains("/pc/", StringComparison.Ordinal) => """{"media":[{"kind":"video","connection":[{"transferFormat":"dash","protocol":"http","priority":"1","href":"http://cdn/plain.mpd"},{"transferFormat":"dash","protocol":"https","priority":"2","href":"https://cdn/live.mpd"}]}]}""",
                "https://cdn/live.m3u8" => "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=1\nv.m3u8\n",
                "https://cdn/live.mpd" when !NoDash => """<MPD><Period><AdaptationSet lang="en-GB" mimeType="application/mp4"><Representation codecs="stpp"/></AdaptationSet></Period></MPD>""",
                _ => null,
            };
            return Task.FromResult(new HttpResponseMessage(body is null ? HttpStatusCode.NotFound : HttpStatusCode.OK) { Content = new StringContent(body ?? string.Empty), RequestMessage = request });
        }
    }
}
