using BrowsePocket.Browser;
using Microsoft.Data.Sqlite;

namespace BrowsePocket.Data;

/// <summary>History (FR-10): one row per address, a full-text index for the omnibox, grouped by day in the library.</summary>
public sealed class HistoryStore(Database db, Func<long>? clock = null)
{
    private readonly Func<long> _now = clock ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

    private const string Columns = "id, url, title, visitCount, typedCount, lastVisit";

    private static HistoryEntry Read(SqliteDataReader r) => new(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt32(3), r.GetInt32(4), r.GetInt64(5));

    /// <summary>Counts a visit. <paramref name="typed"/> is true when the address came from the omnibox, which ranks it higher.</summary>
    public void Record(string url, string title, bool typed)
    {
        if (!Urls.IsWeb(url)) return;
        db.Execute("""
            INSERT INTO history (url, title, visitCount, typedCount, lastVisit) VALUES ($1, $2, 1, $3, $4)
            ON CONFLICT(url) DO UPDATE SET title = CASE WHEN $2 = '' THEN title ELSE $2 END,
                visitCount = visitCount + 1, typedCount = typedCount + $3, lastVisit = $4
            """, url, title.Take(2_000), typed ? 1 : 0, _now());
    }

    public void SetTitle(string url, string title)
    {
        if (!string.IsNullOrWhiteSpace(title)) db.Execute("UPDATE history SET title = $2 WHERE url = $1", url, title.Take(2_000));
    }

    public HistoryEntry? ByUrl(string url) => db.Query($"SELECT {Columns} FROM history WHERE url = $1", Read, url).FirstOrDefault();

    /// <summary>Omnibox matches from the full-text index, best first.</summary>
    public List<HistoryEntry> Suggest(string input, int limit = 8)
    {
        var query = Suggestions.FtsQuery(input);
        if (query == null) return [];
        var now = _now();
        return db.Query("SELECT h.id, h.url, h.title, h.visitCount, h.typedCount, h.lastVisit FROM history_fts JOIN history h ON h.id = history_fts.rowid WHERE history_fts MATCH $1 LIMIT 60",
                Read, FtsEscape(query))
            .OrderByDescending(h => Frecency.Score(h.VisitCount, h.TypedCount, now - h.LastVisit))
            .Take(limit)
            .ToList();
    }

    /// <summary>Quotes each prefix word, so FTS5 operators typed by the user ("AND", "-", ":") are just text.</summary>
    private static string FtsEscape(string query) =>
        string.Join(' ', query.Split(' ').Select(t => "\"" + t.TrimEnd('*').Replace("\"", "\"\"") + "\"*"));

    /// <summary>The newest visits first, optionally filtered by text in the title or address.</summary>
    public List<HistoryEntry> Recent(int limit, string? filter = null) => string.IsNullOrWhiteSpace(filter)
        ? db.Query($"SELECT {Columns} FROM history ORDER BY lastVisit DESC LIMIT $1", Read, limit)
        : db.Query($"SELECT {Columns} FROM history WHERE title LIKE $2 ESCAPE '\\' OR url LIKE $2 ESCAPE '\\' ORDER BY lastVisit DESC LIMIT $1",
            Read, limit, "%" + LikeEscape(filter.Trim()) + "%");

    /// <summary>One tile per site, ranked by frecency, for the new-tab page.</summary>
    public List<HistoryEntry> MostVisited(int limit)
    {
        var now = _now();
        return db.Query($"SELECT {Columns} FROM history ORDER BY visitCount DESC, lastVisit DESC LIMIT 80", Read)
            .OrderByDescending(h => Frecency.Score(h.VisitCount, h.TypedCount, now - h.LastVisit))
            .DistinctBy(h => Urls.Host(h.Url))
            .Take(limit)
            .ToList();
    }

    public List<HistoryEntry> All() => db.Query($"SELECT {Columns} FROM history ORDER BY id", Read);

    public void Delete(long id) => db.Execute("DELETE FROM history WHERE id = $1", id);

    /// <summary>Deletes visits from the last <paramref name="span"/>; null clears everything.</summary>
    public void Clear(TimeSpan? span) =>
        db.Execute("DELETE FROM history WHERE lastVisit >= $1", span == null ? 0 : _now() - (long)span.Value.TotalMilliseconds);

    /// <summary>Puts a row exactly as given (backup restore). The id is chosen by the database.</summary>
    internal void Put(HistoryEntry e) => db.Execute("""
        INSERT INTO history (url, title, visitCount, typedCount, lastVisit) VALUES ($1, $2, $3, $4, $5)
        ON CONFLICT(url) DO UPDATE SET title = $2, visitCount = $3, typedCount = $4, lastVisit = $5
        """, e.Url, e.Title, e.VisitCount, e.TypedCount, e.LastVisit);

    internal static string LikeEscape(string text) => text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}

/// <summary>Bookmarks (FR-09) as a tree under the three root folders every browser's bookmark file knows.</summary>
public sealed class BookmarkStore(Database db)
{
    private long _version;

    /// <summary>Monotonically increases on any bookmark mutation, so UI toolbars can skip redundant queries.</summary>
    public long Version => Interlocked.Read(ref _version);

    public const string Bar = "Bookmarks bar";
    public const string Mobile = "Mobile";
    public const string Other = "Other";
    public static readonly IReadOnlyList<string> Roots = [Bar, Mobile, Other];

    /// <summary>What other browsers call the same three folders in their exports.</summary>
    private static readonly HashSet<string> BarNames = ["bookmarks bar", "bookmarks toolbar", "favorites bar", "favourites bar"];
    private static readonly HashSet<string> MobileNames = ["mobile", "mobile bookmarks"];
    private static readonly HashSet<string> OtherNames = ["other", "other bookmarks", "bookmarks menu", "other favorites", "other favourites"];

    private const string Columns = "id, parentId, isFolder, title, url, position, createdAt";

    private static Bookmark Read(SqliteDataReader r) =>
        new(r.GetInt64(0), r.NullableLong(1), r.GetInt64(2) != 0, r.GetString(3), r.NullableString(4), r.GetInt32(5), r.GetInt64(6));

    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public void SeedRoots()
    {
        if (db.Scalar<long>("SELECT COUNT(*) FROM bookmarks") > 0) return;
        for (var i = 0; i < Roots.Count; i++)
            db.Insert("INSERT INTO bookmarks (parentId, isFolder, title, url, position, createdAt) VALUES (NULL, 1, $1, NULL, $2, $3)", Roots[i], i, Now);
        Interlocked.Increment(ref _version);
    }

    public List<Bookmark> All() => db.Query($"SELECT {Columns} FROM bookmarks ORDER BY id", Read);

    public List<Bookmark> Children(long? parentId) => parentId == null
        ? db.Query($"SELECT {Columns} FROM bookmarks WHERE parentId IS NULL ORDER BY position, id", Read)
        : db.Query($"SELECT {Columns} FROM bookmarks WHERE parentId = $1 ORDER BY position, id", Read, parentId);

    public Bookmark? ById(long id) => db.Query($"SELECT {Columns} FROM bookmarks WHERE id = $1", Read, id).FirstOrDefault();

    public Bookmark? ByUrl(string url) => db.Query($"SELECT {Columns} FROM bookmarks WHERE url = $1 AND isFolder = 0 LIMIT 1", Read, url).FirstOrDefault();

    public bool IsBookmarked(string url) => ByUrl(url) != null;

    public List<Bookmark> Search(string text, int limit = 50)
    {
        var like = "%" + HistoryStore.LikeEscape(text.Trim()) + "%";
        return db.Query($"SELECT {Columns} FROM bookmarks WHERE isFolder = 0 AND (title LIKE $1 ESCAPE '\\' OR url LIKE $1 ESCAPE '\\') ORDER BY createdAt DESC LIMIT $2", Read, like, limit);
    }

    public long? RootId(string name) =>
        db.Query("SELECT id FROM bookmarks WHERE parentId IS NULL AND isFolder = 1 AND title = $1 LIMIT 1", r => (long?)r.GetInt64(0), name).FirstOrDefault();

    private int NextPosition(long? parentId) => parentId == null
        ? (int)db.Scalar<long>("SELECT COALESCE(MAX(position) + 1, 0) FROM bookmarks WHERE parentId IS NULL")
        : (int)db.Scalar<long>("SELECT COALESCE(MAX(position) + 1, 0) FROM bookmarks WHERE parentId = $1", parentId);

    /// <summary>The star in the address bar: adds to the bookmarks bar, or removes the bookmark when it exists.</summary>
    public bool Toggle(string url, string title)
    {
        var existing = ByUrl(url);
        if (existing != null)
        {
            Delete(existing.Id);
            return false;
        }
        SeedRoots();
        Add(url, title, RootId(Bar));
        return true;
    }

    public long Add(string url, string title, long? parentId)
    {
        var id = db.Insert("INSERT INTO bookmarks (parentId, isFolder, title, url, position, createdAt) VALUES ($1, 0, $2, $3, $4, $5)",
            parentId, string.IsNullOrWhiteSpace(title) ? url : title.Take(2_000), url, NextPosition(parentId), Now);
        Interlocked.Increment(ref _version);
        return id;
    }

    public long AddFolder(string name, long? parentId)
    {
        var id = db.Insert("INSERT INTO bookmarks (parentId, isFolder, title, url, position, createdAt) VALUES ($1, 1, $2, NULL, $3, $4)",
            parentId, name.Take(2_000), NextPosition(parentId), Now);
        Interlocked.Increment(ref _version);
        return id;
    }

    public void Rename(long id, string title, string? url = null)
    {
        if (url != null && !Urls.IsWeb(url)) return;
        db.Execute("UPDATE bookmarks SET title = $2, url = COALESCE($3, url) WHERE id = $1", id, title.Take(2_000), url);
        Interlocked.Increment(ref _version);
    }

    /// <summary>Moves a bookmark or folder; a folder cannot move into itself or one of its own children.</summary>
    public bool Move(long id, long? parentId)
    {
        var bookmark = ById(id);
        if (bookmark == null) return false;
        if (bookmark.IsFolder && (parentId == id || IsDescendant(parentId, id))) return false;
        db.Execute("UPDATE bookmarks SET parentId = $2, position = $3 WHERE id = $1", id, parentId, NextPosition(parentId));
        Interlocked.Increment(ref _version);
        return true;
    }

    private bool IsDescendant(long? candidate, long ancestor)
    {
        var current = candidate;
        for (var depth = 0; current != null && depth < 128; depth++)
        {
            if (current == ancestor) return true;
            current = ById(current.Value)?.ParentId;
        }
        return false;
    }

    /// <summary>Deletes a bookmark, or a folder with everything inside it.</summary>
    public void Delete(long id)
    {
        db.InTransaction(() =>
        {
            foreach (var child in Children(id)) Delete(child.Id);
            db.Execute("DELETE FROM bookmarks WHERE id = $1", id);
        });
        Interlocked.Increment(ref _version);
    }

    public void Clear()
    {
        db.Execute("DELETE FROM bookmarks");
        Interlocked.Increment(ref _version);
    }

    /// <summary>Every bookmark as a tree under the root folders, for a bookmarks HTML file.</summary>
    public List<BookmarkNode> ExportTree()
    {
        var byParent = All().ToLookup(b => b.ParentId);
        BookmarkNode Build(Bookmark b, int depth) => new(b.Title, b.IsFolder ? null : b.Url, b.CreatedAt,
            depth > 64 ? [] : byParent[b.Id].OrderBy(c => c.Position).Select(c => Build(c, depth + 1)).ToList(),
            b.ParentId == null && b.Title == Bar);
        return byParent[null].OrderBy(b => b.Position).Select(b => Build(b, 0)).ToList();
    }

    /// <summary>
    /// Adds a bookmarks file from another browser. Its bookmarks-bar, mobile and "other" folders go
    /// into ours; anything else lands in Other. Links already in the same folder are skipped, so
    /// importing the same file twice adds nothing. Returns how many bookmarks were added.
    /// </summary>
    public int ImportTree(IReadOnlyList<BookmarkNode> nodes)
    {
        SeedRoots();
        var bar = RootId(Bar);
        var mobile = RootId(Mobile);
        var other = RootId(Other);
        var added = 0;

        void Merge(IEnumerable<BookmarkNode> items, long? parentId, int depth)
        {
            if (depth > 64) return;
            var existing = Children(parentId);
            foreach (var node in items)
            {
                var created = node.AddDate > 0 ? node.AddDate : Now;
                if (node.IsFolder)
                {
                    var folderId = existing.FirstOrDefault(b => b.IsFolder && b.Title == node.Title)?.Id
                        ?? db.Insert("INSERT INTO bookmarks (parentId, isFolder, title, url, position, createdAt) VALUES ($1, 1, $2, NULL, $3, $4)",
                            parentId, string.IsNullOrWhiteSpace(node.Title) ? "Folder" : node.Title, NextPosition(parentId), created);
                    Merge(node.Items, folderId, depth + 1);
                }
                else if (!existing.Any(b => !b.IsFolder && b.Url == node.Url))
                {
                    db.Insert("INSERT INTO bookmarks (parentId, isFolder, title, url, position, createdAt) VALUES ($1, 0, $2, $3, $4, $5)",
                        parentId, node.Title, node.Url, NextPosition(parentId), created);
                    added++;
                }
            }
        }

        db.InTransaction(() =>
        {
            foreach (var node in nodes)
            {
                var name = node.Title.ToLowerInvariant();
                long? target = !node.IsFolder ? null
                    : node.Toolbar || BarNames.Contains(name) ? bar
                    : MobileNames.Contains(name) ? mobile
                    : OtherNames.Contains(name) ? other
                    : null;
                if (target != null) Merge(node.Items, target, 1); else Merge([node], other, 1);
            }
        });
        Interlocked.Increment(ref _version);
        return added;
    }

    /// <summary>Inserts a row with a fresh id (backup restore); returns the new id.</summary>
    internal long Insert(Bookmark b, long? parentId)
    {
        var id = db.Insert("INSERT INTO bookmarks (parentId, isFolder, title, url, position, createdAt) VALUES ($1, $2, $3, $4, $5, $6)",
            parentId, b.IsFolder, b.Title, b.IsFolder ? null : b.Url, NextPosition(parentId), b.CreatedAt);
        Interlocked.Increment(ref _version);
        return id;
    }
}

/// <summary>The reading list (FR-11): pages saved for later.</summary>
public sealed class ReadingListStore(Database db)
{
    private const string Columns = "id, url, title, excerpt, archiveFile, savedAt, readAt";

    private static ReadingItem Read(SqliteDataReader r) =>
        new(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.NullableString(4), r.GetInt64(5), r.NullableLong(6));

    public List<ReadingItem> List() => db.Query($"SELECT {Columns} FROM reading_list ORDER BY savedAt DESC", Read);

    public ReadingItem? ByUrl(string url) => db.Query($"SELECT {Columns} FROM reading_list WHERE url = $1", Read, url).FirstOrDefault();

    public ReadingItem? ById(long id) => db.Query($"SELECT {Columns} FROM reading_list WHERE id = $1", Read, id).FirstOrDefault();

    public bool Add(string url, string title, string excerpt = "")
    {
        if (!Urls.IsWeb(url) || ByUrl(url) != null) return false;
        db.Insert("INSERT INTO reading_list (url, title, excerpt, archiveFile, savedAt, readAt) VALUES ($1, $2, $3, NULL, $4, NULL)",
            url, string.IsNullOrWhiteSpace(title) ? url : title.Take(2_000), excerpt.Take(2_000), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        return true;
    }

    public void MarkRead(long id, bool read) =>
        db.Execute("UPDATE reading_list SET readAt = $2 WHERE id = $1", id, read ? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() : null);

    public void Delete(long id) => db.Execute("DELETE FROM reading_list WHERE id = $1", id);

    internal void Clear() => db.Execute("DELETE FROM reading_list");

    internal void Insert(ReadingItem item, string? archive) =>
        db.Insert("INSERT INTO reading_list (url, title, excerpt, archiveFile, savedAt, readAt) VALUES ($1, $2, $3, $4, $5, $6)",
            item.Url, item.Title, item.Excerpt ?? "", archive, item.SavedAt, item.ReadAt);

    public void SetArchive(long id, string archive) => db.Execute("UPDATE reading_list SET archiveFile = $2 WHERE id = $1", id, archive);
}

/// <summary>
/// Per-site overrides (FR-19), keyed by origin. Reads come from an in-memory copy, because the
/// request handler asks on the UI thread for every request.
/// </summary>
public sealed class SiteSettingsStore
{
    private readonly Database _db;
    private volatile Dictionary<string, SiteSettings> _cache = [];

    public SiteSettingsStore(Database db)
    {
        _db = db;
        Reload();
    }

    private const string Columns = "origin, javascript, cookies3p, blocking, desktopMode, textZoom, darkening, camera, microphone, location, protectedMedia, popups, autoplay, updatedAt, notifications, clipboard";

    private static SiteSettings Read(SqliteDataReader r) => new(r.GetString(0), r.NullableBool(1), r.NullableBool(2), r.NullableBool(3),
        r.NullableBool(4), r.NullableInt(5), r.NullableBool(6), r.NullableBool(7), r.NullableBool(8), r.NullableBool(9), r.NullableBool(10),
        r.NullableBool(11), r.NullableBool(12), r.GetInt64(13), r.NullableBool(14), r.NullableBool(15));

    public void Reload() => _cache = _db.Query($"SELECT {Columns} FROM site_settings", Read).ToDictionary(s => s.Origin);

    public IReadOnlyList<SiteSettings> All() => _cache.Values.OrderBy(s => s.Origin).ToList();

    /// <summary>The overrides for the page's origin; an all-defaults row when there are none.</summary>
    public SiteSettings For(string url)
    {
        var origin = Urls.Origin(url);
        return _cache.TryGetValue(origin, out var s) ? s : new SiteSettings(origin);
    }

    /// <summary>Saves the row, or drops it when every override is back at its default.</summary>
    public void Put(SiteSettings settings)
    {
        if (!Urls.IsWeb(settings.Origin)) return;
        var stamped = settings with { UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
        if (stamped.IsDefault) _db.Execute("DELETE FROM site_settings WHERE origin = $1", stamped.Origin);
        else Write(stamped);
        Reload();
    }

    internal void Write(SiteSettings s) => _db.Execute($"""
        INSERT OR REPLACE INTO site_settings ({Columns}) VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16)
        """, s.Origin, s.Javascript, s.Cookies3p, s.Blocking, s.DesktopMode, s.TextZoom, s.Darkening, s.Camera, s.Microphone, s.Location,
        s.ProtectedMedia, s.Popups, s.Autoplay, s.UpdatedAt, s.Notifications, s.Clipboard);

    public void Reset(string origin)
    {
        _db.Execute("DELETE FROM site_settings WHERE origin = $1", origin);
        Reload();
    }

    public void Clear()
    {
        _db.Execute("DELETE FROM site_settings");
        Reload();
    }
}

/// <summary>The user's own search engines; the built-in ones come with the app.</summary>
public sealed class SearchEngineStore(Database db)
{
    /// <summary>Custom engines get ids from 1000, so they never collide with the built-in 1–6.</summary>
    private const long FirstCustomId = 1000;

    public List<SearchEngine> All() =>
        [.. SearchEngine.BuiltIn, .. db.Query("SELECT id, name, searchUrl, suggestUrl, position FROM search_engines ORDER BY position, id",
            r => new SearchEngine(r.GetInt64(0) + FirstCustomId, r.GetString(1), r.GetString(2), r.NullableString(3), false, r.GetInt32(4)))];

    public List<SearchEngineRow> Custom() =>
        All().Where(e => !e.IsBuiltIn).Select(e => new SearchEngineRow(e.Id, e.Name, e.SearchUrl, e.SuggestUrl, false, e.Position)).ToList();

    public long Add(string name, string searchUrl, string? suggestUrl = null)
    {
        if (!SearchEngine.IsValidTemplate(searchUrl)) throw new ArgumentException("The address needs %s where the search words go.");
        return db.Insert("INSERT INTO search_engines (name, searchUrl, suggestUrl, position) VALUES ($1, $2, $3, 100)",
            name.Take(100), searchUrl, suggestUrl is { } s && SearchEngine.IsValidTemplate(s) ? s : null) + FirstCustomId;
    }

    public void Delete(long id) => db.Execute("DELETE FROM search_engines WHERE id = $1", id - FirstCustomId);

    internal void Clear() => db.Execute("DELETE FROM search_engines");
}

/// <summary>New-tab tiles the user pinned (kept for backups; the new-tab page shows most-visited too).</summary>
public sealed class PinnedSiteStore(Database db)
{
    public List<PinnedSite> List() =>
        db.Query("SELECT id, url, title, position FROM pinned_sites ORDER BY position, id", r => new PinnedSite(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt32(3)));

    public void Add(string url, string title)
    {
        if (!Urls.IsWeb(url) || List().Count >= 8) return;
        db.Execute("INSERT OR IGNORE INTO pinned_sites (url, title, position) VALUES ($1, $2, $3)", url, title, List().Count);
    }

    public void Delete(long id) => db.Execute("DELETE FROM pinned_sites WHERE id = $1", id);

    internal void Clear() => db.Execute("DELETE FROM pinned_sites");
}

/// <summary>One file the downloads panel lists. Status is running, paused, done, failed or blocked.</summary>
public sealed record DownloadRecord(long Id, string Url, string FileName, string Path, string MimeType, long TotalBytes, long ReceivedBytes, string Status, long CreatedAt)
{
    public const string Running = "running";
    public const string Paused = "paused";
    public const string Done = "done";
    public const string Failed = "failed";
    public const string Blocked = "blocked";
}

public sealed class DownloadStore(Database db)
{
    private static DownloadRecord Read(SqliteDataReader r) =>
        new(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetInt64(5), r.GetInt64(6), r.GetString(7), r.GetInt64(8));

    public List<DownloadRecord> List(int limit = 200) =>
        db.Query("SELECT id, url, fileName, path, mimeType, totalBytes, receivedBytes, status, createdAt FROM downloads ORDER BY createdAt DESC, id DESC LIMIT $1", Read, limit);

    public long Add(string url, string fileName, string path, string mimeType, long totalBytes) =>
        db.Insert("INSERT INTO downloads (url, fileName, path, mimeType, totalBytes, receivedBytes, status, createdAt) VALUES ($1, $2, $3, $4, $5, 0, $6, $7)",
            url.Take(8_192), fileName, path, mimeType, totalBytes, DownloadRecord.Running, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

    public void Update(long id, long receivedBytes, long totalBytes, string status) =>
        db.Execute("UPDATE downloads SET receivedBytes = $2, totalBytes = $3, status = $4 WHERE id = $1", id, receivedBytes, totalBytes, status);

    public void Delete(long id) => db.Execute("DELETE FROM downloads WHERE id = $1", id);

    /// <summary>Downloads that were still running when the app closed can't be resumed later.</summary>
    public void FailInterrupted() =>
        db.Execute("UPDATE downloads SET status = $1 WHERE status IN ($2, $3)", DownloadRecord.Failed, DownloadRecord.Running, DownloadRecord.Paused);

    public void ClearFinished() => db.Execute("DELETE FROM downloads WHERE status <> $1 AND status <> $2", DownloadRecord.Running, DownloadRecord.Paused);
}
