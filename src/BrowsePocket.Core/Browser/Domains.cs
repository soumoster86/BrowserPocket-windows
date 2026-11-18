namespace BrowsePocket.Browser;

/// <summary>
/// Host name knowledge the omnibox and the content blocker share. A compact stand-in for the full
/// Public Suffix List, identical to the Android Domains object.
/// </summary>
public static class Domains
{
    private const string Country =
        "ac ad ae af ag ai al am ao aq ar as at au aw ax az ba bb bd be bf bg bh bi bj bm bn bo br bs bt bw by bz " +
        "ca cc cd cf cg ch ci ck cl cm cn co cr cu cv cw cx cy cz de dj dk dm do dz ec ee eg er es et eu fi fj fk " +
        "fm fo fr ga gd ge gf gg gh gi gl gm gn gp gq gr gs gt gu gw gy hk hm hn hr ht hu id ie il im in io iq ir " +
        "is it je jm jo jp ke kg kh ki km kn kp kr kw ky kz la lb lc li lk lr ls lt lu lv ly ma mc md me mg mh mk " +
        "ml mm mn mo mp mq mr ms mt mu mv mw mx my mz na nc ne nf ng ni nl no np nr nu nz om pa pe pf pg ph pk pl " +
        "pm pn pr ps pt pw py qa re ro rs ru rw sa sb sc sd se sg sh si sk sl sm sn so sr ss st su sv sx sy sz tc " +
        "td tf tg th tj tk tl tm tn to tr tt tv tw tz ua ug uk us uy uz va vc ve vg vi vn vu wf ws ye yt za zm zw";

    private const string Generic =
        "com org net edu gov mil int info biz name pro mobi aero coop museum travel jobs tel cat asia post arpa " +
        "app dev xyz online site tech store shop blog club top vip live news media cloud page design art wiki " +
        "link click space website world today life fun games game email group work agency studio digital network " +
        "systems solutions services company global academy school university education health care finance bank " +
        "money tours hotel food pizza cafe coffee fashion style photo photos pictures video film movie music " +
        "radio audio chat social community team zone city town earth eco green one plus pub bar red blue pink " +
        "black ninja guru expert tips guide how careers events tickets sale deals market markets trade exchange " +
        "fund capital ventures partners legal law tax house homes rent estate land farm garden auto car cars bike " +
        "taxi run fit yoga golf football soccer cricket play bet casino codes software tools support help center " +
        "directory domains host hosting data science lab labs engineering build energy solar industries institute " +
        "foundation ngo charity church kids family love dating cool best new now ltd llc inc gmbh google youtube " +
        "android amazon apple microsoft london nyc paris berlin tokyo africa swiss africa moe goog rocks ink " +
        "press report review reviews watch stream show fm bio cv me tv cc ws io ai gg sh so to ly";

    private static readonly HashSet<string> Tlds = [.. Country.Split(' '), .. Generic.Split(' ')];

    /// <summary>Host endings that only exist on a local network; they load over http and are never "searched".</summary>
    private static readonly string[] LocalSuffixes = [".local", ".lan", ".internal", ".test", ".localhost", ".home.arpa"];

    private static readonly HashSet<string> MultiPart =
    [
        .. ("co.uk org.uk ac.uk gov.uk me.uk net.uk ltd.uk plc.uk sch.uk nhs.uk com.au net.au org.au edu.au gov.au id.au " +
            "co.nz org.nz net.nz govt.nz ac.nz co.in net.in org.in gen.in firm.in ind.in ac.in edu.in gov.in res.in " +
            "nic.in co.jp ne.jp or.jp ac.jp go.jp com.br net.br org.br gov.br edu.br com.cn net.cn org.cn gov.cn " +
            "edu.cn co.za org.za net.za gov.za ac.za com.mx org.mx gob.mx com.tr org.tr net.tr gov.tr edu.tr com.sg " +
            "edu.sg gov.sg com.hk org.hk edu.hk gov.hk co.kr or.kr go.kr ac.kr com.tw org.tw edu.tw gov.tw co.id " +
            "or.id ac.id go.id web.id com.my org.my edu.my gov.my com.ph com.pk com.bd org.bd edu.bd gov.bd net.bd " +
            "ac.bd com.np com.ng co.ke com.eg com.sa com.ar com.co com.pe com.ve com.ua co.il org.il ac.il gov.il " +
            "co.th ac.th go.th or.th in.th com.vn " +
            // Hosting suffixes where every customer is a separate site.
            "github.io gitlab.io blogspot.com herokuapp.com vercel.app netlify.app web.app firebaseapp.com " +
            "pages.dev workers.dev appspot.com azurewebsites.net cloudfront.net").Split(' '),
    ];

    public static bool HasKnownTld(string host)
    {
        var tld = host.SubstringAfterLast('.').ToLowerInvariant();
        return Tlds.Contains(tld) || tld.StartsWith("xn--", StringComparison.Ordinal);
    }

    public static bool IsIpAddress(string host)
    {
        if (host.StartsWith('[') || host.Count(c => c == ':') > 1) return true;
        var parts = host.Split('.');
        return parts.Length == 4 && parts.All(p => p.Length is > 0 and <= 3 && p.All(char.IsAsciiDigit) && int.Parse(p) <= 255);
    }

    /// <summary>localhost, an IP address, or a name that only resolves on a local network.</summary>
    public static bool IsLocal(string host)
    {
        var lower = host.ToLowerInvariant();
        return lower == "localhost" || IsIpAddress(lower) || LocalSuffixes.Any(s => lower.EndsWith(s, StringComparison.Ordinal));
    }

    /// <summary>Letters, digits and hyphens in dot-separated labels; a single label is allowed (localhost).</summary>
    public static bool IsValidHost(string host)
    {
        if (host.Length == 0 || host.Length > 253) return false;
        return host.Split('.').All(label =>
            label.Length is > 0 and <= 63 && label[0] != '-' && label[^1] != '-' &&
            label.All(c => char.IsLetterOrDigit(c) || c == '-'));
    }

    /// <summary>
    /// The part of a host a person registers: example.co.uk for a.b.example.co.uk. Two requests are
    /// first-party to each other when this matches.
    /// </summary>
    public static string Registrable(string host)
    {
        var lower = host.ToLowerInvariant().TrimEnd('.');
        if (IsIpAddress(lower)) return lower;
        var labels = lower.Split('.');
        if (labels.Length <= 2) return lower;
        var lastTwo = labels[^2] + "." + labels[^1];
        var keep = MultiPart.Contains(lastTwo) ? 3 : 2;
        return string.Join('.', labels[^keep..]);
    }

    public static bool SameSite(string hostA, string hostB) => Registrable(hostA) == Registrable(hostB);
}
