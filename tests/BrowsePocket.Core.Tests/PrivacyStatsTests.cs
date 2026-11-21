using BrowsePocket.Blocking;
using Xunit;

namespace BrowsePocket.Core.Tests;

public class PrivacyStatsTests
{
    private static readonly DateOnly Today = new(2026, 11, 21);

    [Fact]
    public void Counts_add_up_by_period_site_and_tracker()
    {
        var stats = new PrivacyStats(null);
        for (var i = 0; i < 5; i++) stats.Record(Today, "news.example", "doubleclick.net");
        for (var i = 0; i < 2; i++) stats.Record(Today.AddDays(-1), "shop.example", "facebook.net");
        stats.Record(Today.AddDays(-20), "old.example", "tracker.example");

        var week = stats.Summarize(Today, 7);
        Assert.Equal(7, week.Blocked);
        Assert.Equal(8, week.AllTime);
        Assert.Equal(7 * PrivacyStats.EstimatedBytesPerRequest, week.BytesSaved);
        Assert.Equal("doubleclick.net", week.TopTrackers[0].Key);
        Assert.Equal(5, week.TopTrackers[0].Value);
        Assert.Equal(["news.example", "shop.example"], week.TopSites.Select(p => p.Key));
        Assert.Equal([0, 0, 0, 0, 0, 2, 5], week.LastSevenDays);
        Assert.Equal(Today, week.CountingSince);

        Assert.Equal(8, stats.Summarize(Today, 30).Blocked);
    }

    [Fact]
    public void Clearing_from_a_day_removes_those_days_and_their_share_of_the_total()
    {
        var stats = new PrivacyStats(null);
        stats.Record(Today.AddDays(-3), "a.example", "t.example");
        stats.Record(Today, "b.example", "t.example");
        stats.Record(Today, "b.example", "t.example");

        stats.Clear(Today);
        var summary = stats.Summarize(Today, 7);
        Assert.Equal(1, summary.Blocked);
        Assert.Equal(1, summary.AllTime);
        Assert.DoesNotContain(summary.TopSites, p => p.Key == "b.example");

        stats.Clear(null);
        var empty = stats.Summarize(Today, 7);
        Assert.Equal(0, empty.AllTime);
        Assert.Null(empty.CountingSince);
    }

    [Fact]
    public void Old_days_are_pruned_but_the_all_time_total_keeps_them()
    {
        var stats = new PrivacyStats(null);
        stats.Record(Today.AddDays(-(PrivacyStats.KeepDays + 5)), "a.example", "t.example");
        stats.Record(Today, "a.example", "t.example");
        stats.Prune(Today);
        var summary = stats.Summarize(Today, 0);
        Assert.Equal(1, summary.Blocked);
        Assert.Equal(2, summary.AllTime);
    }

    [Fact]
    public void Counts_survive_a_save_and_a_reload()
    {
        var path = Path.Combine(Path.GetTempPath(), $"bp-stats-{Guid.NewGuid():N}.json");
        try
        {
            var stats = new PrivacyStats(path);
            stats.Record(Today, "a.example", "t.example");
            stats.SaveIfChanged();
            var again = new PrivacyStats(path).Summarize(Today, 7);
            Assert.Equal(1, again.Blocked);
            Assert.Equal("t.example", again.TopTrackers.Single().Key);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_damaged_file_starts_from_zero()
    {
        var path = Path.Combine(Path.GetTempPath(), $"bp-stats-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, "{ not json");
            Assert.Equal(0, new PrivacyStats(path).Summarize(Today, 7).AllTime);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
