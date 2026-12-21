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


    [Fact]
    public void EveryChannelLogoRendersOnA16By9Card()
    {
        var assembly = typeof(ChannelLogoFiles).Assembly;
        foreach (var channel in BbcChannel.All.Where(c => c.Logo is not null))
        {
            using var stream = assembly.GetManifestResourceStream("logos." + channel.Logo)!;
            using var buffer = new System.IO.MemoryStream();
            stream.CopyTo(buffer);
            var card = LogoCanvas.Render(buffer.ToArray());
            Assert.NotNull(card);
            using var bitmap = SkiaSharp.SKBitmap.Decode(card);
            Assert.Equal((640, 360), (bitmap.Width, bitmap.Height));
        }
    }
}
