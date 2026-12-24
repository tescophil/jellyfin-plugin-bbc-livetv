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
        var scan = new SubtitleScan();
        await new BbcClient(web, NullLogger<BbcClient>.Instance).ScanSubtitlesAsync(BbcChannel.All[0], scan, CancellationToken.None);
        var track = Assert.Single(scan.Tracks);
        Assert.Equal(("TTML", "en-GB", "DASH"), (track.Format, track.Language, track.Source));
        Assert.Contains("https://cdn/live.m3u8", web.Asked);
        Assert.DoesNotContain("http://cdn/plain.mpd", web.Asked);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not json")]
    [InlineData("""{"result":"geolocation"}""")]
    public void NoManifestsInAnUnusableAnswer(string? json) => Assert.Empty(BbcClient.DashManifests(json));

    private sealed class Web : HttpMessageHandler, IHttpClientFactory
    {
        public List<string> Asked { get; } = [];

        public HttpClient CreateClient(string name) => new(this, false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            Asked.Add(url);
            var body = url switch
            {
                _ when url.Contains("/iptv-all/", StringComparison.Ordinal) => """{"media":[{"kind":"video","connection":[{"transferFormat":"hls","protocol":"https","priority":"1","href":"https://cdn/live.m3u8"}]}]}""",
                _ when url.Contains("/pc/", StringComparison.Ordinal) => """{"media":[{"kind":"video","connection":[{"transferFormat":"dash","protocol":"http","priority":"1","href":"http://cdn/plain.mpd"},{"transferFormat":"dash","protocol":"https","priority":"2","href":"https://cdn/live.mpd"}]}]}""",
                "https://cdn/live.m3u8" => "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=1\nv.m3u8\n",
                "https://cdn/live.mpd" => """<MPD><Period><AdaptationSet lang="en-GB" mimeType="application/mp4"><Representation codecs="stpp"/></AdaptationSet></Period></MPD>""",
                _ => null,
            };
            return Task.FromResult(new HttpResponseMessage(body is null ? HttpStatusCode.NotFound : HttpStatusCode.OK) { Content = new StringContent(body ?? string.Empty), RequestMessage = request });
        }
    }
}
