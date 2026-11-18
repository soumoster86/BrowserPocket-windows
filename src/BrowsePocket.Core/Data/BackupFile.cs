using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using BrowsePocket.Browser;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Security;

namespace BrowsePocket.Data;

/// <summary>Platform is "windows" in files this app writes and absent in Android's; Android ignores the field.</summary>
public sealed record BackupManifest(string App, int Schema, long CreatedAt, bool IncludesHistory, bool IncludesArchives, string? Platform = null)
{
    public const string AppName = "BrowsePocket";
    public const int CurrentSchema = 1;
}

/// <summary>Everything a backup holds besides the offline copies. The same shape as Android's BackupData.</summary>
public sealed record BackupData(
    IReadOnlyList<Bookmark>? Bookmarks = null,
    IReadOnlyList<ReadingItem>? ReadingList = null,
    IReadOnlyList<SiteSettings>? SiteSettings = null,
    // Only the user's own engines; the built-in ones come with the app.
    IReadOnlyList<SearchEngineRow>? SearchEngines = null,
    IReadOnlyList<PinnedSite>? PinnedSites = null,
    IReadOnlyList<HistoryEntry>? History = null,
    IReadOnlyDictionary<string, PreferenceValue>? Preferences = null)
{
    [JsonIgnore] public IReadOnlyList<Bookmark> BookmarkList => Bookmarks ?? [];
    [JsonIgnore] public IReadOnlyList<ReadingItem> ReadingItems => ReadingList ?? [];
    [JsonIgnore] public IReadOnlyList<SiteSettings> Sites => SiteSettings ?? [];
    [JsonIgnore] public IReadOnlyList<SearchEngineRow> Engines => SearchEngines ?? [];
    [JsonIgnore] public IReadOnlyList<PinnedSite> Pinned => PinnedSites ?? [];
    [JsonIgnore] public IReadOnlyList<HistoryEntry> HistoryEntries => History ?? [];
    [JsonIgnore] public IReadOnlyDictionary<string, PreferenceValue> Prefs => Preferences ?? new Dictionary<string, PreferenceValue>();
}

/// <summary>What a backup turned out to contain, after it was read and checked.</summary>
public sealed record ReadBackup(BackupManifest Manifest, BackupData Data, IReadOnlyDictionary<string, string> StagedArchives);

/// <summary>A backup could not be made or read; the message is written for the user.</summary>
public sealed class BackupException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The .browsepocket backup file, byte-compatible with the Android app (Backups.kt): a ZIP of
/// manifest.json, data.json and archives/&lt;uuid&gt;.mht, optionally sealed as
/// "BPK1" + 16-byte salt + 12-byte IV + AES-256-GCM(ZIP) with a 128-bit tag, under a key derived
/// from the password with PBKDF2-HMAC-SHA256 (210,000 rounds). Cookies, passwords, open tabs and
/// lock settings are never in it. Merging the data into the database is the app's job.
/// </summary>
public static partial class BackupFile
{
    public const string Extension = "browsepocket";
    public const string Platform = "windows";
    public const int MinPassword = 8;
    private const string Magic = "BPK1";
    private const string ManifestEntry = "manifest.json";
    private const string DataEntry = "data.json";
    private const string ArchivesPrefix = "archives/";
    private const int Pbkdf2Iterations = 210_000;
    private const long MaxTotal = 1024L * 1024 * 1024;
    private const long MaxJson = 64L * 1024 * 1024;
    private const long MaxArchive = 100L * 1024 * 1024;
    private const int MaxEntries = 20_000;
    private const int MaxRows = 500_000;
    private const int MaxText = 2_000;
    private const int MaxUrl = 8_192;
    private const int MaxPinned = 8;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DictionaryKeyPolicy = null,
        WriteIndented = false,
    };

    [GeneratedRegex("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\\.mht$")]
    private static partial Regex ArchiveName();

    public static bool IsValidArchiveName(string name) => ArchiveName().IsMatch(name);

    public static string NewArchiveName() => $"{Guid.NewGuid():D}.mht";

    /// <summary>
    /// Writes a backup to <paramref name="output"/>. <paramref name="archiveFile"/> maps a reading
    /// item's archive name to the file on disk, or null when it is missing. An empty password
    /// writes a plain ZIP.
    /// </summary>
    public static void Write(Stream output, BackupData data, bool includeHistory, bool includeArchives, string password,
        Func<string, string?>? archiveFile = null, long? createdAt = null)
    {
        if (password.Length > 0 && password.Length < MinPassword)
            throw new BackupException($"Use at least {MinPassword} characters for the backup password.");
        if (!includeHistory) data = data with { History = [] };
        var manifest = new BackupManifest(BackupManifest.AppName, BackupManifest.CurrentSchema,
            createdAt ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), includeHistory, includeArchives, Platform);

        var temp = Path.GetTempFileName();
        try
        {
            using (var file = File.Create(temp))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
            {
                WriteEntry(zip, ManifestEntry, JsonSerializer.SerializeToUtf8Bytes(manifest, Json));
                WriteEntry(zip, DataEntry, JsonSerializer.SerializeToUtf8Bytes(Normalise(data), Json));
                if (includeArchives && archiveFile != null)
                {
                    foreach (var item in data.ReadingItems)
                    {
                        if (item.ArchiveFile is not { } name || !IsValidArchiveName(name)) continue;
                        var path = archiveFile(name);
                        if (path == null || !File.Exists(path)) continue;
                        var entry = zip.CreateEntry(ArchivesPrefix + name);
                        using var target = entry.Open();
                        using var source = File.OpenRead(path);
                        source.CopyTo(target);
                    }
                }
            }

            using var plain = File.OpenRead(temp);
            if (password.Length == 0)
            {
                plain.CopyTo(output);
            }
            else
            {
                var salt = RandomNumberGenerator.GetBytes(16);
                var iv = RandomNumberGenerator.GetBytes(12);
                output.Write(Encoding.ASCII.GetBytes(Magic));
                output.Write(salt);
                output.Write(iv);
                var cipher = Cipher(password, salt, iv, encrypt: true);
                Pump(plain, output, cipher, long.MaxValue);
            }
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <summary>Every list present, so Android's reader (which requires them) always finds them.</summary>
    private static BackupData Normalise(BackupData d) => new(
        d.BookmarkList, d.ReadingItems, d.Sites, d.Engines, d.Pinned, d.HistoryEntries, d.Prefs);

    private static void WriteEntry(ZipArchive zip, string name, byte[] bytes)
    {
        using var stream = zip.CreateEntry(name).Open();
        stream.Write(bytes);
    }

    /// <summary>
    /// Reads and checks a backup. Offline copies are copied into <paramref name="stagingDirectory"/>
    /// under new names; the caller moves them into place once its database transaction commits, or
    /// deletes them. Nothing is trusted until the whole file has decrypted and its tag checked out.
    /// </summary>
    public static ReadBackup Read(Stream input, string password, string stagingDirectory)
    {
        var temp = Path.GetTempFileName();
        var staged = new Dictionary<string, string>();
        var ok = false;
        try
        {
            using (var plain = File.Create(temp))
            {
                var header = new byte[Magic.Length];
                var read = ReadUpTo(input, header);
                if (read == Magic.Length && Encoding.ASCII.GetString(header) == Magic)
                {
                    if (password.Length == 0) throw new BackupException("This backup is protected. Enter its password.");
                    var salt = ReadExactly(input, 16);
                    var iv = ReadExactly(input, 12);
                    try
                    {
                        Pump(input, plain, Cipher(password, salt, iv, encrypt: false), MaxTotal);
                    }
                    catch (InvalidCipherTextException e)
                    {
                        throw new BackupException("Incorrect password, or the backup is damaged.", e);
                    }
                }
                else
                {
                    plain.Write(header, 0, read);
                    CopyBounded(input, plain, MaxTotal - read);
                }
            }

            ZipArchive zip;
            try
            {
                zip = ZipFile.OpenRead(temp);
            }
            catch (InvalidDataException e)
            {
                throw new BackupException("This is not a BrowsePocket backup.", e);
            }
            using (zip)
            {
                if (zip.Entries.Count > MaxEntries) throw new BackupException("This backup has too many entries.");
                long expanded = 0;
                foreach (var entry in zip.Entries)
                {
                    if (entry.Length is < 0 or > MaxTotal) throw new BackupException("This backup is damaged.");
                    expanded += entry.Length;
                    if (expanded > MaxTotal) throw new BackupException("This backup is larger than BrowsePocket can restore.");
                }

                T ReadJson<T>(string name)
                {
                    var entry = zip.GetEntry(name) ?? throw new BackupException("This is not a BrowsePocket backup.");
                    using var stream = entry.Open();
                    var bytes = new MemoryStream();
                    CopyBounded(stream, bytes, MaxJson);
                    try
                    {
                        return JsonSerializer.Deserialize<T>(bytes.ToArray(), Json) ?? throw new BackupException("This backup is damaged.");
                    }
                    catch (JsonException e)
                    {
                        throw new BackupException("This backup is damaged.", e);
                    }
                }

                var manifest = ReadJson<BackupManifest>(ManifestEntry);
                if (manifest.App != BackupManifest.AppName) throw new BackupException("This is not a BrowsePocket backup.");
                if (manifest.Schema != BackupManifest.CurrentSchema) throw new BackupException("This backup comes from a newer BrowsePocket. Update the app first.");
                var data = Validate(ReadJson<BackupData>(DataEntry));

                Directory.CreateDirectory(stagingDirectory);
                foreach (var item in data.ReadingItems)
                {
                    if (item.ArchiveFile is not { } name || !IsValidArchiveName(name)) continue;
                    var entry = zip.GetEntry(ArchivesPrefix + name);
                    if (entry == null) continue;
                    var copy = Path.Combine(stagingDirectory, NewArchiveName());
                    staged[name] = copy;
                    using var source = entry.Open();
                    using var target = File.Create(copy);
                    CopyBounded(source, target, MaxArchive);
                }
                ok = true;
                return new ReadBackup(manifest, data, staged);
            }
        }
        catch (IOException e) when (e is not FileNotFoundException)
        {
            throw new BackupException("This backup file is incomplete or damaged.", e);
        }
        finally
        {
            File.Delete(temp);
            if (!ok) foreach (var file in staged.Values) File.Delete(file);
        }
    }

    /// <summary>Drops anything a hand-edited or damaged file could use to break the database or the app.</summary>
    public static BackupData Validate(BackupData data)
    {
        if (data.BookmarkList.Count > MaxRows || data.HistoryEntries.Count > MaxRows || data.ReadingItems.Count > MaxRows)
            throw new BackupException("This backup is larger than BrowsePocket can restore.");
        if (data.BookmarkList.Select(b => b.Id).Distinct().Count() != data.BookmarkList.Count)
            throw new BackupException("This backup is damaged: bookmarks repeat.");
        return data with
        {
            Bookmarks = data.BookmarkList.Where(b => b.IsFolder || IsWeb(b.Url))
                .Select(b => b with { Title = (b.Title ?? "").Take(MaxText), Url = b.Url?.Take(MaxUrl) }).ToList(),
            ReadingList = data.ReadingItems.Where(r => IsWeb(r.Url))
                .Select(r => r with { Title = (r.Title ?? "").Take(MaxText), Excerpt = (r.Excerpt ?? "").Take(MaxText), Url = r.Url.Take(MaxUrl) }).ToList(),
            SiteSettings = data.Sites.Where(s => IsWeb(s.Origin) && s.Origin.Length <= MaxUrl).ToList(),
            SearchEngines = data.Engines.Where(e => SearchEngine.IsValidTemplate(e.SearchUrl))
                .Select(e => e with { Name = (e.Name ?? "").Take(100), SuggestUrl = e.SuggestUrl is { } s && SearchEngine.IsValidTemplate(s) ? s : null }).ToList(),
            PinnedSites = data.Pinned.Where(p => IsWeb(p.Url)).Take(MaxPinned).ToList(),
            History = data.HistoryEntries.Where(h => IsWeb(h.Url))
                .Select(h => h with { Title = (h.Title ?? "").Take(MaxText), Url = h.Url.Take(MaxUrl) }).ToList(),
        };
    }

    private static bool IsWeb(string? url) =>
        url != null && (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// AES-256-GCM with a 128-bit tag at the end, as javax.crypto writes it. BouncyCastle streams,
    /// so a 1 GB backup never has to fit in memory; decryption throws at the end if the tag is wrong.
    /// </summary>
    private static IBufferedCipher Cipher(string password, byte[] salt, byte[] iv, bool encrypt)
    {
        // .NET's PBKDF2 takes the password as UTF-8, as Java's PBKDF2WithHmacSHA256 does.
        var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, 32);
        try
        {
            var cipher = CipherUtilities.GetCipher("AES/GCM/NoPadding");
            cipher.Init(encrypt, new AeadParameters(new KeyParameter(key), 128, iv));
            return cipher;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static void Pump(Stream input, Stream output, IBufferedCipher cipher, long limit)
    {
        var buffer = new byte[32_768];
        long total = 0;
        int n;
        while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            var result = cipher.ProcessBytes(buffer, 0, n);
            if (result is { Length: > 0 })
            {
                total += result.Length;
                if (total > limit) throw new BackupException("This backup is larger than BrowsePocket can restore.");
                output.Write(result);
            }
        }
        var final = cipher.DoFinal();
        if (final.Length > 0) output.Write(final);
    }

    private static void CopyBounded(Stream input, Stream output, long limit)
    {
        var buffer = new byte[32_768];
        long total = 0;
        int n;
        while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += n;
            if (total > limit) throw new BackupException("This backup is larger than BrowsePocket can restore.");
            output.Write(buffer, 0, n);
        }
    }

    private static int ReadUpTo(Stream input, byte[] buffer)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var n = input.Read(buffer, read, buffer.Length - read);
            if (n <= 0) break;
            read += n;
        }
        return read;
    }

    private static byte[] ReadExactly(Stream input, int length)
    {
        var bytes = new byte[length];
        if (ReadUpTo(input, bytes) != length) throw new BackupException("This backup file is incomplete.");
        return bytes;
    }
}
