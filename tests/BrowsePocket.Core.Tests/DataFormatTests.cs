using System.IO.Compression;
using System.Text;
using BrowsePocket.Data;

namespace BrowsePocket.Core.Tests;

/// <summary>The .browsepocket backup and the bookmarks HTML file, both shared with the Android app.</summary>
public sealed class DataFormatTests : IDisposable
{
    private const string FixturePassword = "pocket-test-pw";
    private readonly string _dir = Directory.CreateTempSubdirectory("bp-tests-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    [Fact]
    public void ReadsAnEncryptedBackupMadeTheAndroidWay()
    {
        using var file = File.OpenRead(Fixture("android-encrypted.browsepocket"));
        var backup = BackupFile.Read(file, FixturePassword, Path.Combine(_dir, "staged"));

        Assert.Equal("BrowsePocket", backup.Manifest.App);
        Assert.Equal(1, backup.Manifest.Schema);
        Assert.Null(backup.Manifest.Platform);
        // The javascript: bookmark is dropped on the way in; the folder and the link survive.
        Assert.Equal(2, backup.Data.BookmarkList.Count);
        var link = backup.Data.BookmarkList.Single(b => !b.IsFolder);
        Assert.Equal("Søren's \"blog\" ✨", link.Title);
        Assert.Equal(1L, link.ParentId);
        var site = Assert.Single(backup.Data.Sites);
        Assert.Equal(120, site.TextZoom);
        Assert.True(site.DesktopMode);
        Assert.Equal("Kagi", Assert.Single(backup.Data.Engines).Name);
        Assert.Equal("42", backup.Data.Prefs["searchEngineId"].Value);
        var archive = Assert.Single(backup.StagedArchives);
        Assert.Equal("0f8fad5b-d9cb-469f-a165-70867728950e.mht", archive.Key);
        Assert.EndsWith("hello", File.ReadAllText(archive.Value));
    }

    [Fact]
    public void AWrongPasswordIsReportedPlainly()
    {
        using var file = File.OpenRead(Fixture("android-encrypted.browsepocket"));
        var error = Assert.Throws<BackupException>(() => BackupFile.Read(file, "not-the-password", Path.Combine(_dir, "staged")));
        Assert.Equal("Incorrect password, or the backup is damaged.", error.Message);
        Assert.False(Directory.Exists(Path.Combine(_dir, "staged")) && Directory.EnumerateFiles(Path.Combine(_dir, "staged")).Any());
    }

    [Fact]
    public void AProtectedBackupNeedsItsPassword()
    {
        using var file = File.OpenRead(Fixture("android-encrypted.browsepocket"));
        var error = Assert.Throws<BackupException>(() => BackupFile.Read(file, "", _dir));
        Assert.Equal("This backup is protected. Enter its password.", error.Message);
    }

    private static BackupData Sample() => new(
        Bookmarks: [new Bookmark(10, null, true, "Folder", null, 0, 1), new Bookmark(11, 10, false, "Pocket", "https://pocket.example/", 0, 2)],
        ReadingList: [new ReadingItem(1, "https://news.example/a", "A", "x", "0f8fad5b-d9cb-469f-a165-70867728950e.mht", 3)],
        SiteSettings: [new SiteSettings("https://news.example", Blocking: false, TextZoom: 110, UpdatedAt: 4)],
        History: [new HistoryEntry(1, "https://news.example/a", "A", 2, 1, 5)],
        Preferences: new Dictionary<string, PreferenceValue> { ["httpsOnly"] = new("boolean", "true") });

    [Theory]
    [InlineData("")]
    [InlineData("a long enough password")]
    public void BackupsRoundTrip(string password)
    {
        var mht = Path.Combine(_dir, "page.mht");
        File.WriteAllText(mht, "MIME-Version: 1.0\r\n\r\nsaved");
        var bytes = new MemoryStream();
        BackupFile.Write(bytes, Sample(), includeHistory: true, includeArchives: true, password, _ => mht);

        bytes.Position = 0;
        var backup = BackupFile.Read(bytes, password, Path.Combine(_dir, "staged"));
        Assert.Equal("windows", backup.Manifest.Platform);
        Assert.Equal(Sample().BookmarkList, backup.Data.BookmarkList);
        Assert.Equal(Sample().Sites, backup.Data.Sites);
        Assert.Equal(Sample().HistoryEntries, backup.Data.HistoryEntries);
        Assert.Equal("true", backup.Data.Prefs["httpsOnly"].Value);
        Assert.Equal("MIME-Version: 1.0\r\n\r\nsaved", File.ReadAllText(Assert.Single(backup.StagedArchives).Value));
    }

    [Fact]
    public void LargeBackupsSpillThroughEncryptedTempStreamWithoutPlaintextOnDisk()
    {
        var mht = Path.Combine(_dir, "page.mht");
        var largeContent = new string('A', 4096) + "MIME-END";
        File.WriteAllText(mht, largeContent);
        var bytes = new MemoryStream();
        BackupFile.Write(bytes, Sample(), includeHistory: true, includeArchives: true, "strong-passphrase", _ => mht);

        bytes.Position = 0;
        // Tiny inMemoryLimit forces ProtectedTempStream to spill to its ephemeral AES-CTR temp file.
        var backup = BackupFile.Read(bytes, "strong-passphrase", Path.Combine(_dir, "staged-spill"), inMemoryLimit: 128);
        Assert.Equal(Sample().BookmarkList, backup.Data.BookmarkList);
        Assert.Equal(largeContent, File.ReadAllText(Assert.Single(backup.StagedArchives).Value));
    }

    /// <summary>
    /// With BP_INTEROP_OUT set, writes an encrypted Windows backup there for
    /// tools/interop/BackupInterop.java to read with Android's crypto calls.
    /// </summary>
    [Fact]
    public void WritesABackupForTheJavaInteropCheck()
    {
        var target = Environment.GetEnvironmentVariable("BP_INTEROP_OUT");
        if (string.IsNullOrEmpty(target)) return;
        var mht = Path.Combine(_dir, "page.mht");
        File.WriteAllText(mht, "MIME-Version: 1.0\r\n\r\nsaved on Windows");
        using var file = File.Create(target);
        BackupFile.Write(file, Sample(), includeHistory: true, includeArchives: true, FixturePassword, _ => mht);
    }

    [Fact]
    public void HistoryIsLeftOutUnlessAskedFor()
    {
        var bytes = new MemoryStream();
        BackupFile.Write(bytes, Sample(), includeHistory: false, includeArchives: false, "");
        bytes.Position = 0;
        var backup = BackupFile.Read(bytes, "", _dir);
        Assert.Empty(backup.Data.HistoryEntries);
        Assert.False(backup.Manifest.IncludesHistory);
    }

    /// <summary>Android requires every list in data.json, and camelCase names, so Windows always writes them.</summary>
    [Fact]
    public void DataJsonHasTheAndroidShape()
    {
        var bytes = new MemoryStream();
        BackupFile.Write(bytes, new BackupData(Bookmarks: [new Bookmark(1, null, false, "T", "https://a.example/", 0, 9)]), false, false, "");
        bytes.Position = 0;
        using var zip = new ZipArchive(bytes);
        using var reader = new StreamReader(zip.GetEntry("data.json")!.Open(), Encoding.UTF8);
        var json = reader.ReadToEnd();
        foreach (var key in new[] { "\"bookmarks\"", "\"readingList\"", "\"siteSettings\"", "\"searchEngines\"", "\"pinnedSites\"", "\"history\"", "\"preferences\"" })
            Assert.Contains(key, json);
        Assert.Contains("\"parentId\":null", json);
        Assert.Contains("\"isFolder\":false", json);
        Assert.Contains("\"createdAt\":9", json);
        Assert.DoesNotContain("isDefault", json);
    }

    [Fact]
    public void ShortPasswordsAndOtherAppsAreRefused()
    {
        Assert.Throws<BackupException>(() => BackupFile.Write(new MemoryStream(), Sample(), false, false, "short"));
        var zipBytes = new MemoryStream();
        using (var zip = new ZipArchive(zipBytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var s = new StreamWriter(zip.CreateEntry("manifest.json").Open());
            s.Write("""{"app":"NotesPocket","schema":1,"createdAt":0,"includesHistory":false,"includesArchives":false}""");
        }
        zipBytes.Position = 0;
        Assert.Equal("This is not a BrowsePocket backup.", Assert.Throws<BackupException>(() => BackupFile.Read(zipBytes, "", _dir)).Message);
    }

    [Fact]
    public void BookmarksHtmlRoundTripsAndReadsOtherBrowsers()
    {
        var html = """
            <!DOCTYPE NETSCAPE-Bookmark-file-1>
            <DL><p>
                <DT><H3 ADD_DATE="1700000000" PERSONAL_TOOLBAR_FOLDER="true">Bookmarks bar</H3>
                <DL><p>
                    <DT><A HREF="https://example.com/?a=1&amp;b=2" ADD_DATE="1700000001">Example &amp; Co</A>
                    <DT><A HREF="javascript:void(0)">Bookmarklet</A>
                    <DT><H3>Nested</H3>
                    <DL><p>
                        <DT><A HREF="http://old.example/">  </A>
                    </DL><p>
                </DL><p>
            </DL><p>
            """;
        var roots = BookmarksHtml.Parse(html);
        var bar = Assert.Single(roots);
        Assert.True(bar.Toolbar);
        Assert.Equal(1_700_000_000_000, bar.AddDate);
        Assert.Equal(2, bar.Items.Count);
        Assert.Equal("https://example.com/?a=1&b=2", bar.Items[0].Url);
        Assert.Equal("Example & Co", bar.Items[0].Title);
        // An empty title falls back to the address.
        Assert.Equal("http://old.example/", bar.Items[1].Items[0].Title);

        var again = BookmarksHtml.Parse(BookmarksHtml.Export(roots));
        Assert.Equal(Flatten(roots), Flatten(again));
    }

    private static List<string> Flatten(IEnumerable<BookmarkNode> nodes) =>
        nodes.SelectMany(n => new[] { $"{n.Title}|{n.Url}|{n.AddDate}|{n.Toolbar}" }.Concat(Flatten(n.Items))).ToList();
}
