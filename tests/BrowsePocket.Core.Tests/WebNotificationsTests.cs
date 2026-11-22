using BrowsePocket.Browser;
using Xunit;

namespace BrowsePocket.Core.Tests;

public class WebNotificationsTests
{
    [Fact]
    public void Text_is_one_clean_line()
    {
        Assert.Equal("New message from Sam", WebNotifications.Clean("  New \r\n message\tfrom ​ Sam ", 100));
        Assert.Equal("", WebNotifications.Clean(null, 10));
        Assert.Equal("", WebNotifications.Clean(" \n\t ", 10));
    }

    [Fact]
    public void Bidi_overrides_and_control_characters_are_dropped()
    {
        // A right-to-left override can make "evil.exe" read as "exe.live": never pass it on.
        Assert.Equal("see evilexe", WebNotifications.Clean("see ‮evil\u0007exe", 50));
    }

    [Fact]
    public void Long_text_is_cut_with_an_ellipsis()
    {
        var cut = WebNotifications.Clean(new string('a', 500), WebNotifications.MaxBody);
        Assert.True(cut.Length <= WebNotifications.MaxBody);
        Assert.EndsWith("…", cut);
        Assert.Equal("short", WebNotifications.Clean("short", WebNotifications.MaxBody));
    }

    [Fact]
    public void A_cut_never_splits_an_emoji()
    {
        var text = new string('a', 98) + "😀😀😀";
        var cut = WebNotifications.Clean(text, 100);
        Assert.True(cut.Length <= 100);
        Assert.False(char.IsHighSurrogate(cut[^2]), "ended in half an emoji");
    }

    [Fact]
    public void Markup_stays_text()
    {
        // The toast is made from text only, so this is shown as written, not run.
        Assert.Equal("<b>hi</b> <image src=x>", WebNotifications.Clean("<b>hi</b>\n<image src=x>", 100));
    }

    [Fact]
    public void The_same_tag_from_the_same_site_names_the_same_toast()
    {
        var a = WebNotifications.TagFor("https://chat.example", "thread-1");
        Assert.Equal(a, WebNotifications.TagFor("HTTPS://CHAT.EXAMPLE", "thread-1"));
        Assert.NotEqual(a, WebNotifications.TagFor("https://chat.example", "thread-2"));
        Assert.NotEqual(a, WebNotifications.TagFor("https://other.example", "thread-1"));
        Assert.True(a.Length <= 64);
    }

    [Fact]
    public void A_burst_from_one_site_is_held_and_others_are_not_affected()
    {
        var now = new DateTimeOffset(2026, 11, 22, 12, 0, 0, TimeSpan.Zero);
        var limiter = new NotificationLimiter(() => now, max: 3);
        for (var i = 0; i < 3; i++) Assert.Equal(NotificationLimiter.Verdict.Show, limiter.Check("https://spam.example"));
        Assert.Equal(NotificationLimiter.Verdict.StartedHolding, limiter.Check("https://spam.example"));
        Assert.Equal(NotificationLimiter.Verdict.Dropped, limiter.Check("https://spam.example"));
        Assert.Equal(NotificationLimiter.Verdict.Show, limiter.Check("https://calm.example"));
    }

    [Fact]
    public void A_site_is_let_through_again_once_it_has_been_quiet()
    {
        var now = new DateTimeOffset(2026, 11, 22, 12, 0, 0, TimeSpan.Zero);
        var limiter = new NotificationLimiter(() => now, max: 2, window: TimeSpan.FromMinutes(1));
        limiter.Check("https://a.example"); limiter.Check("https://a.example");
        Assert.NotEqual(NotificationLimiter.Verdict.Show, limiter.Check("https://a.example"));
        now = now.AddMinutes(2);
        Assert.Equal(NotificationLimiter.Verdict.Show, limiter.Check("https://a.example"));
        // ...and it can be told about the next burst again.
        limiter.Check("https://a.example");
        Assert.Equal(NotificationLimiter.Verdict.StartedHolding, limiter.Check("https://a.example"));
    }
}
