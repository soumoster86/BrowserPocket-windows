using BrowsePocket.Browser;
using BrowsePocket.Data;
using Xunit;

namespace BrowsePocket.Core.Tests;

public class LookalikeTests
{
    [Theory]
    [InlineData("paypa1.com", "PayPal")]
    [InlineData("www.paypa1.com", "PayPal")]
    [InlineData("rnicrosoft.com", "Microsoft")]
    [InlineData("g00gle.com", "Google")]
    [InlineData("arnazon.com", "Amazon")]
    [InlineData("netfliix.com", "Netflix")]
    [InlineData("paypall.com", "PayPal")]
    [InlineData("gogole.com", "Google")]
    [InlineData("paypal.com.sign-in.net", "PayPal")]
    [InlineData("login.paypal.evil.org", "PayPal")]
    [InlineData("secure-paypal.com", "PayPal")]
    [InlineData("paypal.github.io", "PayPal")]
    [InlineData("xn--pypal-4ve.com", "PayPal")] // pаypal with a Cyrillic а
    public void Flags_names_made_to_pass_for_a_known_site(string host, string brand)
    {
        var match = Lookalike.Check(host);
        Assert.NotNull(match);
        Assert.Equal(brand, match.Brand);
        Assert.False(string.IsNullOrWhiteSpace(match.Why));
        Assert.NotEmpty(match.RealSite);
    }

    [Theory]
    [InlineData("paypal.com")]
    [InlineData("www.paypal.com")]
    [InlineData("accounts.google.com")]
    [InlineData("google.co.uk")]
    [InlineData("amazon.in")]
    [InlineData("docs.microsoft.com")]
    [InlineData("example.com")]
    [InlineData("bing.com")]
    [InlineData("apple.org")]
    [InlineData("wikipedia.org")]
    [InlineData("localhost")]
    [InlineData("192.168.1.10")]
    [InlineData("nas.local")]
    [InlineData("github.com")]
    [InlineData("zoom.us")]
    [InlineData("stripe.com")]
    [InlineData("zooms.com")] // too short a brand name for a one-letter match
    [InlineData("shop.example.co.uk")]
    public void Leaves_ordinary_sites_alone(string host) => Assert.Null(Lookalike.Check(host));

    [Fact]
    public void A_name_mixing_alphabets_is_flagged_even_for_an_unknown_brand()
    {
        // "exаmple" with a Cyrillic а
        var match = Lookalike.Check(new System.Globalization.IdnMapping().GetAscii("exаmple.com"));
        Assert.NotNull(match);
    }

    [Fact]
    public void A_name_wholly_in_another_alphabet_is_not_flagged()
    {
        Assert.Null(Lookalike.Check(new System.Globalization.IdnMapping().GetAscii("пример.рф")));
    }

    [Fact]
    public void The_warning_setting_is_on_by_default_and_survives_a_backup()
    {
        Assert.True(new Settings().LookalikeWarnings);
        var off = new Settings { LookalikeWarnings = false };
        var restored = BrowserData.ImportPreferences(new Settings(), BrowserData.ExportPreferences(off));
        Assert.False(restored.LookalikeWarnings);
    }
}
