using BrowsePocket.Browser;
using Xunit;

namespace BrowsePocket.Core.Tests;

public class MediaSnifferTests
{
    [Fact]
    public void A_whole_video_file_is_found()
    {
        var find = MediaSniffer.Classify("https://cdn.example.com/clips/a.mp4?sig=1", 200, "video/mp4", 25_000_000, null);
        Assert.NotNull(find);
        Assert.Equal("video", find.Kind);
        Assert.Equal(25_000_000, find.Bytes);
        Assert.Equal("Video · 23.8 MB", find.Describe());
    }

    [Fact]
    public void Audio_is_found_and_labelled_as_audio()
    {
        var find = MediaSniffer.Classify("https://cdn.example.com/talk.mp3", 200, "audio/mpeg; charset=binary", 9_000_000, null);
        Assert.Equal("audio", find?.Kind);
    }

    [Fact]
    public void A_ranged_reply_from_the_start_uses_the_total_size()
    {
        var find = MediaSniffer.Classify("https://cdn.example.com/a.mp4", 206, "video/mp4", 1_048_576, "bytes 0-1048575/52428800");
        Assert.Equal(52_428_800, find?.Bytes);
    }

    [Theory]
    [InlineData("bytes 1048576-2097151/52428800")]
    [InlineData("bytes 0-99/*")]
    [InlineData("garbage")]
    [InlineData(null)]
    public void A_ranged_reply_from_the_middle_or_of_unknown_size_is_not_a_file(string? range)
    {
        Assert.Null(MediaSniffer.Classify("https://cdn.example.com/a.mp4", 206, "video/mp4", 1_000_000, range));
    }

    [Theory]
    [InlineData("https://rr1.googlevideo.com/videoplayback?id=1&range=0-100")]
    [InlineData("https://cdn.example.com/v/segment-12.mp4")]
    [InlineData("https://cdn.example.com/v/seg-3-v1-a1.ts")]
    [InlineData("https://cdn.example.com/v/init.m4s")]
    public void Pieces_of_an_adaptive_stream_are_left_out(string url)
    {
        Assert.Null(MediaSniffer.Classify(url, 200, "video/mp4", 5_000_000, null));
    }

    [Theory]
    [InlineData("https://cdn.example.com/a.png", "image/png", 5_000_000L)]
    [InlineData("https://cdn.example.com/page", "text/html", 5_000_000L)]
    [InlineData("https://cdn.example.com/ping.mp3", "audio/mpeg", 20_000L)] // a click sound
    [InlineData("https://cdn.example.com/live.mp4", "video/mp4", null)] // no size: a live stream
    public void Other_things_and_tiny_files_are_ignored(string url, string type, long? length)
    {
        Assert.Null(MediaSniffer.Classify(url, 200, type, length, null));
    }

    [Theory]
    [InlineData(404)]
    [InlineData(304)]
    [InlineData(500)]
    public void Failed_replies_are_ignored(int status)
    {
        Assert.Null(MediaSniffer.Classify("https://cdn.example.com/a.mp4", status, "video/mp4", 9_000_000, null));
    }

    [Theory]
    [InlineData("https://cdn.example.com/master.m3u8", "application/vnd.apple.mpegurl")]
    [InlineData("https://cdn.example.com/index.m3u8?token=x", "application/x-mpegURL")]
    [InlineData("https://cdn.example.com/manifest.mpd", "application/dash+xml")]
    public void Stream_playlists_are_found(string url, string type)
    {
        var find = MediaSniffer.Classify(url, 200, type, 800, null);
        Assert.Equal("stream", find?.Kind);
        Assert.Equal(-1, find!.Bytes);
    }

    [Fact]
    public void A_playlist_address_that_returns_a_web_page_is_ignored()
    {
        Assert.Null(MediaSniffer.Classify("https://cdn.example.com/index.m3u8", 200, "text/html", 800, null));
    }

    [Fact]
    public void Local_and_non_web_addresses_are_ignored()
    {
        Assert.Null(MediaSniffer.Classify("blob:https://example.com/abc", 200, "video/mp4", 9_000_000, null));
        Assert.Null(MediaSniffer.Classify("file:///c:/a.mp4", 200, "video/mp4", 9_000_000, null));
    }

    [Fact]
    public void The_same_file_with_a_new_signature_has_the_same_key()
    {
        var a = new MediaFind("https://cdn.example.com/a.mp4?sig=1", "video", "video/mp4", 9_000_000);
        var b = new MediaFind("https://cdn.example.com/a.mp4?sig=2&x=3", "video", "video/mp4", 9_000_000);
        var c = new MediaFind("https://cdn.example.com/b.mp4?sig=1", "video", "video/mp4", 9_000_000);
        Assert.Equal(a.Key, b.Key);
        Assert.NotEqual(a.Key, c.Key);
    }

    [Theory]
    [InlineData("https://x.com/a.mp4", "video/mp4", true)]
    [InlineData("https://x.com/a", "AUDIO/mpeg", true)]
    [InlineData("https://x.com/a", "application/vnd.apple.mpegurl", true)]
    [InlineData("https://x.com/index.m3u8?t=1", "", true)]
    [InlineData("https://x.com/index.m3u8", "text/html", false)]
    [InlineData("https://x.com/page", "text/html", false)]
    [InlineData("https://x.com/a.png", "image/png", false)]
    public void The_quick_prefilter_passes_only_possible_media(string url, string type, bool expected)
    {
        Assert.Equal(expected, MediaSniffer.MightBeMedia(url, type));
    }
}
