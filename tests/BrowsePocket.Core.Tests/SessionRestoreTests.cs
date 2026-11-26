using BrowsePocket.Data;
using Xunit;

namespace BrowsePocket.Core.Tests;

public class SessionRestoreTests
{
    private static SessionWindow Window(string url) => new() { Tabs = [new SessionTab(url, url)] };

    private static IEnumerable<string> Urls(IEnumerable<SessionWindow> windows) => windows.Select(w => w.Tabs[0].Url);

    [Fact]
    public void Tabs_left_by_a_crash_or_shutdown_are_asked_about()
    {
        var (open, ask) = new Session { Windows = [Window("https://a.example/")] }.AtStart(continueWhereLeftOff: false);
        Assert.Empty(open);
        Assert.Equal(["https://a.example/"], Urls(ask));
    }

    [Theory]
    [InlineData(true, false)]  // the person chose "Continue where I left off"
    [InlineData(false, true)]  // BrowsePocket restarted itself
    public void Chosen_and_own_restarts_open_without_asking(bool continueWhereLeftOff, bool resume)
    {
        var session = new Session { Windows = [Window("https://a.example/")], Resume = resume };
        var (open, ask) = session.AtStart(continueWhereLeftOff);
        Assert.Equal(["https://a.example/"], Urls(open));
        Assert.Empty(ask);
    }

    [Fact]
    public void An_unanswered_question_stays_and_gathers_what_a_second_crash_left()
    {
        var session = new Session { Windows = [Window("https://new.example/")], Unanswered = [Window("https://old.example/")] };
        var (open, ask) = session.AtStart(continueWhereLeftOff: false);
        Assert.Empty(open);
        Assert.Equal(["https://old.example/", "https://new.example/"], Urls(ask));
    }

    [Fact]
    public void A_restart_reopens_the_current_tabs_and_keeps_asking_about_the_old_ones()
    {
        var session = new Session { Windows = [Window("https://new.example/")], Unanswered = [Window("https://old.example/")], Resume = true };
        var (open, ask) = session.AtStart(continueWhereLeftOff: false);
        Assert.Equal(["https://new.example/"], Urls(open));
        Assert.Equal(["https://old.example/"], Urls(ask));
    }

    [Fact]
    public void Nothing_saved_asks_nothing()
    {
        var (open, ask) = new Session { Windows = [new SessionWindow()] }.AtStart(continueWhereLeftOff: false);
        Assert.Empty(open);
        Assert.Empty(ask);
    }

    [Fact]
    public void The_question_survives_the_session_file()
    {
        var path = Path.Combine(Path.GetTempPath(), $"bp-session-{Guid.NewGuid():N}.json");
        try
        {
            var store = new JsonStore<Session>(path);
            store.Save(new Session { Unanswered = [Window("https://a.example/")], Resume = true });
            var back = store.Load();
            Assert.True(back.Resume);
            Assert.Equal(["https://a.example/"], Urls(back.Unanswered));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
