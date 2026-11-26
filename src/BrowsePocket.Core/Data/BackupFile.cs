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

    private const int InMemoryReadLimit = 32 * 1024 * 1024;

    /// <summary>
    /// Writes a backup to <paramref name="output"/>. <paramref name="archiveFile"/> maps a reading
    /// item's archive name to the file on disk, or null when it is missing. An empty password
    /// writes a plain ZIP. Streams directly without writing plaintext temporary files to disk.
    /// </summary>
    public static void Write(Stream output, BackupData data, bool includeHistory, bool includeArchives, string password,
        Func<string, string?>? archiveFile = null, long? createdAt = null)
    {
        if (password.Length > 0 && password.Length < MinPassword)
            throw new BackupException($"Use at least {MinPassword} characters for the backup password.");
        if (!includeHistory) data = data with { History = [] };
        var manifest = new BackupManifest(BackupManifest.AppName, BackupManifest.CurrentSchema,
            createdAt ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), includeHistory, includeArchives, Platform);

        Stream targetStream = output;
        CipherWriteStream? encryptedStream = null;
        try
        {
            if (password.Length > 0)
            {
                var salt = RandomNumberGenerator.GetBytes(16);
                var iv = RandomNumberGenerator.GetBytes(12);
                output.Write(Encoding.ASCII.GetBytes(Magic));
                output.Write(salt);
                output.Write(iv);
                encryptedStream = new CipherWriteStream(output, Cipher(password, salt, iv, encrypt: true));
                targetStream = encryptedStream;
            }

            using (var zip = new ZipArchive(targetStream, ZipArchiveMode.Create, leaveOpen: true))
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

            encryptedStream?.Finish();
        }
        finally
        {
            encryptedStream?.Dispose();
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
    /// Decrypted bytes stay in memory (or an ephemeral-key encrypted spill file if huge), never as plaintext in %TEMP%.
    /// </summary>
    public static ReadBackup Read(Stream input, string password, string stagingDirectory) =>
        Read(input, password, stagingDirectory, InMemoryReadLimit);

    internal static ReadBackup Read(Stream input, string password, string stagingDirectory, int inMemoryLimit)
    {
        using var plain = new ProtectedTempStream(inMemoryLimit);
        var staged = new Dictionary<string, string>();
        var ok = false;
        try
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

            plain.Position = 0;
            ZipArchive zip;
            try
            {
                zip = new ZipArchive(plain, ZipArchiveMode.Read, leaveOpen: true);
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

    /// <summary>Streams ciphertext directly into an output stream without buffering plaintext on disk.</summary>
    private sealed class CipherWriteStream(Stream inner, IBufferedCipher cipher) : Stream
    {
        private bool _finished;

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (count == 0) return;
            var result = cipher.ProcessBytes(buffer, offset, count);
            if (result is { Length: > 0 }) inner.Write(result, 0, result.Length);
        }

        public void Finish()
        {
            if (_finished) return;
            _finished = true;
            var final = cipher.DoFinal();
            if (final.Length > 0) inner.Write(final, 0, final.Length);
            inner.Flush();
        }
    }

    /// <summary>
    /// Seekable plaintext buffer kept in RAM up to <paramref name="memoryLimit"/> bytes; larger backups spill
    /// into a DeleteOnClose file encrypted with an ephemeral 256-bit AES-CTR key kept only in memory.
    /// </summary>
    private sealed class ProtectedTempStream(int memoryLimit) : Stream
    {
        private MemoryStream? _memory = new();
        private FileStream? _disk;
        private Aes? _aes;
        private ICryptoTransform? _ecb;
        private byte[]? _nonce;
        private long _position;

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => true;
        public override long Length => _disk?.Length ?? _memory!.Length;

        public override long Position
        {
            get => _position;
            set => Seek(value, SeekOrigin.Begin);
        }

        public override void Flush() => _disk?.Flush();

        public override long Seek(long offset, SeekOrigin origin)
        {
            var next = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                SeekOrigin.End => Length + offset,
                _ => throw new ArgumentOutOfRangeException(nameof(origin)),
            };
            if (next < 0) throw new IOException("Seek before beginning.");
            _position = next;
            if (_disk != null) _disk.Position = next;
            else _memory!.Position = next;
            return _position;
        }

        public override void SetLength(long value)
        {
            if (_disk == null && value > memoryLimit) SpillToDisk();
            if (_disk != null) _disk.SetLength(value);
            else _memory!.SetLength(value);
            if (_position > value) _position = value;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_disk == null)
            {
                _memory!.Position = _position;
                var read = _memory.Read(buffer, offset, count);
                _position += read;
                return read;
            }
            _disk.Position = _position;
            var n = _disk.Read(buffer, offset, count);
            if (n > 0)
            {
                TransformCtr(buffer, offset, n, _position);
                _position += n;
            }
            return n;
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (count == 0) return;
            if (_disk == null && _position + count > memoryLimit) SpillToDisk();
            if (_disk == null)
            {
                _memory!.Position = _position;
                _memory.Write(buffer, offset, count);
                _position += count;
                return;
            }
            var copy = new byte[count];
            Buffer.BlockCopy(buffer, offset, copy, 0, count);
            TransformCtr(copy, 0, count, _position);
            _disk.Position = _position;
            _disk.Write(copy, 0, count);
            CryptographicOperations.ZeroMemory(copy);
            _position += count;
        }

        private void SpillToDisk()
        {
            var key = RandomNumberGenerator.GetBytes(32);
            _nonce = RandomNumberGenerator.GetBytes(12);
            _aes = Aes.Create();
            _aes.Key = key;
            _aes.Mode = CipherMode.ECB;
            _aes.Padding = PaddingMode.None;
            _ecb = _aes.CreateEncryptor();
            CryptographicOperations.ZeroMemory(key);

            var path = Path.Combine(Path.GetTempPath(), $"bp-{Guid.NewGuid():N}.tmp");
            _disk = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 32_768, FileOptions.DeleteOnClose);

            var existing = _memory!.GetBuffer();
            var len = (int)_memory.Length;
            if (len > 0)
            {
                var copy = new byte[len];
                Buffer.BlockCopy(existing, 0, copy, 0, len);
                TransformCtr(copy, 0, len, 0);
                _disk.Write(copy, 0, len);
                CryptographicOperations.ZeroMemory(copy);
            }
            CryptographicOperations.ZeroMemory(existing);
            _memory.Dispose();
            _memory = null;
            _disk.Position = _position;
        }

        private void TransformCtr(byte[] buffer, int offset, int count, long streamOffset)
        {
            var counter = new byte[16];
            var keystream = new byte[16];
            Buffer.BlockCopy(_nonce!, 0, counter, 0, 12);
            var blockIndex = streamOffset >> 4;
            var inBlock = (int)(streamOffset & 15);
            var processed = 0;
            while (processed < count)
            {
                var idx = (uint)blockIndex;
                counter[12] = (byte)(idx >> 24);
                counter[13] = (byte)(idx >> 16);
                counter[14] = (byte)(idx >> 8);
                counter[15] = (byte)idx;
                _ecb!.TransformBlock(counter, 0, 16, keystream, 0);
                var take = Math.Min(16 - inBlock, count - processed);
                for (var i = 0; i < take; i++) buffer[offset + processed + i] ^= keystream[inBlock + i];
                processed += take;
                blockIndex++;
                inBlock = 0;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_memory != null)
                {
                    CryptographicOperations.ZeroMemory(_memory.GetBuffer());
                    _memory.Dispose();
                    _memory = null;
                }
                _disk?.Dispose();
                _ecb?.Dispose();
                _aes?.Dispose();
                if (_nonce != null) CryptographicOperations.ZeroMemory(_nonce);
            }
            base.Dispose(disposing);
        }
    }
}
