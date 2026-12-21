using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.BbcLiveTv.Bbc;
using Jellyfin.Plugin.BbcLiveTv.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.BbcLiveTv.Tests;

public sealed class GuideStoreTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), "bbc-guide-test-" + Guid.NewGuid().ToString("N") + ".json");
    private readonly FakeHandler _handler = new();

    public void Dispose()
    {
        _handler.Dispose();
        File.Delete(_path);
    }

    [Fact]
    public async Task ServesTheSavedGuideWithoutFetchingAgain()
    {
        var config = new PluginConfiguration { GuideHours = 4, DisabledChannels = BbcChannel.All.Skip(2).Select(c => c.Id).ToArray() };
        var run = await NewStore().UpdateAsync(config, null, CancellationToken.None);
        Assert.Equal(2, run.Channels);
        Assert.Equal(4, run.Hours);
        Assert.True(run.Programmes > 0);
        Assert.True(File.Exists(_path));

        // A new store (as after a restart) answers from the saved file
        var requests = _handler.Requests;
        var store = NewStore();
        var channels = Feeds.EnabledChannels(config).ToList();
        var schedules = await store.ForGuideAsync(channels, config, CancellationToken.None);
        Assert.Equal(requests, _handler.Requests);
        Assert.All(schedules, s => Assert.NotEmpty(s.Programmes));
        Assert.Equal(run.Finished, store.Last!.Finished);
    }

    [Fact]
    public async Task FetchesAChannelMissingFromTheSavedGuide()
    {
        var config = new PluginConfiguration { GuideHours = 4, DisabledChannels = BbcChannel.All.Skip(1).Select(c => c.Id).ToArray() };
        var store = NewStore();
        await store.UpdateAsync(config, null, CancellationToken.None);
        var requests = _handler.Requests;

        var both = BbcChannel.All.Take(2).ToList();
        var schedules = await store.ForGuideAsync(both, config, CancellationToken.None);
        Assert.True(_handler.Requests > requests);
        Assert.All(schedules, s => Assert.NotEmpty(s.Programmes));
    }

    private GuideStore NewStore()
        => new(new BbcClient(new FakeFactory(_handler), NullLogger<BbcClient>.Instance), NullLogger<GuideStore>.Instance, _path);

    private sealed class FakeFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, false);
    }

    private static string Iso(DateTime utc) => utc.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);

    private sealed class FakeHandler : HttpMessageHandler
    {
        private int _requests;

        public int Requests => _requests;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requests);
            var now = DateTime.UtcNow;
            var start = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0, DateTimeKind.Utc);
            var elements = string.Join(",", Enumerable.Range(-1, 6).Select(i =>
                "{\"id\":\"p" + i + "\",\"type\":\"broadcast\",\"scheduled_start\":\"" + Iso(start.AddHours(i)) + "\",\"scheduled_end\":\"" + Iso(start.AddHours(i + 1)) + "\",\"episode\":{\"title\":\"Show " + i + "\"}}"));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"schedule\":{\"elements\":[" + elements + "]}}"),
            });
        }
    }
}
