using BrowsePocket.Browser;

namespace BrowsePocket.Blocking;

/// <summary>
/// The in-memory lookup behind the content blocker: a hash set of blocked hosts, plus pattern rules
/// indexed by one token each, so a request is only tested against the handful of rules that could
/// match it. Immutable once built, so it can be read from any thread without locks.
/// </summary>
public sealed class RuleIndex
{
    private readonly HashSet<string> _blockedHosts;
    private readonly HashSet<string> _blockedThirdPartyHosts;
    private readonly Dictionary<string, NetworkRule[]> _blockByToken;
    private readonly NetworkRule[] _blockUntokenised;
    private readonly Dictionary<string, NetworkRule[]> _allowByToken;
    private readonly NetworkRule[] _allowUntokenised;
    private readonly Dictionary<string, List<string>> _hideByDomain;
    private readonly List<string> _hideEverywhere;
    private readonly Dictionary<string, HashSet<string>> _unhideByDomain;

    public int NetworkRuleCount { get; }
    public int CosmeticRuleCount { get; }

    private RuleIndex(Builder b)
    {
        _blockedHosts = b.BlockedHosts;
        _blockedThirdPartyHosts = b.BlockedThirdPartyHosts;
        _blockByToken = b.BlockByToken.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray());
        _blockUntokenised = b.BlockUntokenised.ToArray();
        _allowByToken = b.AllowByToken.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray());
        _allowUntokenised = b.AllowUntokenised.ToArray();
        _hideByDomain = b.HideByDomain;
        _hideEverywhere = b.HideEverywhere;
        _unhideByDomain = b.UnhideByDomain;
        NetworkRuleCount = b.NetworkRules;
        CosmeticRuleCount = b.CosmeticRules;
    }

    public static readonly RuleIndex Empty = new Builder().Build();

    /// <summary>
    /// True when the request for <paramref name="url"/> made by a page on <paramref name="pageHost"/>
    /// should be dropped. Exception rules win over block rules. The caller keeps main-frame
    /// navigations away from this.
    /// </summary>
    public bool ShouldBlock(string url, string pageHost, ResourceType? type)
    {
        var lower = url.ToLowerInvariant();
        var schemeEnd = lower.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd < 0) return false;
        var hostStart = schemeEnd + 3;
        var hostEnd = lower.Length;
        for (var i = hostStart; i < lower.Length; i++)
        {
            var c = lower[i];
            if (c is '/' or '?' or '#') { hostEnd = i; break; }
        }
        var at = hostEnd - 1 >= 0 ? lower.LastIndexOf('@', hostEnd - 1) : -1;
        if (at >= hostStart) hostStart = at + 1;
        var colon = lower.IndexOf(':', hostStart);
        if (colon >= hostStart && colon < hostEnd) hostEnd = colon;
        if (hostEnd <= hostStart) return false;

        var host = lower[hostStart..hostEnd];
        var page = pageHost.ToLowerInvariant();
        var thirdParty = page.Length > 0 && !Domains.SameSite(host, page);
        var tokens = Tokens(lower);

        var blocked = HostBlocked(host, thirdParty) ||
            AnyMatch(_blockByToken, _blockUntokenised, tokens, lower, hostStart, hostEnd, type, thirdParty, page);
        if (!blocked) return false;
        return !AnyMatch(_allowByToken, _allowUntokenised, tokens, lower, hostStart, hostEnd, type, thirdParty, page);
    }

    private bool HostBlocked(string host, bool thirdParty)
    {
        var suffix = host;
        while (true)
        {
            if (_blockedHosts.Contains(suffix) || (thirdParty && _blockedThirdPartyHosts.Contains(suffix))) return true;
            var dot = suffix.IndexOf('.');
            if (dot < 0) return false;
            suffix = suffix[(dot + 1)..];
        }
    }

    private static bool AnyMatch(Dictionary<string, NetworkRule[]> byToken, NetworkRule[] untokenised, List<string> tokens,
        string url, int hostStart, int hostEnd, ResourceType? type, bool thirdParty, string pageHost)
    {
        foreach (var token in tokens)
        {
            if (!byToken.TryGetValue(token, out var rules)) continue;
            foreach (var rule in rules)
            {
                if (rule.Applies(type, thirdParty, pageHost) && rule.Matches(url, hostStart, hostEnd)) return true;
            }
        }
        foreach (var rule in untokenised)
        {
            if (rule.Applies(type, thirdParty, pageHost) && rule.Matches(url, hostStart, hostEnd)) return true;
        }
        return false;
    }

    /// <summary>The CSS that hides ad slots on <paramref name="host"/>, or null when no rule applies.</summary>
    public string? CosmeticCss(string host)
    {
        var lower = host.ToLowerInvariant();
        // Insertion order matters for the output, as with Kotlin's LinkedHashSet.
        var selectors = new List<string>();
        var seen = new HashSet<string>();
        void Add(string s) { if (seen.Add(s)) selectors.Add(s); }
        foreach (var s in _hideEverywhere) Add(s);
        var unhide = new HashSet<string>();
        var suffix = lower;
        while (true)
        {
            if (_hideByDomain.TryGetValue(suffix, out var hide)) foreach (var s in hide) Add(s);
            if (_unhideByDomain.TryGetValue(suffix, out var un)) unhide.UnionWith(un);
            var dot = suffix.IndexOf('.');
            if (dot < 0) break;
            suffix = suffix[(dot + 1)..];
        }
        if (_unhideByDomain.TryGetValue("", out var everywhere)) unhide.UnionWith(everywhere);
        selectors.RemoveAll(unhide.Contains);
        if (selectors.Count == 0) return null;
        // One declaration per selector: a single selector the engine cannot parse must not void the rest.
        return string.Concat(selectors.Select(s => s + "{display:none!important}"));
    }

    public sealed class Builder
    {
        internal readonly HashSet<string> BlockedHosts = [];
        internal readonly HashSet<string> BlockedThirdPartyHosts = [];
        internal readonly Dictionary<string, List<NetworkRule>> BlockByToken = [];
        internal readonly List<NetworkRule> BlockUntokenised = [];
        internal readonly Dictionary<string, List<NetworkRule>> AllowByToken = [];
        internal readonly List<NetworkRule> AllowUntokenised = [];
        internal readonly Dictionary<string, List<string>> HideByDomain = [];
        internal readonly List<string> HideEverywhere = [];
        internal readonly Dictionary<string, HashSet<string>> UnhideByDomain = [];
        internal int NetworkRules;
        internal int CosmeticRules;

        /// <summary>
        /// Adds parsed rules. <paramref name="keepGenericCosmetic"/> is false for the big downloaded
        /// lists: their thousands of site-independent hiding rules would be injected into every page.
        /// </summary>
        public Builder Add(IEnumerable<object> rules, bool keepGenericCosmetic)
        {
            foreach (var rule in rules)
            {
                switch (rule)
                {
                    case NetworkRule n: Add(n); break;
                    case CosmeticRule c: Add(c, keepGenericCosmetic); break;
                }
            }
            return this;
        }

        private void Add(NetworkRule rule)
        {
            NetworkRules++;
            var host = rule.PlainHost;
            if (host != null && !rule.Exception && rule.TypeMask == ResourceTypes.All && !rule.HasDomainLimits && rule.ThirdParty != false)
            {
                (rule.ThirdParty == true ? BlockedThirdPartyHosts : BlockedHosts).Add(host);
                return;
            }
            var token = BestToken(rule);
            var byToken = rule.Exception ? AllowByToken : BlockByToken;
            var untokenised = rule.Exception ? AllowUntokenised : BlockUntokenised;
            if (token == null) untokenised.Add(rule);
            else
            {
                if (!byToken.TryGetValue(token, out var list)) byToken[token] = list = new List<NetworkRule>(1);
                list.Add(rule);
            }
        }

        private void Add(CosmeticRule rule, bool keepGeneric)
        {
            if (rule.Exception)
            {
                var domains = rule.Domains.Count == 0 ? [""] : rule.Domains;
                foreach (var d in domains) Unhide(d, rule.Selector);
                CosmeticRules++;
                return;
            }
            if (rule.Domains.Count == 0)
            {
                // Rules that only exclude sites ("~a.com##x") are treated like generic ones.
                if (keepGeneric && rule.ExcludedDomains.Count == 0)
                {
                    HideEverywhere.Add(rule.Selector);
                    CosmeticRules++;
                }
                return;
            }
            foreach (var d in rule.Domains)
            {
                if (!HideByDomain.TryGetValue(d, out var list)) HideByDomain[d] = list = new List<string>(1);
                list.Add(rule.Selector);
            }
            foreach (var d in rule.ExcludedDomains) Unhide(d, rule.Selector);
            CosmeticRules++;
        }

        private void Unhide(string domain, string selector)
        {
            if (!UnhideByDomain.TryGetValue(domain, out var set)) UnhideByDomain[domain] = set = [];
            set.Add(selector);
        }

        public RuleIndex Build() => new(this);
    }

    /// <summary>Words in nearly every address; indexing a rule under one would test it against every request.</summary>
    private static readonly HashSet<string> CommonTokens =
        ["http", "https", "www", "com", "net", "org", "js", "html", "php", "css", "png", "gif", "jpg", "index", "images", "img", "static", "cdn"];

    private static bool IsTokenChar(char c) => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '%';

    /// <summary>The runs of letters, digits and % in a lower-case address.</summary>
    public static List<string> Tokens(string url)
    {
        var result = new List<string>(16);
        var start = -1;
        for (var i = 0; i <= url.Length; i++)
        {
            var inToken = i < url.Length && IsTokenChar(url[i]);
            if (inToken && start < 0) start = i;
            if (!inToken && start >= 0)
            {
                if (i - start >= 2) result.Add(url[start..i]);
                start = -1;
            }
        }
        return result;
    }

    /// <summary>
    /// Picks the token to index a rule under: a run in its pattern that is certain to appear as a
    /// whole token in any address the rule matches. That means it may not touch a wildcard or an
    /// open end of the pattern, where the address could continue with more letters.
    /// </summary>
    public static string? BestToken(NetworkRule rule)
    {
        var pattern = rule.Pattern;
        string? best = null;
        var start = -1;
        for (var i = 0; i <= pattern.Length; i++)
        {
            var inToken = i < pattern.Length && IsTokenChar(pattern[i]);
            if (inToken && start < 0) start = i;
            if (!inToken && start >= 0)
            {
                var boundedLeft = start == 0 ? rule.StartAnchor || rule.HostAnchor : pattern[start - 1] != '*';
                var boundedRight = i == pattern.Length ? rule.EndAnchor : pattern[i] != '*';
                var token = pattern[start..i];
                if (boundedLeft && boundedRight && token.Length >= 2)
                {
                    var current = best;
                    var better = current == null ||
                        (CommonTokens.Contains(current) && !CommonTokens.Contains(token)) ||
                        (CommonTokens.Contains(current) == CommonTokens.Contains(token) && token.Length > current.Length);
                    if (better) best = token;
                }
                start = -1;
            }
        }
        return best;
    }
}
