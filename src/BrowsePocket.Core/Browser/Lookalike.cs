using System.Globalization;
using System.Text;

namespace BrowsePocket.Browser;

/// <summary>A site whose name imitates a well-known one.</summary>
/// <param name="Brand">The name it imitates, such as "PayPal".</param>
/// <param name="RealSite">The real address to offer instead, such as "paypal.com".</param>
/// <param name="Why">One plain sentence saying what looks wrong.</param>
public sealed record LookalikeMatch(string Brand, string RealSite, string Why);

/// <summary>
/// Spots addresses made to pass for a well-known site: swapped look-alike letters (paypa1.com,
/// rnicrosoft.com), a letter off by one, other alphabets standing in for Latin letters, and a brand
/// name placed where it doesn't belong (paypal.com.sign-in.net, secure-paypal.com). It only warns;
/// the person can always continue. The list is short on purpose: a false alarm on an ordinary site is worse than a miss.
/// </summary>
public static class Lookalike
{
    private static readonly (string Name, string Label, string Domain)[] Brands =
    [
        ("Google", "google", "google.com"), ("Gmail", "gmail", "gmail.com"), ("YouTube", "youtube", "youtube.com"),
        ("Facebook", "facebook", "facebook.com"), ("Instagram", "instagram", "instagram.com"), ("WhatsApp", "whatsapp", "whatsapp.com"),
        ("Microsoft", "microsoft", "microsoft.com"), ("Outlook", "outlook", "outlook.com"), ("OneDrive", "onedrive", "onedrive.com"),
        ("Skype", "skype", "skype.com"), ("Apple", "apple", "apple.com"), ("iCloud", "icloud", "icloud.com"),
        ("Amazon", "amazon", "amazon.com"), ("PayPal", "paypal", "paypal.com"), ("Netflix", "netflix", "netflix.com"),
        ("Twitter", "twitter", "twitter.com"), ("LinkedIn", "linkedin", "linkedin.com"), ("GitHub", "github", "github.com"),
        ("Dropbox", "dropbox", "dropbox.com"), ("Adobe", "adobe", "adobe.com"), ("eBay", "ebay", "ebay.com"),
        ("Walmart", "walmart", "walmart.com"), ("Chase", "chase", "chase.com"), ("Wells Fargo", "wellsfargo", "wellsfargo.com"),
        ("Bank of America", "bankofamerica", "bankofamerica.com"), ("Citibank", "citibank", "citibank.com"), ("HSBC", "hsbc", "hsbc.com"),
        ("American Express", "americanexpress", "americanexpress.com"), ("Coinbase", "coinbase", "coinbase.com"), ("Binance", "binance", "binance.com"),
        ("Spotify", "spotify", "spotify.com"), ("Steam", "steampowered", "steampowered.com"), ("Discord", "discord", "discord.com"),
        ("Reddit", "reddit", "reddit.com"), ("Wikipedia", "wikipedia", "wikipedia.org"), ("Yahoo", "yahoo", "yahoo.com"),
        ("Telegram", "telegram", "telegram.org"), ("Snapchat", "snapchat", "snapchat.com"), ("TikTok", "tiktok", "tiktok.com"),
        ("Zoom", "zoom", "zoom.us"), ("DocuSign", "docusign", "docusign.com"), ("Paytm", "paytm", "paytm.com"),
        ("PhonePe", "phonepe", "phonepe.com"), ("Flipkart", "flipkart", "flipkart.com"), ("ICICI Bank", "icicibank", "icicibank.com"),
        ("HDFC Bank", "hdfcbank", "hdfcbank.com"), ("Booking.com", "booking", "booking.com"), ("Airbnb", "airbnb", "airbnb.com"),
        ("Stripe", "stripe", "stripe.com"), ("Cloudflare", "cloudflare", "cloudflare.com"), ("Mozilla", "mozilla", "mozilla.org"),
        ("Proton", "proton", "proton.me"), ("WeTransfer", "wetransfer", "wetransfer.com"), ("FedEx", "fedex", "fedex.com"),
        ("DHL", "dhl", "dhl.com"),
    ];

    private static readonly string[] HostingSuffixes =
    [
        "github.io", "gitlab.io", "blogspot.com", "herokuapp.com", "vercel.app", "netlify.app", "web.app",
        "firebaseapp.com", "pages.dev", "workers.dev", "appspot.com", "azurewebsites.net", "cloudfront.net",
    ];

    private static readonly Dictionary<string, (string Name, string Domain)> ByLabel =
        Brands.ToDictionary(b => b.Label, b => (b.Name, b.Domain));

    /// <summary>Null when the host is fine; otherwise what it imitates.</summary>
    public static LookalikeMatch? Check(string host)
    {
        var lower = host.ToLowerInvariant().TrimEnd('.');
        if (lower.Length == 0 || Domains.IsLocal(lower)) return null;
        var unicode = ToUnicode(lower);
        var registrable = Domains.Registrable(unicode);
        var dot = registrable.IndexOf('.');
        if (dot <= 0) return null;
        var label = registrable[..dot];
        var rest = unicode.Length > registrable.Length ? unicode[..(unicode.Length - registrable.Length - 1)] : "";

        if (ByLabel.TryGetValue(label, out var known))
        {
            // The brand's own name is the real thing, except on a service where anyone can get a name (paypal.github.io).
            var free = HostingSuffixes.Any(s => registrable.EndsWith("." + s, StringComparison.Ordinal));
            return free ? new LookalikeMatch(known.Name, known.Domain, $"Anyone can pick the name {known.Name} on {registrable[(dot + 1)..]}; this isn't {known.Name}'s own site.") : null;
        }

        var mixed = MixesAlphabets(label);
        var skeleton = Skeleton(label);
        foreach (var (name, brandLabel, domain) in Brands)
        {
            var brandSkeleton = Skeleton(brandLabel);
            if (skeleton == brandSkeleton && skeleton.Length >= 4)
                return new LookalikeMatch(name, domain, mixed ? $"The name mixes alphabets to pass for {name}." : $"The name uses look-alike characters to pass for {name}.");
            if (brandLabel.Length >= 6 && OneEditApart(label, brandLabel))
                return new LookalikeMatch(name, domain, $"The name is one letter away from {name}.");
            if (brandLabel.Length >= 6 && label.Split('-').Contains(brandLabel))
                return new LookalikeMatch(name, domain, $"The name puts {name} in front of an address that isn't theirs.");
            if (brandLabel.Length >= 5 && rest.Split('.').Contains(brandLabel))
                return new LookalikeMatch(name, domain, $"The address starts with {name}, but the site it belongs to is {registrable}.");
        }
        if (mixed) return new LookalikeMatch("a well-known site", "", "The name mixes alphabets, a trick used to imitate other sites.");
        return null;
    }

    private static string ToUnicode(string host)
    {
        if (!host.Contains("xn--", StringComparison.Ordinal)) return host;
        try
        {
            return new IdnMapping().GetUnicode(host);
        }
        catch (ArgumentException)
        {
            return host;
        }
    }

    /// <summary>Latin letters next to Cyrillic or Greek ones in one name.</summary>
    private static bool MixesAlphabets(string label)
    {
        var latin = false;
        var other = false;
        foreach (var c in label)
        {
            if (c is >= 'a' and <= 'z') latin = true;
            else if (c is >= 'Ͱ' and <= 'Ͽ' or >= 'Ѐ' and <= 'ԯ') other = true;
        }
        return latin && other;
    }

    /// <summary>The name with look-alike characters folded together, so that "paypa1" and "paypal" compare equal.</summary>
    private static string Skeleton(string label)
    {
        var folded = new StringBuilder(label.Length);
        foreach (var c in label)
        {
            folded.Append(c switch
            {
                '0' => 'o', '1' or 'i' or '|' or 'ı' or 'і' or 'ӏ' => 'l', '3' => 'e', '5' or '$' => 's',
                'а' => 'a', 'е' => 'e', 'о' or 'ο' => 'o', 'р' => 'p', 'с' => 'c', 'х' => 'x', 'у' => 'y', 'ѕ' => 's', 'ј' => 'j',
                'ԁ' => 'd', 'һ' => 'h', 'ԛ' => 'q', 'ɡ' => 'g',
                _ => c,
            });
        }
        return folded.ToString().Replace("rn", "m").Replace("vv", "w").Replace("-", "");
    }

    /// <summary>One letter added, dropped, changed, or two neighbours swapped.</summary>
    private static bool OneEditApart(string a, string b)
    {
        if (a == b || Math.Abs(a.Length - b.Length) > 1) return false;
        var i = 0;
        while (i < a.Length && i < b.Length && a[i] == b[i]) i++;
        if (a.Length == b.Length)
        {
            if (string.CompareOrdinal(a, i + 1, b, i + 1, a.Length) == 0) return true;
            return i + 1 < a.Length && a[i] == b[i + 1] && a[i + 1] == b[i] && string.CompareOrdinal(a, i + 2, b, i + 2, a.Length) == 0;
        }
        var (longer, shorter) = a.Length > b.Length ? (a, b) : (b, a);
        return string.CompareOrdinal(longer, i + 1, shorter, i, shorter.Length) == 0;
    }
}
