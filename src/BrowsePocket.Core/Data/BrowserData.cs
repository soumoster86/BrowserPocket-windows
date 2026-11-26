namespace BrowsePocket.Data;

/// <summary>Everything BrowsePocket keeps in its database, and backups made from it and restored into it.</summary>
public sealed class BrowserData : IDisposable
{
    public BrowserData(string databasePath, string archiveDirectory)
    {
        Db = new Database(databasePath);
        ArchiveDirectory = archiveDirectory;
        History = new HistoryStore(Db);
        Bookmarks = new BookmarkStore(Db);
        ReadingList = new ReadingListStore(Db);
        Sites = new SiteSettingsStore(Db);
        SearchEngines = new SearchEngineStore(Db);
        Pinned = new PinnedSiteStore(Db);
        Downloads = new DownloadStore(Db);
        Bookmarks.SeedRoots();
        Downloads.FailInterrupted();
    }

    public Database Db { get; }
    public string ArchiveDirectory { get; }
    public HistoryStore History { get; }
    public BookmarkStore Bookmarks { get; }
    public ReadingListStore ReadingList { get; }
    public SiteSettingsStore Sites { get; }
    public SearchEngineStore SearchEngines { get; }
    public PinnedSiteStore Pinned { get; }
    public DownloadStore Downloads { get; }

    /// <summary>The preference names a backup carries, shared with Android where the meaning is the same.</summary>
    public static readonly IReadOnlySet<string> BackedUpPreferences = new HashSet<string>
    {
        "searchEngineId", "searchSuggestions", "blocking", "block3pCookies", "hideCookieBanners", "httpsOnly", "safeBrowsing", "gpc", "theme",
        "readerTheme", "readerFontSize", "readerSerif", "win.bookmarksBar", "win.lookalike", "win.stripTrackingParams", "win.accent",
        "win.homeButton", "win.homePage", "win.addressBar", "win.themePreset", "win.tintedChrome", "win.privacyDashboard",
    };

    /// <summary>The most an offline copy may take: a page larger than this is saved to the list without a copy.</summary>
    public const int MaxArchiveChars = 30_000_000;

    /// <summary>The file for an archive name from the reading list; only the file name counts, so a crafted backup can't point elsewhere.</summary>
    public string ArchivePath(string archiveFile) => Path.Combine(ArchiveDirectory, Path.GetFileName(archiveFile));

    /// <summary>Stores an MHTML snapshot as the offline copy of a reading-list item (FR-11). Returns false when it is too large.</summary>
    public bool SaveArchive(long itemId, string mhtml)
    {
        if (string.IsNullOrEmpty(mhtml) || mhtml.Length > MaxArchiveChars || ReadingList.ById(itemId) is not { } item) return false;
        Directory.CreateDirectory(ArchiveDirectory);
        var name = Guid.NewGuid().ToString("D") + ".mht";
        File.WriteAllText(Path.Combine(ArchiveDirectory, name), mhtml, new System.Text.UTF8Encoding(false));
        ReadingList.SetArchive(itemId, name);
        if (item.ArchiveFile != null) TryDelete(ArchivePath(item.ArchiveFile));
        return true;
    }

    /// <summary>Removes a reading-list item and its offline copy.</summary>
    public void DeleteReadingItem(long id)
    {
        var item = ReadingList.ById(id);
        ReadingList.Delete(id);
        if (item?.ArchiveFile != null) TryDelete(ArchivePath(item.ArchiveFile));
    }

    /// <summary>Writes a .browsepocket backup of this database to <paramref name="output"/>.</summary>
    public void Backup(Stream output, Settings settings, bool includeHistory, bool includeArchives, string password)
    {
        var data = new BackupData(
            Bookmarks: Bookmarks.All(),
            ReadingList: ReadingList.List(),
            SiteSettings: Sites.All(),
            SearchEngines: SearchEngines.Custom(),
            PinnedSites: Pinned.List(),
            History: includeHistory ? History.All() : [],
            Preferences: ExportPreferences(settings));
        BackupFile.Write(output, data, includeHistory, includeArchives, password,
            name => Path.Combine(ArchiveDirectory, name));
    }

    public sealed record RestoreResult(int Bookmarks, int ReadingList, int History, Settings Settings);

    /// <summary>
    /// Restores a backup. Merge keeps what is here and adds what is missing, matching bookmarks by
    /// folder and address; Replace clears the same kinds of data first. Nothing changes unless the
    /// whole file reads and checks out. A port of Android's Backups.apply.
    /// </summary>
    public RestoreResult Restore(Stream input, string password, bool replace, Settings current)
    {
        var staging = Path.Combine(ArchiveDirectory, ".staging-" + Guid.NewGuid().ToString("N"));
        var backup = BackupFile.Read(input, password, staging);
        var data = backup.Data;
        var archiveNames = new Dictionary<string, string>();
        var replacedArchives = new List<string>();
        RestoreResult? result = null;
        try
        {
            Directory.CreateDirectory(ArchiveDirectory);
            if (replace)
                replacedArchives.AddRange(ReadingList.List().Where(r => r.ArchiveFile != null).Select(r => Path.Combine(ArchiveDirectory, r.ArchiveFile!)));
            foreach (var (original, file) in backup.StagedArchives)
            {
                var name = Path.GetFileName(file);
                File.Move(file, Path.Combine(ArchiveDirectory, name));
                archiveNames[original] = name;
            }

            var settings = current;
            Db.InTransaction(() =>
            {
                if (replace)
                {
                    Bookmarks.Clear();
                    ReadingList.Clear();
                    Sites.Clear();
                    SearchEngines.Clear();
                    Pinned.Clear();
                    if (backup.Manifest.IncludesHistory) History.Clear(null);
                    Bookmarks.SeedRoots();
                }

                // Bookmarks: parents before children, each folder matched by name and each link by address.
                var added = 0;
                var ids = new Dictionary<long, long>();
                var byId = data.BookmarkList.ToDictionary(b => b.Id);
                int Depth(Bookmark b)
                {
                    var d = 0;
                    for (var parent = b.ParentId; parent != null && d < 64; d++) parent = byId.GetValueOrDefault(parent.Value)?.ParentId;
                    return d;
                }
                foreach (var bookmark in data.BookmarkList.OrderBy(Depth).ThenBy(b => b.Position))
                {
                    // A bookmark whose folder is missing from the file goes to the top level rather than vanishing.
                    long? parent = bookmark.ParentId is { } p && ids.TryGetValue(p, out var mapped) ? mapped : null;
                    var siblings = Bookmarks.Children(parent);
                    if (bookmark.IsFolder)
                    {
                        ids[bookmark.Id] = siblings.FirstOrDefault(s => s.IsFolder && s.Title == bookmark.Title)?.Id ?? Bookmarks.Insert(bookmark, parent);
                    }
                    else if (!siblings.Any(s => !s.IsFolder && s.Url == bookmark.Url))
                    {
                        Bookmarks.Insert(bookmark, parent);
                        added++;
                    }
                }

                var addedReading = 0;
                foreach (var item in data.ReadingItems)
                {
                    var archive = item.ArchiveFile is { } a ? archiveNames.GetValueOrDefault(a) : null;
                    var existing = ReadingList.ByUrl(item.Url);
                    if (existing == null)
                    {
                        ReadingList.Insert(item, archive);
                        addedReading++;
                    }
                    else if (archive != null && existing.ArchiveFile == null) ReadingList.SetArchive(existing.Id, archive);
                }

                var currentSites = Sites.All().ToDictionary(s => s.Origin);
                foreach (var site in data.Sites)
                {
                    if (!currentSites.TryGetValue(site.Origin, out var existing) || existing.UpdatedAt < site.UpdatedAt) Sites.Write(site);
                }

                // The user's own engines get new ids here, so a chosen engine is pointed at its new id.
                var engineIds = new Dictionary<long, long>();
                var currentEngines = SearchEngines.All();
                foreach (var engine in data.Engines)
                {
                    engineIds[engine.Id] = currentEngines.FirstOrDefault(e => e.SearchUrl == engine.SearchUrl)?.Id
                        ?? SearchEngines.Add(engine.Name, engine.SearchUrl, engine.SuggestUrl);
                }

                foreach (var site in data.Pinned) Pinned.Add(site.Url, site.Title);

                var addedHistory = 0;
                foreach (var entry in data.HistoryEntries)
                {
                    var existing = History.ByUrl(entry.Url);
                    if (existing == null)
                    {
                        History.Put(entry);
                        addedHistory++;
                    }
                    else
                    {
                        History.Put(existing with
                        {
                            Title = string.IsNullOrWhiteSpace(existing.Title) ? entry.Title : existing.Title,
                            VisitCount = Math.Max(existing.VisitCount, entry.VisitCount),
                            TypedCount = Math.Max(existing.TypedCount, entry.TypedCount),
                            LastVisit = Math.Max(existing.LastVisit, entry.LastVisit),
                        });
                    }
                }

                var preferences = new Dictionary<string, PreferenceValue>(data.Prefs);
                if (preferences.TryGetValue("searchEngineId", out var chosen) && long.TryParse(chosen.Value, out var old) && engineIds.TryGetValue(old, out var newId))
                    preferences["searchEngineId"] = new PreferenceValue("long", newId.ToString());
                settings = ImportPreferences(current, preferences);
                result = new RestoreResult(added, addedReading, addedHistory, settings);
            });
            Sites.Reload();
            foreach (var file in replacedArchives) TryDelete(file);
            return result!;
        }
        catch
        {
            // The database rolled back; offline copies moved in for it are removed again.
            foreach (var name in archiveNames.Values) TryDelete(Path.Combine(ArchiveDirectory, name));
            throw;
        }
        finally
        {
            try
            {
                if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
    }

    public static Dictionary<string, PreferenceValue> ExportPreferences(Settings s) => new()
    {
        ["searchEngineId"] = new("long", s.SearchEngineId.ToString()),
        ["searchSuggestions"] = new("boolean", Bool(s.SearchSuggestions)),
        ["blocking"] = new("boolean", Bool(s.Blocking)),
        ["block3pCookies"] = new("boolean", Bool(s.Block3pCookies)),
        ["hideCookieBanners"] = new("boolean", Bool(s.HideCookieBanners)),
        ["httpsOnly"] = new("boolean", Bool(s.HttpsOnly)),
        ["safeBrowsing"] = new("boolean", Bool(s.SafeBrowsing)),
        ["gpc"] = new("boolean", Bool(s.Gpc)),
        ["theme"] = new("string", s.Theme),
        ["readerTheme"] = new("string", s.ReaderTheme),
        ["readerFontSize"] = new("int", s.ReaderFontSize.ToString()),
        ["readerSerif"] = new("boolean", Bool(s.ReaderSerif)),
        ["win.bookmarksBar"] = new("string", s.BookmarksBar),
        ["win.lookalike"] = new("boolean", Bool(s.LookalikeWarnings)),
        ["win.stripTrackingParams"] = new("boolean", Bool(s.StripTrackingParams)),
        ["win.accent"] = new("string", s.AccentColor),
        ["win.homeButton"] = new("boolean", Bool(s.ShowHomeButton)),
        ["win.homePage"] = new("string", s.HomePage),
        ["win.addressBar"] = new("string", s.AddressBar),
        ["win.themePreset"] = new("string", s.ThemePreset),
        ["win.tintedChrome"] = new("boolean", Bool(s.TintedChrome)),
        ["win.privacyDashboard"] = new("boolean", Bool(s.ShowPrivacyDashboard)),
    };

    /// <summary>Applies the preferences BrowsePocket knows; anything else (phone-only, newer) is ignored.</summary>
    public static Settings ImportPreferences(Settings s, IReadOnlyDictionary<string, PreferenceValue> values)
    {
        bool B(string key, bool fallback) => values.TryGetValue(key, out var v) && v.Type == "boolean" && bool.TryParse(v.Value, out var b) ? b : fallback;
        string S(string key, string fallback) => values.TryGetValue(key, out var v) && v.Type == "string" ? v.Value : fallback;
        int I(string key, int fallback) => values.TryGetValue(key, out var v) && v.Type == "int" && int.TryParse(v.Value, out var i) ? i : fallback;
        long L(string key, long fallback) => values.TryGetValue(key, out var v) && v.Type == "long" && long.TryParse(v.Value, out var l) ? l : fallback;
        var theme = S("theme", s.Theme);
        return s with
        {
            SearchEngineId = L("searchEngineId", s.SearchEngineId),
            SearchSuggestions = B("searchSuggestions", s.SearchSuggestions),
            Blocking = B("blocking", s.Blocking),
            Block3pCookies = B("block3pCookies", s.Block3pCookies),
            HideCookieBanners = B("hideCookieBanners", s.HideCookieBanners),
            HttpsOnly = B("httpsOnly", s.HttpsOnly),
            SafeBrowsing = B("safeBrowsing", s.SafeBrowsing),
            Gpc = B("gpc", s.Gpc),
            Theme = theme is "SYSTEM" or "LIGHT" or "DARK" ? theme : s.Theme,
            ReaderTheme = S("readerTheme", s.ReaderTheme),
            ReaderFontSize = Math.Clamp(I("readerFontSize", s.ReaderFontSize), 16, 32),
            ReaderSerif = B("readerSerif", s.ReaderSerif),
            BookmarksBar = S("win.bookmarksBar", s.BookmarksBar) is var bar && bar is "NEWTAB" or "ALWAYS" or "NEVER" ? bar : s.BookmarksBar,
            LookalikeWarnings = B("win.lookalike", s.LookalikeWarnings),
            StripTrackingParams = B("win.stripTrackingParams", s.StripTrackingParams),
            AccentColor = BrowsePocket.Ui.Accents.Normalize(S("win.accent", s.AccentColor)),
            ShowHomeButton = B("win.homeButton", s.ShowHomeButton),
            // Only a web address is taken as a home page; anything else keeps the new-tab page.
            HomePage = S("win.homePage", s.HomePage) is var home && (home.Length == 0 || BrowsePocket.Browser.Urls.IsWeb(home)) ? home : s.HomePage,
            AddressBar = S("win.addressBar", s.AddressBar) is var place && place is "TOP" or "BOTTOM" ? place : s.AddressBar,
            ThemePreset = BrowsePocket.Ui.Themes.Normalize(S("win.themePreset", s.ThemePreset)),
            TintedChrome = B("win.tintedChrome", s.TintedChrome),
            ShowPrivacyDashboard = B("win.privacyDashboard", s.ShowPrivacyDashboard),
        };
    }

    private static string Bool(bool b) => b ? "true" : "false";

    public void Dispose() => Db.Dispose();
}
