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

    // The shape of what the BBC offers: captions as numbered pieces of their own
    private const string Offer = """{"media":[{"kind":"captions","type":"TYPE","connection":[{"transferFormat":"dash","protocol":"http","priority":"10","href":"http://cdn/t=3840/s=caption1/$Number$.m4s"},{"transferFormat":"dash","protocol":"https","priority":"10","href":"https://cdn/t=3840/s=caption1/$Number$.m4s"}]},{"kind":"video","connection":[{"transferFormat":"dash","protocol":"https","priority":"1","href":"https://cdn/live.mpd"},{"transferFormat":"hls","protocol":"https","priority":"1","href":"https://cdn/live.m3u8"}]}]}""";

    private const string Quiet = """<?xml version='1.0' encoding='UTF-8'?><tt xmlns="http://www.w3.org/ns/ttml"><body><div><p xml:id="s1"/></div></body></tt>""";

    [Theory]
    [InlineData("application/ttml+xml;codecs=etd2|im1t", "talk", "TTML", true, "words seen")]
    [InlineData("application/ttml+xml", "quiet", "TTML", false, "no words just then")]
    [InlineData("", "gone", "Captions", false, "no piece could be read from cdn")]
    [InlineData("application/ttml+xml", "second", "TTML", true, "words seen")]
    public async Task LooksForWordsInTheCaptionsPieces(string type, string pieces, string format, bool seen, string note)
    {
        var offer = Offer.Replace("TYPE", type, StringComparison.Ordinal);
        if (pieces == "second")
        {
            // The first server is blocked or down
            offer = offer.Replace("https://cdn/t=3840", "https://dead/t=3840", StringComparison.Ordinal);
        }

        var web = new Web { Offer = offer, Captions = pieces switch { "talk" or "second" => CaptionTests.Piece, "quiet" => Quiet, _ => null } };
        var (scan, notes) = await new BbcClient(web, NullLogger<BbcClient>.Instance).ScanSubtitlesAsync(BbcChannel.All[0], CancellationToken.None);
        var track = Assert.Single(scan.Tracks);
        Assert.Equal((true, format, "DASH", seen), (scan.Looked, track.Format, track.Source, track.Seen));
        Assert.Equal(seen ? "Is that so? It is." : null, scan.Words);
        Assert.Equal($"Captions (iptv-all, {type}): {note}", notes[^1]);
        Assert.DoesNotContain("https://cdn/live.mpd", web.Asked);
        var number = long.Parse(web.Asked.First(a => a.Contains("/t=3840/", StringComparison.Ordinal)).Split('/', '.')[^2], System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange((DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 3.84) - number, 6, 11);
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
                _ when url.Contains("/s=caption1/", StringComparison.Ordinal) && !url.Contains("dead", StringComparison.Ordinal) => Captions,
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
