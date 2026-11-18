using BrowsePocket.Blocking;

namespace BrowsePocket.Core.Tests;

/// <summary>A case-by-case port of the Android BlockingTest: both engines must agree on every line.</summary>
public class BlockingTests
{
    private static RuleIndex Index(bool generic, params string[] lines) =>
        new RuleIndex.Builder().Add(FilterParser.Parse(lines), generic).Build();

    private static RuleIndex Index(params string[] lines) => Index(true, lines);

    private static bool Blocks(RuleIndex index, string url, string page = "news.example", ResourceType? type = ResourceType.Script) =>
        index.ShouldBlock(url, page, type);

    [Fact]
    public void CommentsAndUnsupportedLinesAreSkipped()
    {
        Assert.Null(FilterParser.ParseLine("! a comment"));
        Assert.Null(FilterParser.ParseLine("[Adblock Plus 2.0]"));
        Assert.Null(FilterParser.ParseLine(""));
        // Options that change meaning are not half-applied.
        Assert.Null(FilterParser.ParseLine("||example.com^$csp=script-src 'self'"));
        Assert.Null(FilterParser.ParseLine("||example.com^$redirect=noop.js"));
        Assert.Null(FilterParser.ParseLine("||example.com^$removeparam=utm_source"));
        Assert.Null(FilterParser.ParseLine("/banner\\d+/"));
        Assert.Null(FilterParser.ParseLine("example.com#?#div:-abp-has(.ad)"));
        // A rule that would match every address is refused.
        Assert.Null(FilterParser.ParseLine("*"));
    }

    [Fact]
    public void HostAnchorMatchesTheDomainAndItsSubdomains()
    {
        var index = Index("||ads.example^");
        Assert.True(Blocks(index, "https://ads.example/banner.js"));
        Assert.True(Blocks(index, "http://cdn.ads.example/x"));
        Assert.True(Blocks(index, "https://ads.example:8443/x"));
        Assert.False(Blocks(index, "https://notads.example/banner.js"));
        Assert.False(Blocks(index, "https://ads.example.org/banner.js"));
        Assert.False(Blocks(index, "https://example.org/?u=ads.example"));
    }

    [Fact]
    public void HostAnchorWithAPath()
    {
        var index = Index("||tracker.example/pixel^");
        Assert.True(Blocks(index, "https://tracker.example/pixel?id=1"));
        Assert.True(Blocks(index, "https://a.tracker.example/pixel"));
        Assert.False(Blocks(index, "https://tracker.example/pixels"));
        Assert.False(Blocks(index, "https://tracker.example/other"));
    }

    [Fact]
    public void PlainSubstringAndWildcardPatterns()
    {
        var index = Index("/adsbygoogle.js", "/ads/banner/*", "-advert-*.gif");
        Assert.True(Blocks(index, "https://cdn.example/pagead/adsbygoogle.js"));
        Assert.True(Blocks(index, "https://site.example/ads/banner/top.png"));
        Assert.True(Blocks(index, "https://site.example/img-advert-300x250.gif"));
        Assert.False(Blocks(index, "https://site.example/uploads/banner/top.png"));
    }

    [Fact]
    public void StartAndEndAnchors()
    {
        var index = Index("|https://exact.example/track|", "swf|");
        Assert.True(Blocks(index, "https://exact.example/track"));
        Assert.False(Blocks(index, "https://exact.example/track/more"));
        Assert.False(Blocks(index, "https://other.example/?next=https://exact.example/track"));
        Assert.True(Blocks(index, "https://site.example/movie.swf"));
        Assert.False(Blocks(index, "https://site.example/movie.swf?x=1"));
    }

    [Fact]
    public void SeparatorMatchesPunctuationAndTheEnd()
    {
        var index = Index("||example.net^ad^");
        Assert.True(Blocks(index, "https://example.net/ad/"));
        Assert.True(Blocks(index, "https://example.net/ad?x"));
        Assert.True(Blocks(index, "https://example.net/ad"));
        Assert.False(Blocks(index, "https://example.net/admin"));
    }

    [Fact]
    public void ThirdPartyOption()
    {
        var index = Index("||widgets.example^$third-party", "||self.example/stats^$~third-party");
        Assert.True(Blocks(index, "https://widgets.example/w.js", page: "news.example"));
        Assert.False(Blocks(index, "https://widgets.example/w.js", page: "www.widgets.example"));
        Assert.True(Blocks(index, "https://self.example/stats", page: "self.example"));
        Assert.False(Blocks(index, "https://self.example/stats", page: "news.example"));
    }

    [Fact]
    public void ResourceTypeOptions()
    {
        var index = Index("||media.example^$image", "||code.example^$~script");
        Assert.True(Blocks(index, "https://media.example/a.png", type: ResourceType.Image));
        Assert.False(Blocks(index, "https://media.example/a.js", type: ResourceType.Script));
        // A request of unknown type matches type-limited rules: better blocked than missed.
        Assert.True(Blocks(index, "https://media.example/a", type: null));
        Assert.False(Blocks(index, "https://code.example/a.js", type: ResourceType.Script));
        Assert.True(Blocks(index, "https://code.example/a.css", type: ResourceType.Stylesheet));
    }

    [Fact]
    public void DomainOption()
    {
        var index = Index("/sponsor.js$domain=news.example|~sport.news.example");
        Assert.True(Blocks(index, "https://cdn.example/sponsor.js", page: "news.example"));
        Assert.True(Blocks(index, "https://cdn.example/sponsor.js", page: "world.news.example"));
        Assert.False(Blocks(index, "https://cdn.example/sponsor.js", page: "sport.news.example"));
        Assert.False(Blocks(index, "https://cdn.example/sponsor.js", page: "blog.example"));
    }

    [Fact]
    public void ExceptionRulesWin()
    {
        var index = Index("||ads.example^", "@@||ads.example/consent.js", "/track.", "@@/track.$domain=shop.example");
        Assert.True(Blocks(index, "https://ads.example/banner.js"));
        Assert.False(Blocks(index, "https://ads.example/consent.js"));
        Assert.True(Blocks(index, "https://cdn.example/track.js", page: "news.example"));
        Assert.False(Blocks(index, "https://cdn.example/track.js", page: "shop.example"));
    }

    [Fact]
    public void MatchingIgnoresCaseAndNonWebAddresses()
    {
        var index = Index("||ads.example^", "/AdBanner.");
        Assert.True(Blocks(index, "HTTPS://ADS.EXAMPLE/x"));
        Assert.True(Blocks(index, "https://site.example/adbanner.png"));
        Assert.False(Blocks(index, "data:text/plain,ads.example"));
    }

    [Fact]
    public void RulesAreIndexedByATokenThatMustAppearWhole()
    {
        static string? Token(string line) => RuleIndex.BestToken((NetworkRule)FilterParser.ParseLine(line)!);
        Assert.Equal("tracker", Token("||tracker.example/p^"));
        // "ads" could be the tail of "uploads", and "ban" the head of "banner": neither is safe.
        Assert.Null(Token("ads/ban"));
        Assert.Equal("banner", Token("/banner/*/img"));
        Assert.Equal(["https", "cdn", "example", "a1", "x%20y"], RuleIndex.Tokens("https://cdn.example/a1/x%20y?z"));
    }

    [Fact]
    public void CosmeticRulesBecomeCssForTheSite()
    {
        var index = Index("##.ad-slot", "news.example##.sponsored", "news.example,blog.example###promo", "sport.news.example#@#.sponsored", "other.example##.x");
        var css = index.CosmeticCss("world.news.example");
        Assert.NotNull(css);
        Assert.Contains(".ad-slot{display:none!important}", css);
        Assert.Contains(".sponsored{display:none!important}", css);
        Assert.Contains("#promo{display:none!important}", css);
        Assert.DoesNotContain(".x{", css);
        var sport = index.CosmeticCss("sport.news.example");
        Assert.NotNull(sport);
        Assert.DoesNotContain(".sponsored", sport);
        // Selectors with braces could inject arbitrary CSS and are dropped.
        Assert.Null(FilterParser.ParseLine("example.com##a{color:red}"));
        Assert.IsType<CosmeticRule>(FilterParser.ParseLine("example.com##.ad"));
    }

    [Fact]
    public void GenericCosmeticRulesFromBigListsAreLeftOut()
    {
        var index = Index(false, "##.ad-slot", "news.example##.sponsored");
        Assert.Null(index.CosmeticCss("blog.example"));
        Assert.Equal(".sponsored{display:none!important}", index.CosmeticCss("news.example"));
    }

    [Fact]
    public void ResourceTypeIsReadFromTheExtensionAndAcceptHeader()
    {
        Assert.Equal(ResourceType.Script, ResourceTypes.Infer("https://a.example/x.js?v=2", "*/*", false));
        Assert.Equal(ResourceType.Image, ResourceTypes.Infer("https://a.example/pixel", "image/avif,image/webp,*/*", false));
        Assert.Equal(ResourceType.Stylesheet, ResourceTypes.Infer("https://a.example/s", "text/css,*/*;q=0.1", false));
        Assert.Equal(ResourceType.Subdocument, ResourceTypes.Infer("https://a.example/frame", "text/html,application/xhtml+xml", false));
        Assert.Equal(ResourceType.Xhr, ResourceTypes.Infer("https://a.example/api", "*/*", true));
        Assert.Null(ResourceTypes.Infer("https://a.example/collect", "*/*", false));
    }

    /// <summary>The list shipped in the app must parse in full and block what it names, and nothing first-party.</summary>
    [Fact]
    public void StarterListParsesAndBlocks()
    {
        var lines = Assets.ReadLines("filters/starter.txt").ToList();
        var written = lines.Count(l => !string.IsNullOrWhiteSpace(l) && !l.StartsWith('!'));
        var rules = FilterParser.Parse(lines);
        Assert.Equal(written, rules.Count);
        var index = new RuleIndex.Builder().Add(rules, keepGenericCosmetic: true).Build();
        Assert.True(Blocks(index, "https://securepubads.g.doubleclick.net/tag/js/gpt.js"));
        Assert.True(Blocks(index, "https://www.google-analytics.com/analytics.js"));
        Assert.True(Blocks(index, "https://pagead2.googlesyndication.com/pagead/js/adsbygoogle.js"));
        Assert.True(Blocks(index, "https://www.facebook.com/tr?id=1&ev=PageView", type: ResourceType.Image));
        // Third-party-only entries leave the site itself alone.
        Assert.False(Blocks(index, "https://www.hotjar.com/app.js", page: "www.hotjar.com"));
        Assert.False(Blocks(index, "https://news.example/article.js"));
        Assert.NotNull(index.CosmeticCss("news.example"));
    }

    [Fact]
    public void CookieBannerCssHasOneRulePerSelector()
    {
        Assert.Contains("#onetrust-consent-sdk{display:none!important}", CookieBanners.Css);
        Assert.Equal(CookieBanners.Selectors.Count, CookieBanners.Css.Split("{display:none!important}").Length - 1);
        Assert.DoesNotContain("{}", CookieBanners.Css);
    }
}
