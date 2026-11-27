using System.Text.Json;
using System.Text.Json.Nodes;
using BrowsePocket.Browser;
using Xunit;

namespace BrowsePocket.Core.Tests;

public class SecureDnsTests
{
    [Theory]
    [InlineData("DEFAULT", "", null)]
    [InlineData("cloudflare", "", "https://cloudflare-dns.com/dns-query")]
    [InlineData("GOOGLE", "", "https://dns.google/dns-query")]
    [InlineData("QUAD9", "", "https://dns.quad9.net/dns-query")]
    [InlineData("CUSTOM", " https://dns.example.com/dns-query{?dns} ", "https://dns.example.com/dns-query{?dns}")]
    [InlineData("SOMETHING NEW", "", null)]
    public void Each_choice_names_its_address(string mode, string custom, string? address) =>
        Assert.Equal(address, new SecureDnsSettings { Mode = mode, Custom = custom }.Address());

    [Theory]
    [InlineData("")]
    [InlineData("dns.example.com")]
    [InlineData("http://dns.example.com/dns-query")]
    [InlineData("https://dns.example.com/dns-query https://other.example/dns-query")]
    [InlineData("https://user:pass@dns.example.com/dns-query")]
    [InlineData("https://dns.example.com/{id}")]
    [InlineData("https://")]
    public void A_custom_address_that_cant_work_is_refused(string custom)
    {
        var settings = new SecureDnsSettings { Mode = "CUSTOM", Custom = custom };
        Assert.NotNull(settings.Problem());
        Assert.Null(settings.Address());
        Assert.Equal("Windows' DNS", settings.Describe());
    }

    private const string Real = """{"os_crypt":{"encrypted_key":"AQAAAA+/=="},"number":13403512345678901,"ratio":0.1000,"name":"Ünïcode 'quote' <tag>","list":[1,2,{"a":null}]}""";

    [Fact]
    public void Only_the_dns_entry_changes()
    {
        var on = EngineLocalState.WithSecureDns(Real, "https://dns.google/dns-query")!;
        var root = JsonNode.Parse(on)!.AsObject();
        Assert.Equal("secure", (string?)root["dns_over_https"]!["mode"]);
        Assert.Equal("https://dns.google/dns-query", (string?)root["dns_over_https"]!["templates"]);
        root.Remove("dns_over_https");
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(Real), root));
        // Long numbers keep every digit, as written.
        Assert.Contains("13403512345678901", on);
        Assert.Contains("AQAAAA+/==", on);

        var off = EngineLocalState.WithSecureDns(on, null)!;
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(Real), JsonNode.Parse(off)));
    }

    [Fact]
    public void Nothing_is_rewritten_when_there_is_nothing_to_change()
    {
        Assert.Null(EngineLocalState.WithSecureDns(Real, null));
        Assert.Null(EngineLocalState.WithSecureDns(null, null));
        var on = EngineLocalState.WithSecureDns(Real, "https://dns.google/dns-query");
        Assert.Null(EngineLocalState.WithSecureDns(on, "https://dns.google/dns-query"));
        // A choice the engine made for itself is left alone.
        Assert.Null(EngineLocalState.WithSecureDns("""{"dns_over_https":{"mode":"automatic"}}""", null));
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("[1,2]")]
    [InlineData("")]
    public void A_file_that_cant_be_read_is_never_written_over(string text)
    {
        var path = Path.Combine(Path.GetTempPath(), $"bp-state-{Guid.NewGuid():N}");
        File.WriteAllText(path, text);
        try
        {
            Assert.ThrowsAny<JsonException>(() => EngineLocalState.Apply(path, "https://dns.google/dns-query"));
            Assert.Equal(text, File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_missing_file_is_created_only_to_switch_it_on()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"bp-engine-{Guid.NewGuid():N}");
        var path = Path.Combine(folder, "EBWebView", "Local State");
        try
        {
            EngineLocalState.Apply(path, null);
            Assert.False(File.Exists(path));
            EngineLocalState.Apply(path, "https://dns.google/dns-query");
            Assert.True(File.Exists(path));
            Assert.False(EngineLocalState.NeedsChange(path, "https://dns.google/dns-query"));
            Assert.True(EngineLocalState.NeedsChange(path, null));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }
}
