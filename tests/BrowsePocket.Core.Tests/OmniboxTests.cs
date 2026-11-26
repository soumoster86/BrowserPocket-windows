using BrowsePocket.Browser;

namespace BrowsePocket.Core.Tests;

/// <summary>A port of the Android OmniboxTest: omnibox text is an address or a search.</summary>
public class OmniboxTests
{
    private const string Duck = "https://duckduckgo.com/?q=%s";

    [Fact]
    public void AddressesWithASchemeLoadAsTyped()
    {
        Assert.Equal("https://example.com/a?b=1", UrlInput.ToAddress("https://example.com/a?b=1"));
        Assert.Equal("http://example.com", UrlInput.ToAddress("  http://example.com  "));
        Assert.Equal("about:blank", UrlInput.ToAddress("about:blank"));
    }

    [Fact]
    public void HostsWithAKnownEndingGetHttps()
    {
        Assert.Equal("https://example.dk", UrlInput.ToAddress("example.dk"));
        Assert.Equal("https://news.example.co.uk/world", UrlInput.ToAddress("news.example.co.uk/world"));
        Assert.Equal("https://example.com:8443/x", UrlInput.ToAddress("example.com:8443/x"));
        Assert.Equal("https://portal.icu", UrlInput.ToAddress("portal.icu"));
        Assert.Equal("https://demo.quest/app", UrlInput.ToAddress("demo.quest/app"));
    }

    [Fact]
    public void LocalNamesAndIpAddressesGetHttp()
    {
        Assert.Equal("http://localhost", UrlInput.ToAddress("localhost"));
        Assert.Equal("http://localhost:8080/admin", UrlInput.ToAddress("localhost:8080/admin"));
        Assert.Equal("http://192.168.1.1", UrlInput.ToAddress("192.168.1.1"));
        Assert.Equal("http://printer.local", UrlInput.ToAddress("printer.local"));
    }

    [Fact]
    public void EverythingElseIsSearched()
    {
        Assert.Null(UrlInput.ToAddress("how tall is everest"));
        Assert.Null(UrlInput.ToAddress("kotlin"));
        // A dot alone does not make an address: the ending has to be a real one.
        Assert.Null(UrlInput.ToAddress("node.js"));
        Assert.Null(UrlInput.ToAddress("someone@example.com"));
        Assert.Null(UrlInput.ToAddress(""));
    }

    [Fact]
    public void DangerousSchemesAreNeverLoadedFromTheAddressBar()
    {
        Assert.Null(UrlInput.ToAddress("javascript:alert(1)"));
        Assert.Null(UrlInput.ToAddress("file:///C:/Users/secret.txt"));
        Assert.Null(UrlInput.ToAddress("content://com.android.contacts/contacts"));
        Assert.Null(UrlInput.ToAddress("intent://scan/#Intent;scheme=zxing;end"));
        Assert.Null(UrlInput.ToAddress("data:text/html,<script>alert(1)</script>"));
        Assert.Null(UrlInput.ToAddress("ms-settings:privacy"));
    }

    [Fact]
    public void SearchUsesTheEngineTemplate()
    {
        Assert.Equal("https://duckduckgo.com/?q=pocket+apps+%26+more", UrlInput.Resolve("pocket apps & more", Duck));
        Assert.Equal("https://example.com", UrlInput.Resolve("example.com", Duck));
        // Encoded exactly as Java's URLEncoder: '*' kept, '~' and non-ASCII percent-encoded.
        Assert.Equal("https://duckduckgo.com/?q=a*b+%7E+%C3%A6", UrlInput.Resolve("a*b ~ æ", Duck));
    }

    [Fact]
    public void ResultsPagesShowTheSearchWords()
    {
        Assert.Equal("pocket apps", UrlInput.SearchTerms("https://duckduckgo.com/?q=pocket+apps&ia=web", Duck));
        Assert.Equal("teal", UrlInput.SearchTerms("https://www.google.com/search?hl=en&q=teal", "https://www.google.com/search?q=%s"));
        Assert.Null(UrlInput.SearchTerms("https://duckduckgo.com/about", Duck));
        Assert.Null(UrlInput.SearchTerms("https://example.com/?q=pocket", Duck));
    }

    [Fact]
    public void TrackingParametersAreStrippedWithoutTouchingFunctionalParams()
    {
        Assert.Equal("https://example.com/post?id=42#top",
            TrackingParams.Strip("https://example.com/post?utm_source=x&id=42&fbclid=abc123&UTM_MEDIUM=email#top"));
        Assert.Equal("https://example.com/clean",
            TrackingParams.Strip("https://example.com/clean?gclid=123&mc_eid=456"));
        const string untouched = "https://example.com/search?q=utm_source&page=2";
        Assert.Same(untouched, TrackingParams.Strip(untouched));
    }

    [Fact]
    public void EveryBuiltInEngineHasAValidTemplate()
    {
        foreach (var engine in SearchEngine.BuiltIn) Assert.True(SearchEngine.IsValidTemplate(engine.SearchUrl), engine.Name);
        Assert.Equal("DuckDuckGo", SearchEngine.BuiltIn[0].Name);
        Assert.False(SearchEngine.IsValidTemplate("https://example.com/search?q="));
        Assert.False(SearchEngine.IsValidTemplate("javascript:%s"));
    }

    [Fact]
    public void UrlPartsAreRead()
    {
        Assert.Equal("example.com", Urls.Host("https://user:pw@Example.com:8443/path?x=1#y"));
        Assert.Equal("https://example.com:8443", Urls.Origin("https://Example.com:8443/path"));
        Assert.Equal("https://example.com", Urls.Origin("https://example.com:443/"));
        Assert.Equal("", Urls.Origin("about:blank"));
        Assert.Equal("/path", Urls.Path("https://example.com/path?x=1"));
        Assert.Equal("a b", Urls.QueryParam("https://example.com/?q=a+b&z=1", "q"));
        Assert.Equal("example.com", Urls.DisplayHost("https://www.example.com/"));
    }

    [Fact]
    public void RegistrableDomainDecidesThirdParty()
    {
        Assert.Equal("example.com", Domains.Registrable("a.b.example.com"));
        Assert.Equal("example.co.uk", Domains.Registrable("shop.example.co.uk"));
        Assert.Equal("someone.github.io", Domains.Registrable("someone.github.io"));
        Assert.Equal("my-app.pages.dev", Domains.Registrable("preview.my-app.pages.dev"));
        // PSL wildcard (*.ck) and exception (!www.ck)
        Assert.Equal("foo.bar.ck", Domains.Registrable("sub.foo.bar.ck"));
        Assert.Equal("www.ck", Domains.Registrable("sub.www.ck"));
        Assert.True(Domains.SameSite("cdn.example.com", "www.example.com"));
        Assert.False(Domains.SameSite("example.com", "example.org"));
        Assert.False(Domains.SameSite("a.github.io", "b.github.io"));
    }

    [Fact]
    public void FrecencyPrefersRecentAndTypedVisits()
    {
        const long hour = 3_600_000L;
        const long day = 24 * hour;
        Assert.True(Frecency.Score(3, 0, hour) > Frecency.Score(3, 0, 10 * day));
        Assert.True(Frecency.Score(3, 1, hour) > Frecency.Score(3, 0, hour));
        // Many old visits can still outrank one visit today.
        Assert.True(Frecency.Score(40, 0, 20 * day) > Frecency.Score(1, 0, hour));
    }

    [Fact]
    public void HistoryQueryIsAPrefixMatchPerWord()
    {
        Assert.Equal("exa* ne*", Suggestions.FtsQuery("Exa ne"));
        Assert.Equal("example* com* path*", Suggestions.FtsQuery("example.com/path"));
        Assert.Null(Suggestions.FtsQuery(" .:/ "));
    }

    [Fact]
    public void EngineSuggestionsAreReadFromOpenSearchJson()
    {
        Assert.Equal(["pocket apps", "pocket watch"], Suggestions.Parse("""["pocket",["pocket apps","pocket watch"]]"""));
        Assert.Empty(Suggestions.Parse("<html>not json</html>"));
    }
}
