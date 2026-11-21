using BrowsePocket.Ui;
using Xunit;

namespace BrowsePocket.Core.Tests;

public class SiteIconsTests
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];

    [Theory]
    [InlineData("www.YouTube.com", "youtube.com.png")]
    [InlineData("drive.google.com", "drive.google.com.png")]
    [InlineData("example.com.", "example.com.png")]
    [InlineData("xn--bcher-kva.example", "xn--bcher-kva.example.png")]
    public void File_names_follow_the_site(string host, string file) => Assert.Equal(file, SiteIcons.FileNameFor(host));

    [Theory]
    [InlineData("")]
    [InlineData("..")]
    [InlineData("a..b")]
    public void Odd_hosts_get_no_file(string host) => Assert.Null(SiteIcons.FileNameFor(host));

    [Fact]
    public void A_host_can_not_reach_outside_the_folder()
    {
        var name = SiteIcons.FileNameFor(@"..\..\evil/x");
        Assert.True(name == null || (!name.Contains('\\') && !name.Contains('/') && !name.Contains("..")));
    }

    [Fact]
    public void Icons_are_saved_found_and_cleared()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"bp-icons-{Guid.NewGuid():N}");
        var icons = new SiteIcons(folder);
        try
        {
            Assert.Null(icons.PathFor("youtube.com"));
            Assert.True(icons.Save("www.youtube.com", Png));
            Assert.Equal(Png, File.ReadAllBytes(icons.PathFor("youtube.com")!));
            Assert.False(icons.Save("example.com", [1, 2, 3]));                 // not a PNG
            Assert.False(icons.Save("example.com", new byte[SiteIcons.MaxBytes + 1]));
            icons.Clear();
            Assert.Null(icons.PathFor("youtube.com"));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }
}
