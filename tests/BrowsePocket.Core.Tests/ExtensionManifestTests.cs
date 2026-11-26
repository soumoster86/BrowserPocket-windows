using BrowsePocket.Browser;
using Xunit;

namespace BrowsePocket.Core.Tests;

public class ExtensionManifestTests
{
    [Theory]
    [InlineData(3, "action")]
    [InlineData(2, "browser_action")]
    [InlineData(2, "page_action")]
    public void DetectsToolbarActions(int version, string action)
    {
        var json = $$"""{"manifest_version":{{version}},"name":"Toolbar test","{{action}}":{} }""";
        Assert.True(ExtensionManifest.Parse(json, "test")!.HasToolbarAction);
    }

    private const string Simple = """
        { "manifest_version": 3, "name": "Page banner", "version": "1.2", "description": "Adds a banner.",
          "permissions": ["storage", "activeTab"],
          "content_scripts": [ { "matches": ["http://127.0.0.1/*"], "js": ["a.js"] } ] }
        """;

    [Fact]
    public void A_small_extension_is_read_and_not_powerful()
    {
        var info = ExtensionManifest.Parse(Simple, "folder")!;
        Assert.Equal("Page banner", info.Name);
        Assert.Equal("1.2", info.Version);
        Assert.Equal(3, info.ManifestVersion);
        Assert.False(info.AllSites);
        Assert.False(ExtensionManifest.IsPowerful(info));
        Assert.Equal(["http://127.0.0.1/*"], info.Hosts);
        var words = ExtensionManifest.Describe(info);
        Assert.Contains(words, w => w.Contains("127.0.0.1"));
        Assert.Contains("Save its own settings", words);
    }

    [Theory]
    [InlineData("""{ "manifest_version": 3, "name": "x", "host_permissions": ["<all_urls>"] }""")]
    [InlineData("""{ "manifest_version": 3, "name": "x", "content_scripts": [ { "matches": ["*://*/*"] } ] }""")]
    [InlineData("""{ "manifest_version": 2, "name": "x", "permissions": ["https://*/*"] }""")]
    public void Every_website_is_called_out(string json)
    {
        var info = ExtensionManifest.Parse(json, "f")!;
        Assert.True(info.AllSites);
        Assert.True(ExtensionManifest.IsPowerful(info));
        Assert.StartsWith("Read and change what you see on every website", ExtensionManifest.Describe(info)[0]);
    }

    [Fact]
    public void Manifest_2_addresses_in_permissions_are_split_from_real_permissions()
    {
        var info = ExtensionManifest.Parse("""{ "manifest_version": 2, "name": "x", "permissions": ["tabs", "https://example.com/*"] }""", "f")!;
        Assert.Equal(["tabs"], info.Permissions);
        Assert.Equal(["https://example.com/*"], info.Hosts);
    }

    [Fact]
    public void Sensitive_permissions_are_listed_first_and_make_it_powerful()
    {
        var info = ExtensionManifest.Parse("""{ "manifest_version": 3, "name": "x", "permissions": ["storage", "nativeMessaging", "alarms"] }""", "f")!;
        Assert.True(ExtensionManifest.IsPowerful(info));
        Assert.Equal("Talk to programs installed on this PC", ExtensionManifest.Describe(info)[0]);
    }

    [Fact]
    public void An_unknown_permission_is_shown_by_name_without_markup()
    {
        var info = ExtensionManifest.Parse("""{ "manifest_version": 3, "name": "x", "permissions": ["<b>weird</b>"] }""", "f")!;
        Assert.Contains(ExtensionManifest.Describe(info), w => w.Contains("weird"));
    }

    [Fact]
    public void A_translated_name_is_looked_up_else_the_folder_name_is_used()
    {
        var json = """{ "manifest_version": 3, "name": "__MSG_appName__", "version": "1" }""";
        Assert.Equal("Dark Reader", ExtensionManifest.Parse(json, "folder", key => key == "appName" ? "Dark Reader" : null)!.Name);
        Assert.Equal("my-folder", ExtensionManifest.Parse(json, "my-folder")!.Name);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{ "name": "no version" }""")]
    [InlineData("""{ "manifest_version": 1, "name": "too old" }""")]
    [InlineData("""{ "manifest_version": 4, "name": "too new" }""")]
    [InlineData("""{ "manifest_version": "3", "name": "text version" }""")]
    public void Anything_else_is_not_a_manifest(string json) => Assert.Null(ExtensionManifest.Parse(json, ""));

    [Fact]
    public void A_manifest_with_comments_and_trailing_commas_still_reads()
    {
        var json = "{ // comment\n \"manifest_version\": 3, \"name\": \"x\", \"permissions\": [\"tabs\",], }";
        Assert.NotNull(ExtensionManifest.Parse(json, "f"));
    }

    [Fact]
    public void A_huge_manifest_is_refused()
    {
        var json = "{ \"manifest_version\": 3, \"name\": \"x\", \"description\": \"" + new string('a', ExtensionManifest.MaxBytes) + "\" }";
        Assert.Null(ExtensionManifest.Parse(json, "f"));
    }
}
