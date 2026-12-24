using System.Linq;
using Jellyfin.Plugin.BbcLiveTv.Bbc;
using Jellyfin.Plugin.Shared.Logos;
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


    [Theory]
    [InlineData(false, 640, 360)]
    [InlineData(true, 400, 600)]
    public void EveryChannelLogoRendersOnACard(bool tall, int width, int height)
    {
        var assembly = typeof(ChannelLogoFiles).Assembly;
        foreach (var channel in BbcChannel.All.Where(c => c.Logo is not null))
        {
            using var stream = assembly.GetManifestResourceStream("logos." + channel.Logo)!;
            using var buffer = new System.IO.MemoryStream();
            stream.CopyTo(buffer);
            var card = LogoCanvas.Render(buffer.ToArray(), tall);
            Assert.NotNull(card);
            using var bitmap = SkiaSharp.SKBitmap.Decode(card);
            Assert.Equal((width, height), (bitmap.Width, bitmap.Height));
        }
    }
}
