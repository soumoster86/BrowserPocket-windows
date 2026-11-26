using Microsoft.Data.Sqlite;

namespace BrowsePocket.Data;

/// <summary>
/// The SQLite database behind history, bookmarks, the reading list, site settings and downloads.
/// The tables match the Android Room schema (Android design doc 8.1), so a backup maps one to one.
/// One connection is shared and every call takes a lock, which keeps writes in order; callers on
/// the UI thread use the async wrappers so the disk is never touched there.
/// </summary>
public sealed class Database : IDisposable
{
    public const int SchemaVersion = 2;

    private readonly SqliteConnection _connection;
    private readonly Lock _lock = new();

    /// <summary>Opens (or creates) the database at <paramref name="path"/>; ":memory:" for tests.</summary>
    public Database(string path)
    {
        if (path != ":memory:") Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        _connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        _connection.Open();
        Execute("PRAGMA journal_mode=WAL; PRAGMA foreign_keys=OFF; PRAGMA synchronous=NORMAL;");
        Migrate();
    }

    private void Migrate()
    {
        var version = Scalar<long>("PRAGMA user_version");
        if (version > SchemaVersion)
            throw new InvalidOperationException("This database comes from a newer BrowsePocket.");
        if (version == 0)
        {
            InTransaction(() =>
            {
                Execute("""
                    CREATE TABLE bookmarks (id INTEGER PRIMARY KEY, parentId INTEGER NULL, isFolder INTEGER NOT NULL,
                        title TEXT NOT NULL, url TEXT NULL, position INTEGER NOT NULL, createdAt INTEGER NOT NULL);
                    CREATE INDEX bookmarks_parent ON bookmarks(parentId);
                    CREATE INDEX bookmarks_url ON bookmarks(url);

                    CREATE TABLE history (id INTEGER PRIMARY KEY, url TEXT NOT NULL UNIQUE, title TEXT NOT NULL,
                        visitCount INTEGER NOT NULL, typedCount INTEGER NOT NULL, lastVisit INTEGER NOT NULL);
                    CREATE INDEX history_last ON history(lastVisit);
                    CREATE VIRTUAL TABLE history_fts USING fts5(title, url, content='history', content_rowid='id');
                    CREATE TRIGGER history_ai AFTER INSERT ON history BEGIN
                        INSERT INTO history_fts(rowid, title, url) VALUES (new.id, new.title, new.url); END;
                    CREATE TRIGGER history_ad AFTER DELETE ON history BEGIN
                        INSERT INTO history_fts(history_fts, rowid, title, url) VALUES ('delete', old.id, old.title, old.url); END;
                    CREATE TRIGGER history_au AFTER UPDATE ON history BEGIN
                        INSERT INTO history_fts(history_fts, rowid, title, url) VALUES ('delete', old.id, old.title, old.url);
                        INSERT INTO history_fts(rowid, title, url) VALUES (new.id, new.title, new.url); END;

                    CREATE TABLE reading_list (id INTEGER PRIMARY KEY, url TEXT NOT NULL UNIQUE, title TEXT NOT NULL,
                        excerpt TEXT NOT NULL, archiveFile TEXT NULL, savedAt INTEGER NOT NULL, readAt INTEGER NULL);

                    CREATE TABLE site_settings (origin TEXT PRIMARY KEY, javascript INTEGER, cookies3p INTEGER, blocking INTEGER,
                        desktopMode INTEGER, textZoom INTEGER, darkening INTEGER, camera INTEGER, microphone INTEGER, location INTEGER,
                        protectedMedia INTEGER, popups INTEGER, autoplay INTEGER, notifications INTEGER, clipboard INTEGER, updatedAt INTEGER NOT NULL);

                    CREATE TABLE search_engines (id INTEGER PRIMARY KEY, name TEXT NOT NULL, searchUrl TEXT NOT NULL,
                        suggestUrl TEXT NULL, position INTEGER NOT NULL);

                    CREATE TABLE pinned_sites (id INTEGER PRIMARY KEY, url TEXT NOT NULL UNIQUE, title TEXT NOT NULL, position INTEGER NOT NULL);

                    CREATE TABLE downloads (id INTEGER PRIMARY KEY, url TEXT NOT NULL, fileName TEXT NOT NULL, path TEXT NOT NULL,
                        mimeType TEXT NOT NULL, totalBytes INTEGER NOT NULL, receivedBytes INTEGER NOT NULL, status TEXT NOT NULL,
                        createdAt INTEGER NOT NULL);
                    """);
                Execute($"PRAGMA user_version = {SchemaVersion}");
            });
        }
        else if (version == 1)
        {
            InTransaction(() =>
            {
                Execute("ALTER TABLE site_settings ADD COLUMN clipboard INTEGER;");
                Execute($"PRAGMA user_version = {SchemaVersion}");
            });
        }
    }

    // ---- Small helpers the stores use ----------------------------------------------------------

    internal T Locked<T>(Func<T> work)
    {
        lock (_lock) return work();
    }

    internal void Locked(Action work)
    {
        lock (_lock) work();
    }

    /// <summary>Runs <paramref name="work"/> in one transaction: all of it is written, or none.</summary>
    public void InTransaction(Action work)
    {
        lock (_lock)
        {
            // Nested calls join the transaction already open.
            if (_current != null)
            {
                work();
                return;
            }
            using var transaction = _connection.BeginTransaction();
            _current = transaction;
            try
            {
                work();
                transaction.Commit();
            }
            finally
            {
                _current = null;
            }
        }
    }

    private SqliteTransaction? _current;

    private SqliteCommand Command(string sql, object?[] args)
    {
        var command = _connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = _current;
        for (var i = 0; i < args.Length; i++)
        {
            command.Parameters.AddWithValue("$" + (i + 1), args[i] switch
            {
                null => DBNull.Value,
                bool b => b ? 1L : 0L,
                var v => v,
            });
        }
        return command;
    }

    internal int Execute(string sql, params object?[] args)
    {
        lock (_lock)
        {
            using var command = Command(sql, args);
            return command.ExecuteNonQuery();
        }
    }

    internal long Insert(string sql, params object?[] args)
    {
        lock (_lock)
        {
            using var command = Command(sql + " RETURNING id", args);
            return (long)command.ExecuteScalar()!;
        }
    }

    internal T Scalar<T>(string sql, params object?[] args)
    {
        lock (_lock)
        {
            using var command = Command(sql, args);
            var value = command.ExecuteScalar();
            return value is null or DBNull ? default! : (T)Convert.ChangeType(value, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T));
        }
    }

    internal List<T> Query<T>(string sql, Func<SqliteDataReader, T> read, params object?[] args)
    {
        lock (_lock)
        {
            using var command = Command(sql, args);
            using var reader = command.ExecuteReader();
            var rows = new List<T>();
            while (reader.Read()) rows.Add(read(reader));
            return rows;
        }
    }

    public void Dispose()
    {
        lock (_lock) _connection.Dispose();
    }
}

internal static class ReaderExtensions
{
    public static long? NullableLong(this SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetInt64(i);
    public static int? NullableInt(this SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetInt32(i);
    public static bool? NullableBool(this SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetInt64(i) != 0;
    public static string? NullableString(this SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
}
