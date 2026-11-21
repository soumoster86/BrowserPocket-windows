using BrowsePocket.Browser;
using Xunit;

namespace BrowsePocket.Core.Tests;

public class LocalFilesTests
{
    [Theory]
    [InlineData(@"C:\docs\page.html")]
    [InlineData(@"C:\docs\PAGE.HTM")]
    [InlineData(@"C:\pics\photo.JPG")]
    [InlineData(@"C:\pics\icon.png")]
    [InlineData(@"C:\books\paper.pdf")]
    [InlineData(@"C:\notes\todo.txt")]
    [InlineData(@"C:\media\clip.mp4")]
    [InlineData(@"C:\media\song.mp3")]
    [InlineData(@"D:\data\config.json")]
    public void Types_a_browser_displays_can_be_shown(string path)
    {
        Assert.True(LocalFiles.CanShow(path));
        Assert.StartsWith("file:///", LocalFiles.ToAddress(path));
    }

    [Theory]
    [InlineData(@"C:\apps\setup.exe")]
    [InlineData(@"C:\apps\run.bat")]
    [InlineData(@"C:\apps\run.cmd")]
    [InlineData(@"C:\apps\script.ps1")]
    [InlineData(@"C:\apps\script.js")]
    [InlineData(@"C:\apps\script.vbs")]
    [InlineData(@"C:\apps\installer.msi")]
    [InlineData(@"C:\apps\link.lnk")]
    [InlineData(@"C:\apps\macro.docm")]
    [InlineData(@"C:\apps\archive.zip")]
    [InlineData(@"C:\apps\noextension")]
    public void Programs_scripts_shortcuts_and_unknown_types_are_never_opened(string path)
    {
        Assert.False(LocalFiles.CanShow(path));
        Assert.Null(LocalFiles.ToAddress(path));
    }

    [Theory]
    [InlineData("page.html")]
    [InlineData(@"..\page.html")]
    [InlineData("")]
    [InlineData("   ")]
    public void Only_fully_qualified_paths_become_addresses(string path) => Assert.Null(LocalFiles.ToAddress(path));

    [Fact]
    public void Spaces_and_unusual_characters_are_encoded_in_the_address()
    {
        var address = LocalFiles.ToAddress(@"C:\My Files\a#b report.pdf");
        Assert.Equal("file:///C:/My%20Files/a%23b%20report.pdf", address);
    }
}
