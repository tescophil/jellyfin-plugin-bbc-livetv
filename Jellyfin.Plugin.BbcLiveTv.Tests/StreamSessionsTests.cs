using System;
using System.Linq;
using Jellyfin.Plugin.BbcLiveTv.Bbc;
using Xunit;

namespace Jellyfin.Plugin.BbcLiveTv.Tests;

public class StreamSessionsTests
{
    private static readonly Uri Media = new("https://cdn.example/x=4/bbc_one_hd/iptv_hd_abr_v1-video=5070000.m3u8");

    private static string Live(int segments, bool ended = false)
        => "#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-TARGETDURATION:4\n#EXT-X-MEDIA-SEQUENCE:100\n"
            + string.Concat(Enumerable.Range(100, segments).Select(n => $"#EXT-X-PROGRAM-DATE-TIME:2026-12-17T12:00:00Z\n#EXTINF:3.84,\nseg-{n}.ts\n"))
            + (ended ? "#EXT-X-ENDLIST\n" : string.Empty);

    private static string[] Segments(string playlist)
        => playlist.Split('\n').Where(l => l.Length > 0 && !l.StartsWith('#')).ToArray();

    [Fact]
    public void HoldsBackTheNewestSegmentsOnTheFirstFetch()
    {
        var segments = Segments(StreamSessions.BuildMediaPlaylist(Media, Live(20), 15));
        Assert.Equal(16, segments.Length);
        Assert.Equal("https://cdn.example/x=4/bbc_one_hd/seg-115.ts", segments[^1]);
    }

    [Fact]
    public void KeepsEverythingAfterwards()
        => Assert.Equal(20, Segments(StreamSessions.BuildMediaPlaylist(Media, Live(20), 0)).Length);

    [Fact]
    public void KeepsAFewSegmentsOfAShortPlaylist()
        => Assert.Equal(4, Segments(StreamSessions.BuildMediaPlaylist(Media, Live(6), 60)).Length);

    [Fact]
    public void LeavesAFinishedPlaylistWhole()
        => Assert.Equal(20, Segments(StreamSessions.BuildMediaPlaylist(Media, Live(20, true), 15)).Length);

    [Fact]
    public void PointsTheStreamAtItsOwnPlaylistCopies()
    {
        var sessions = new StreamSessions();
        string? token = null;
        var playlist = sessions.Start("#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=5070000,RESOLUTION=1280x720\nhttps://cdn.example/v.m3u8\n", (t, i) =>
        {
            token = t;
            return $"http://jf/BbcLiveTv/media/{t}/{i}.m3u8";
        });

        Assert.Contains($"http://jf/BbcLiveTv/media/{token}/0.m3u8", playlist, StringComparison.Ordinal);
        Assert.Equal("https://cdn.example/v.m3u8", sessions.Lookup(token!, 0, out var first));
        Assert.True(first);
        sessions.Lookup(token!, 0, out first);
        Assert.False(first);
        Assert.Null(sessions.Lookup("nope", 0, out _));
    }
}
