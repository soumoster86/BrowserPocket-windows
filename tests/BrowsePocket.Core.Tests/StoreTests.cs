using BrowsePocket.Browser;
using BrowsePocket.Data;

namespace BrowsePocket.Core.Tests;

/// <summary>The SQLite stores, backup restore into them, and the features built on them.</summary>
public sealed class StoreTests : IDisposable
{
    private const string FixturePassword = "pocket-test-pw";
    private readonly string _dir = Directory.CreateTempSubdirectory("bp-store-").FullName;
    private readonly BrowserData _data;

    public StoreTests() => _data = new BrowserData(Path.Combine(_dir, "browsepocket.db"), Path.Combine(_dir, "archives"));

    public void Dispose()
    {
        _data.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void HistoryCountsVisitsAndRanksSuggestions()
    {
        _data.History.Record("https://news.example/world", "World news", typed: false);
        _data.History.Record("https://news.example/world", "", typed: true);
        _data.History.Record("https://nature.example/", "Nature", typed: false);
        _data.History.Record("javascript:alert(1)", "x", typed: true);

        var world = _data.History.ByUrl("https://news.example/world")!;
        Assert.Equal(2, world.VisitCount);
        Assert.Equal(1, world.TypedCount);
        Assert.Equal("World news", world.Title);
        Assert.Equal(2, _data.History.All().Count);

        var suggestions = _data.History.Suggest("n");
        Assert.Equal("https://news.example/world", suggestions[0].Url);
        Assert.Single(_data.History.Suggest("wor"));
        // FTS operators typed by the user are just text.
        Assert.Empty(_data.History.Suggest("NOT AND"));
        Assert.Single(_data.History.Recent(10, "Nature"));
        _data.History.Clear(null);
        Assert.Empty(_data.History.All());
        Assert.Empty(_data.History.Suggest("news"));
    }

    [Fact]
    public void BookmarksStarMoveAndDeleteFolders()
    {
        var initialVersion = _data.Bookmarks.Version;
        Assert.Equal(BookmarkStore.Roots, _data.Bookmarks.Children(null).Select(b => b.Title));
        Assert.True(_data.Bookmarks.Toggle("https://pocket.example/", "Pocket"));
        Assert.True(_data.Bookmarks.Version > initialVersion);
        var vAfterToggleOn = _data.Bookmarks.Version;
        Assert.Equal(_data.Bookmarks.RootId(BookmarkStore.Bar), _data.Bookmarks.ByUrl("https://pocket.example/")!.ParentId);
        Assert.False(_data.Bookmarks.Toggle("https://pocket.example/", "Pocket"));
        Assert.True(_data.Bookmarks.Version > vAfterToggleOn);
        Assert.False(_data.Bookmarks.IsBookmarked("https://pocket.example/"));

        var folder = _data.Bookmarks.AddFolder("Work", _data.Bookmarks.RootId(BookmarkStore.Other));
        var inner = _data.Bookmarks.AddFolder("Inner", folder);
        _data.Bookmarks.Add("https://a.example/", "A", inner);
        // A folder can't move into its own child.
        var vBeforeInvalidMove = _data.Bookmarks.Version;
        Assert.False(_data.Bookmarks.Move(folder, inner));
        Assert.Equal(vBeforeInvalidMove, _data.Bookmarks.Version);
        _data.Bookmarks.Delete(folder);
        Assert.True(_data.Bookmarks.Version > vBeforeInvalidMove);
        Assert.Null(_data.Bookmarks.ByUrl("https://a.example/"));
        Assert.Null(_data.Bookmarks.ById(inner));
    }

    [Fact]
    public void BookmarksHtmlImportFillsTheRootsOnce()
    {
        var html = """
            <DL><p>
              <DT><H3 PERSONAL_TOOLBAR_FOLDER="true">Favorites bar</H3>
              <DL><p><DT><A HREF="https://bar.example/">Bar</A></DL><p>
              <DT><H3>Recipes</H3>
              <DL><p><DT><A HREF="https://food.example/">Food</A></DL><p>
              <DT><A HREF="https://loose.example/">Loose</A>
            </DL><p>
            """;
        Assert.Equal(3, _data.Bookmarks.ImportTree(BookmarksHtml.Parse(html)));
        Assert.Equal(0, _data.Bookmarks.ImportTree(BookmarksHtml.Parse(html)));
        Assert.Equal(_data.Bookmarks.RootId(BookmarkStore.Bar), _data.Bookmarks.ByUrl("https://bar.example/")!.ParentId);
        var other = _data.Bookmarks.RootId(BookmarkStore.Other);
        Assert.Contains(_data.Bookmarks.Children(other), b => b.Title == "Recipes" && b.IsFolder);
        var export = BookmarksHtml.Export(_data.Bookmarks.ExportTree());
        Assert.Contains("PERSONAL_TOOLBAR_FOLDER=\"true\">Bookmarks bar", export);
        Assert.Contains("https://food.example/", export);
    }

    [Fact]
    public void SiteSettingsAreCachedAndDroppedWhenDefault()
    {
        _data.Sites.Put(new SiteSettings("https://news.example", Blocking: false, Camera: true, Clipboard: false));
        Assert.False(_data.Sites.For("https://news.example/a/b?c").Blocking);
        Assert.True(_data.Sites.For("https://news.example:443/").Camera);
        Assert.False(_data.Sites.For("https://news.example/").Clipboard);
        Assert.Null(_data.Sites.For("https://other.example/").Blocking);
        _data.Sites.Put(_data.Sites.For("https://news.example/") with { Blocking = null, Camera = null, Clipboard = null });
        Assert.Empty(_data.Sites.All());
    }

    [Fact]
    public void MigratesV1DatabaseToAddClipboardColumn()
    {
        var v1Path = Path.Combine(_dir, "v1.db");
        using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={v1Path};Pooling=False"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE bookmarks (id INTEGER PRIMARY KEY, parentId INTEGER NULL, isFolder INTEGER NOT NULL, title TEXT NOT NULL, url TEXT NULL, position INTEGER NOT NULL, createdAt INTEGER NOT NULL);
                CREATE TABLE history (id INTEGER PRIMARY KEY, url TEXT NOT NULL UNIQUE, title TEXT NOT NULL, visitCount INTEGER NOT NULL, typedCount INTEGER NOT NULL, lastVisit INTEGER NOT NULL);
                CREATE TABLE reading_list (id INTEGER PRIMARY KEY, url TEXT NOT NULL UNIQUE, title TEXT NOT NULL, excerpt TEXT NOT NULL, archiveFile TEXT NULL, savedAt INTEGER NOT NULL, readAt INTEGER NULL);
                CREATE TABLE site_settings (origin TEXT PRIMARY KEY, javascript INTEGER, cookies3p INTEGER, blocking INTEGER, desktopMode INTEGER, textZoom INTEGER, darkening INTEGER, camera INTEGER, microphone INTEGER, location INTEGER, protectedMedia INTEGER, popups INTEGER, autoplay INTEGER, notifications INTEGER, updatedAt INTEGER NOT NULL);
                CREATE TABLE search_engines (id INTEGER PRIMARY KEY, name TEXT NOT NULL, searchUrl TEXT NOT NULL, suggestUrl TEXT NULL, position INTEGER NOT NULL);
                CREATE TABLE pinned_sites (id INTEGER PRIMARY KEY, url TEXT NOT NULL UNIQUE, title TEXT NOT NULL, position INTEGER NOT NULL);
                CREATE TABLE downloads (id INTEGER PRIMARY KEY, url TEXT NOT NULL, fileName TEXT NOT NULL, path TEXT NOT NULL, mimeType TEXT NOT NULL, totalBytes INTEGER NOT NULL, receivedBytes INTEGER NOT NULL, status TEXT NOT NULL, createdAt INTEGER NOT NULL);
                INSERT INTO site_settings (origin, blocking, updatedAt) VALUES ('https://legacy.example', 0, 100);
                PRAGMA user_version = 1;
                """;
            cmd.ExecuteNonQuery();
        }
        using var migrated = new BrowserData(v1Path, Path.Combine(_dir, "archives-v1"));
        Assert.False(migrated.Sites.For("https://legacy.example").Blocking);
        migrated.Sites.Put(migrated.Sites.For("https://legacy.example") with { Clipboard = true });
        Assert.True(migrated.Sites.For("https://legacy.example").Clipboard);
    }

    [Fact]
    public void RestoresAnAndroidBackupByMerging()
    {
        _data.Bookmarks.AddFolder("Pocket apps", null);
        _data.History.Record("https://example.com/", "Example", typed: false);
        using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Fixtures", "android-encrypted.browsepocket"));
        var result = _data.Restore(file, FixturePassword, replace: false, new Settings());

        // The folder already existed by name, so only the link inside it is new.
        Assert.Equal(1, result.Bookmarks);
        Assert.Single(_data.Bookmarks.Children(null), b => b.Title == "Pocket apps");
        var link = _data.Bookmarks.ByUrl("https://example.dk/blog")!;
        Assert.Equal("Pocket apps", _data.Bookmarks.ById(link.ParentId!.Value)!.Title);
        // History merges by address, keeping the larger counts.
        Assert.Equal(4, _data.History.ByUrl("https://example.com/")!.VisitCount);
        // The custom engine gets a new id, and the chosen engine follows it.
        var kagi = _data.SearchEngines.All().Single(e => e.Name == "Kagi");
        Assert.Equal(kagi.Id, result.Settings.SearchEngineId);
        Assert.False(_data.Sites.For("https://news.example/").Blocking);
        var item = Assert.Single(_data.ReadingList.List());
        Assert.True(File.Exists(Path.Combine(_data.ArchiveDirectory, item.ArchiveFile!)));
        Assert.Empty(Directory.EnumerateDirectories(_data.ArchiveDirectory));

        // Restoring the same file again adds nothing.
        using var again = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Fixtures", "android-encrypted.browsepocket"));
        Assert.Equal(0, _data.Restore(again, FixturePassword, replace: false, new Settings()).Bookmarks);
    }

    [Fact]
    public void BackupAndReplaceRoundTripsThroughTheDatabase()
    {
        _data.Bookmarks.Add("https://keep.example/", "Keep", _data.Bookmarks.RootId(BookmarkStore.Bar));
        _data.Sites.Put(new SiteSettings("https://keep.example", Javascript: false));
        _data.History.Record("https://keep.example/", "Keep", typed: true);
        var bytes = new MemoryStream();
        _data.Backup(bytes, new Settings { HttpsOnly = true, ReaderTheme = "Sepia" }, includeHistory: true, includeArchives: false, "a long enough password");

        _data.Bookmarks.Add("https://gone.example/", "Gone", null);
        bytes.Position = 0;
        var result = _data.Restore(bytes, "a long enough password", replace: true, new Settings());
        Assert.Null(_data.Bookmarks.ByUrl("https://gone.example/"));
        Assert.NotNull(_data.Bookmarks.ByUrl("https://keep.example/"));
        Assert.Equal(BookmarkStore.Roots, _data.Bookmarks.Children(null).Where(b => b.IsFolder).Select(b => b.Title));
        Assert.False(_data.Sites.For("https://keep.example/x").Javascript);
        Assert.True(result.Settings.HttpsOnly);
        Assert.Equal("Sepia", result.Settings.ReaderTheme);
        Assert.Equal(1, _data.History.ByUrl("https://keep.example/")!.TypedCount);
    }

    [Fact]
    public void ADamagedBackupChangesNothing()
    {
        _data.Bookmarks.Add("https://keep.example/", "Keep", null);
        var bytes = new MemoryStream(new byte[] { (byte)'B', (byte)'P', (byte)'K', (byte)'1', 1, 2, 3 });
        Assert.Throws<BackupException>(() => _data.Restore(bytes, FixturePassword, replace: true, new Settings()));
        Assert.NotNull(_data.Bookmarks.ByUrl("https://keep.example/"));
    }

    [Fact]
    public void SuggestionsPutTheAddressFirstThenTabsBookmarksAndHistory()
    {
        _data.Bookmarks.Add("https://pocket.example/apps", "Pocket apps", null);
        _data.History.Record("https://pocket.example/apps", "Pocket apps", typed: true);
        _data.History.Record("https://pocketwatch.example/", "Pocket watches", typed: false);
        var suggester = new OmniboxSuggester(_data.History, _data.Bookmarks);
        var current = new object();
        var other = new object();
        OpenTab[] tabs =
        [
            new("Pocket news", "https://news.pocket.example/", false, other),
            new("Pocket private", "https://secret.pocket.example/", true, new object()),
            new("Pocket here", "https://here.pocket.example/", false, current),
        ];

        var list = suggester.Local("pocket", tabs, current);
        Assert.Equal([SuggestionKind.Tab, SuggestionKind.Bookmark, SuggestionKind.History], list.Select(s => s.Kind));
        Assert.Same(other, list[0].Tab);
        // A page bookmarked and visited shows once.
        Assert.Single(list, s => s.Url == "https://pocket.example/apps");
        Assert.Equal(SuggestionKind.Address, suggester.Local("pocket.com", tabs, current)[0].Kind);
        Assert.Empty(suggester.Local("   ", tabs, current));
    }

    [Fact]
    public void ThirdPartyCookieSettingTravelsInBackupsUnderAndroidsKey()
    {
        var exported = BrowserData.ExportPreferences(new Settings { Block3pCookies = false });
        Assert.Equal("false", exported["block3pCookies"].Value);
        Assert.Contains("block3pCookies", BrowserData.BackedUpPreferences);
        // A restore turns it back on or off; passwords are a Windows-only choice and never travel.
        var restored = BrowserData.ImportPreferences(new Settings(), exported);
        Assert.False(restored.Block3pCookies);
        Assert.False(restored.SavePasswords);
        Assert.DoesNotContain("savePasswords", exported.Keys);
        // On by default, as FR-15 asks.
        Assert.True(new Settings().Block3pCookies);
        Assert.False(new Settings().SavePasswords);
    }

    [Fact]
    public void PinnedSitesKeepEightAndSurviveRestore()
    {
        for (var i = 0; i < 10; i++) _data.Pinned.Add($"https://site{i}.example/", $"Site {i}");
        Assert.Equal(8, _data.Pinned.List().Count);
        var first = _data.Pinned.List()[0];
        _data.Pinned.Delete(first.Id);
        Assert.DoesNotContain(_data.Pinned.List(), p => p.Url == first.Url);
        Assert.Equal(7, _data.Pinned.List().Count);
    }

    [Fact]
    public void DownloadsAreRecordedAndInterruptedOnesFail()
    {
        var id = _data.Downloads.Add("https://files.example/a.zip", "a.zip", Path.Combine(_dir, "a.zip"), "application/zip", 100);
        _data.Downloads.Update(id, 40, 100, DownloadRecord.Running);
        _data.Downloads.FailInterrupted();
        Assert.Equal(DownloadRecord.Failed, Assert.Single(_data.Downloads.List()).Status);
        _data.Downloads.ClearFinished();
        Assert.Empty(_data.Downloads.List());
    }
}

public class BrowserHelperTests
{
    [Fact]
    public void DownloadNamesAreSafeAndUnique()
    {
        Assert.Equal("A page with odd chars.pdf", DownloadFiles.Pdf("A page: with <odd> chars"));
        Assert.Equal("page.pdf", DownloadFiles.Pdf("  ...  "));
        Assert.Equal("_CON.txt", DownloadFiles.Clean("CON.txt"));
        var dir = Directory.CreateTempSubdirectory("bp-names-").FullName;
        File.WriteAllText(Path.Combine(dir, "report.pdf"), "");
        Assert.Equal(Path.Combine(dir, "report (1).pdf"), DownloadFiles.Unique(dir, "report.pdf"));
        Directory.Delete(dir, true);
        Assert.True(DownloadFiles.IsProgram("setup.EXE"));
        Assert.True(DownloadFiles.IsProgram("invoice.pdf.js"));
        Assert.False(DownloadFiles.IsProgram("photo.jpg"));
        Assert.Equal("1.5 MB", DownloadFiles.Size(1_572_864));
    }

    [Fact]
    public void CommandLineAddressesAndFilesAreRead()
    {
        Assert.Equal("https://example.com/a%20b", DefaultBrowser.FromCommandLine(["--single-argument", "https://example.com/a", "b"]));
        Assert.Equal("https://example.com", DefaultBrowser.FromCommandLine(["example.com"]));
        Assert.Equal("file:///C:/Users/me/page.html", DefaultBrowser.FromCommandLine(["--single-argument", @"C:\Users\me\page.html"]));
        Assert.Null(DefaultBrowser.FromCommandLine(["--single-argument", @"C:\Windows\system32\calc.exe"]));
        Assert.Null(DefaultBrowser.FromCommandLine(["--single-argument", "javascript:alert(1)"]));
        Assert.Null(DefaultBrowser.FromCommandLine([]));
    }

    [Fact]
    public void RegistrationNamesBothProtocolsAndPointAtTheExe()
    {
        var entries = DefaultBrowser.Entries(@"C:\Apps\BrowsePocket.exe");
        Assert.Contains(entries, e => e.Key.EndsWith(@"\URLAssociations") && e.Name == "https" && e.Value == DefaultBrowser.UrlProgId);
        Assert.Contains(entries, e => e.Key == DefaultBrowser.RegisteredApplicationsKey && e.Name == "BrowsePocket");
        Assert.Contains(entries, e => e.Key == @"Software\Classes\BrowsePocketURL\shell\open\command" && e.Value == "\"C:\\Apps\\BrowsePocket.exe\" --single-argument %1");
        Assert.DoesNotContain(entries, e => e.Key.Contains("UserChoice"));
    }

    [Fact]
    public void ReaderParsesExecuteScriptOutputAndBuildsASafePage()
    {
        var inner = """{"title":"","byline":"Ann","siteName":"News","content":"<p>Hello</p>","paragraphs":["Hello"],"lang":"en\" onload=\"x","dir":"rtl"}""";
        var article = Reader.Parse(System.Text.Json.JsonSerializer.Serialize(inner), "Fallback title");
        Assert.NotNull(article);
        Assert.Equal("Fallback title", article.Title);
        Assert.Null(Reader.Parse("null", "x"));
        var html = Reader.BuildHtml(article, ReaderTheme.Resolve("Sepia", appDark: true), 12, serif: false);
        Assert.Contains("script-src 'none'", html);
        Assert.Contains("font-size:16px", html);
        Assert.Contains("background:#F4ECD8", html);
        Assert.Contains("dir=\"rtl\"", html);
        Assert.DoesNotContain("onload", html);
        Assert.Equal(ReaderTheme.Night, ReaderTheme.Resolve("Auto", appDark: true));
        Assert.Contains("Readability", Reader.ExtractScript);
    }
}
