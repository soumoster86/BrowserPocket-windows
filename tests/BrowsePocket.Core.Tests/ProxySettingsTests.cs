using BrowsePocket.Browser;
using Xunit;

namespace BrowsePocket.Core.Tests;

public class ProxySettingsTests
{
    [Fact]
    public void System_proxy_adds_no_engine_switches()
    {
        Assert.Empty(new ProxySettings().EngineArguments());
        Assert.Null(new ProxySettings().CreateWebProxy());
    }

    [Fact]
    public void No_proxy_connects_directly()
    {
        var p = new ProxySettings { Mode = "none" };
        Assert.Equal(["--no-proxy-server"], p.EngineArguments());
        var proxy = p.CreateWebProxy();
        Assert.NotNull(proxy);
        Assert.True(proxy!.IsBypassed(new Uri("https://example.com/")));
    }

    [Fact]
    public void A_proxy_server_with_addresses_to_skip()
    {
        var p = new ProxySettings { Mode = "MANUAL", Scheme = "SOCKS5", Host = " proxy.example.com ", Port = 1080, Bypass = "*.local; 192.168.*, intranet.example.com" };
        Assert.Null(p.Problem());
        Assert.Equal(["--proxy-server=socks5://proxy.example.com:1080", "--proxy-bypass-list=*.local;192.168.*;intranet.example.com"], p.EngineArguments());
        var proxy = p.CreateWebProxy()!;
        Assert.True(proxy.IsBypassed(new Uri("http://printer.local/")));
        Assert.True(proxy.IsBypassed(new Uri("http://192.168.1.10/")));
        Assert.False(proxy.IsBypassed(new Uri("https://example.com/")));
        Assert.Equal(new Uri("socks5://proxy.example.com:1080"), proxy.GetProxy(new Uri("https://example.com/")));
    }

    [Theory]
    [InlineData("", 8080, "Enter the proxy server")]
    [InlineData("bad host!", 8080, "letters, digits")]
    [InlineData("proxy.example.com", 0, "port")]
    [InlineData("proxy.example.com", 70000, "port")]
    public void Incomplete_manual_settings_say_what_is_wrong(string host, int port, string problem)
    {
        var p = new ProxySettings { Mode = "MANUAL", Host = host, Port = port };
        Assert.Contains(problem, p.Problem());
        // A setting with a problem never cuts the browser off: it falls back to Windows' proxy.
        Assert.Empty(p.EngineArguments());
        Assert.Null(p.CreateWebProxy());
    }

    [Fact]
    public void A_switch_can_not_be_smuggled_in_through_the_fields()
    {
        var p = new ProxySettings { Mode = "MANUAL", Host = "proxy.example.com --disable-web-security", Port = 8080 };
        Assert.NotNull(p.Problem());
        Assert.Empty(p.EngineArguments());
        var q = new ProxySettings { Mode = "MANUAL", Host = "proxy.example.com", Port = 8080, Bypass = "a.example --remote-debugging-port=1" };
        Assert.NotNull(q.Problem());
        var pac = new ProxySettings { Mode = "PAC", PacUrl = "https://example.com/p.pac --disable-web-security" };
        Assert.All(pac.EngineArguments(), a => Assert.DoesNotContain(" ", a));
    }

    [Fact]
    public void A_pac_script_needs_a_web_address()
    {
        Assert.NotNull(new ProxySettings { Mode = "PAC", PacUrl = "file:///C:/proxy.pac" }.Problem());
        var ok = new ProxySettings { Mode = "PAC", PacUrl = "https://example.com/proxy.pac" };
        Assert.Null(ok.Problem());
        Assert.Equal(["--proxy-pac-url=https://example.com/proxy.pac"], ok.EngineArguments());
        Assert.Null(ok.CreateWebProxy());
    }

    [Fact]
    public void Unknown_values_fall_back()
    {
        var p = new ProxySettings { Mode = "WHATEVER", Scheme = "ftp" }.Normalized();
        Assert.Equal("SYSTEM", p.Mode);
        Assert.Equal("http", p.Scheme);
    }
}
