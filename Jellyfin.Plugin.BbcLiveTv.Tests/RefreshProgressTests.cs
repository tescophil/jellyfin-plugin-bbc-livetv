using Jellyfin.Plugin.BbcLiveTv.Status;
using Xunit;

namespace Jellyfin.Plugin.BbcLiveTv.Tests;

public class RefreshProgressTests
{
    [Fact]
    public void OnlyGoesForwardThroughJellyfinsCleanUpPasses()
    {
        var progress = new RefreshProgress();
        progress.Reset();
        Assert.Equal(10, progress.Plugin(50).Percent);
        Assert.Equal(20, progress.Plugin(100).Percent);
        progress.JellyfinStarted(true);

        // Jellyfin's own figure: loading 0-100, then removing channels 0-100, then removing programmes 0-100
        double[] jellyfin = [0, 30, 60, 97, 100, 0, 50, 100, 0, 40, 100];
        var last = 20.0;
        foreach (var raw in jellyfin)
        {
            var (percent, _) = progress.Jellyfin(raw);
            Assert.True(percent >= last, $"went back from {last} to {percent} at {raw}");
            last = percent;
        }

        Assert.Equal(100, last);
        Assert.Equal("Jellyfin is removing old programmes", progress.Jellyfin(100).Stage);
    }

    [Fact]
    public void ARefreshStartedElsewhereUsesTheWholeBar()
    {
        var progress = new RefreshProgress();
        progress.JellyfinStarted(false);
        Assert.Equal(45, progress.Jellyfin(50).Percent);
        Assert.Equal("Jellyfin is loading the channels and programmes of all its tuners", progress.Jellyfin(60).Stage);
    }

    [Fact]
    public void ThePluginTaskHasTheWholeBarWhenJellyfinsGuideIsLeftAlone()
    {
        var progress = new RefreshProgress();
        Assert.Equal(50, progress.Plugin(50, 100).Percent);
        Assert.Equal(100, progress.Plugin(100, 100).Percent);
    }
}
