using BrowsePocket.Browser;
using BrowsePocket.Data;
using Xunit;

namespace BrowsePocket.Core.Tests;

public class ZoomTests
{
    [Theory]
    [InlineData(100, 1, 110)]
    [InlineData(110, 1, 125)]
    [InlineData(100, -1, 90)]
    [InlineData(25, -1, 25)]
    [InlineData(500, 1, 500)]
    [InlineData(137, 1, 150)]  // a value between steps (from a backup) moves to the next step
    [InlineData(137, -1, 125)]
    [InlineData(175, 0, 100)]
    public void StepsLikeChromium(int current, int direction, int expected) => Assert.Equal(expected, Zoom.Step(current, direction));

    [Fact]
    public void ClampsStoredValues()
    {
        Assert.Equal(25, Zoom.Clamp(-5));
        Assert.Equal(500, Zoom.Clamp(9_999));
        Assert.Equal(110, Zoom.Clamp(110));
    }
}

public class LaunchActionTests
{
    [Theory]
    [InlineData("--new-tab", LaunchAction.NewTab)]
    [InlineData("--private-window", LaunchAction.PrivateWindow)]
    [InlineData("--new-window", LaunchAction.NewWindow)]
    [InlineData("--NEW-TAB", LaunchAction.NewTab)]
    [InlineData("https://example.com", LaunchAction.None)]
    public void ReadsTheJumpListArguments(string arg, LaunchAction expected) => Assert.Equal(expected, LaunchActions.FromCommandLine([arg]));

    [Fact]
    public void ALinkAndAnActionCanComeTogether()
    {
        Assert.Equal(LaunchAction.PrivateWindow, LaunchActions.FromCommandLine(["--private-window", "https://example.com"]));
        Assert.Equal("https://example.com/", DefaultBrowser.FromCommandLine(["--private-window", "https://example.com/"]));
    }
}

public class PinLockTests
{
    // Few iterations: the tests check the logic, not the cost of the hash.
    private static PinLockFile Make(string pin) => PinLock.Create(pin, iterations: 1_000);

    [Fact]
    public void AcceptsTheRightPinAndRefusesAWrongOne()
    {
        var file = Make("2468");
        Assert.Equal(PinResult.Wrong, PinLock.Verify(file, "1111", 0).Result);
        Assert.Equal(PinResult.Ok, PinLock.Verify(file, "2468", 0).Result);
    }

    [Fact]
    public void TheHashIsSaltedAndNotThePin()
    {
        var a = Make("2468");
        var b = Make("2468");
        Assert.NotEqual(a.Hash, b.Hash);
        Assert.DoesNotContain("2468", a.Hash + a.Salt);
    }

    [Fact]
    public void LocksOutAfterFiveMissesAndDoublesTheWait()
    {
        var file = Make("2468");
        for (var i = 1; i < PinLock.FreeTries; i++) Assert.Equal(PinResult.Wrong, PinLock.Verify(file, "0000", 0).Result);
        var fifth = PinLock.Verify(file, "0000", 1_000);
        Assert.Equal(PinResult.LockedOut, fifth.Result);
        Assert.Equal(30_000, fifth.WaitMs);
        // Even the right PIN is refused while waiting.
        Assert.Equal(PinResult.LockedOut, PinLock.Verify(file, "2468", 10_000).Result);
        // After the wait, one more miss doubles it.
        var sixth = PinLock.Verify(file, "0000", 40_000);
        Assert.Equal(60_000, sixth.WaitMs);
        Assert.Equal(PinResult.Ok, PinLock.Verify(file, "2468", 40_000 + 61_000).Result);
        Assert.Equal(0, file.Failures);
    }

    [Fact]
    public void TheWaitStopsAtFifteenMinutes()
    {
        var file = Make("2468");
        long now = 0;
        PinCheck last = default;
        for (var i = 0; i < 30; i++)
        {
            last = PinLock.Verify(file, "0000", now);
            now += last.WaitMs + 1;
        }
        Assert.Equal(15 * 60_000, last.WaitMs);
    }

    [Theory]
    [InlineData("1234", true)]
    [InlineData("123", false)]
    [InlineData("", false)]
    public void ChecksTheFormat(string pin, bool valid) => Assert.Equal(valid, PinLock.IsValidFormat(pin));
}

public class WindowsPreferenceTests
{
    [Fact]
    public void TheBookmarksBarSettingTravelsInABackupWithAWinPrefix()
    {
        var exported = BrowserData.ExportPreferences(new Settings { BookmarksBar = "ALWAYS" });
        Assert.Equal("ALWAYS", exported["win.bookmarksBar"].Value);
        var imported = BrowserData.ImportPreferences(new Settings(), exported);
        Assert.Equal("ALWAYS", imported.BookmarksBar);
    }

    [Fact]
    public void AnUnknownBarValueIsIgnored()
    {
        var values = new Dictionary<string, PreferenceValue> { ["win.bookmarksBar"] = new("string", "SOMETIMES") };
        Assert.Equal("NEWTAB", BrowserData.ImportPreferences(new Settings(), values).BookmarksBar);
    }

    [Fact]
    public void LockSettingsAreNeverExported()
    {
        var exported = BrowserData.ExportPreferences(new Settings { AppLock = true });
        Assert.DoesNotContain(exported.Keys, k => k.Contains("applock", StringComparison.OrdinalIgnoreCase) || k.Contains("lockMethod", StringComparison.OrdinalIgnoreCase)
            || k.Contains("lockOn", StringComparison.OrdinalIgnoreCase));
    }
}

public class QrCodeTests
{
    [Fact]
    public void MakesASquareCodeWithAQuietZoneAndFinderPatterns()
    {
        var m = QrCode.Matrix("https://example.com/page?x=1");
        var size = m.GetLength(0);
        Assert.Equal(size, m.GetLength(1));
        Assert.InRange(size, 21 + 8, 29 + 8 + 8); // a short address fits versions 1 to 4 (21 to 33 modules) plus the quiet zone
        // Quiet zone: the first four rows and columns are light.
        for (var i = 0; i < 4; i++)
            for (var j = 0; j < size; j++)
                Assert.False(m[i, j] || m[j, i]);
        // Top-left finder pattern: a dark 7x7 ring around a dark 3x3 centre.
        Assert.True(m[4, 4] && m[4, 10] && m[10, 4] && m[7, 7]);
        Assert.False(m[5, 5]);
    }

    [Fact]
    public void RefusesAnEmptyOrHugeAddress()
    {
        Assert.Throws<ArgumentException>(() => QrCode.Matrix(""));
        Assert.Throws<ArgumentException>(() => QrCode.Matrix(new string('a', QrCode.MaxLength + 1)));
    }
}

public sealed class OfflineCopyTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bp-offline-" + Guid.NewGuid().ToString("N"));
    private readonly BrowserData _data;

    public OfflineCopyTests() => _data = new BrowserData(Path.Combine(_dir, "browsepocket.db"), Path.Combine(_dir, "archives"));

    public void Dispose()
    {
        _data.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [Fact]
    public void SavesACopyUnderAUuidNameAndDeletesItWithTheItem()
    {
        _data.ReadingList.Add("https://example.com/a", "A");
        var id = _data.ReadingList.ByUrl("https://example.com/a")!.Id;
        Assert.True(_data.SaveArchive(id, "MIME-Version: 1.0\r\n\r\nhello"));
        var item = _data.ReadingList.ById(id)!;
        Assert.EndsWith(".mht", item.ArchiveFile);
        Assert.True(Guid.TryParse(Path.GetFileNameWithoutExtension(item.ArchiveFile), out _));
        var path = _data.ArchivePath(item.ArchiveFile!);
        Assert.Equal("MIME-Version: 1.0\r\n\r\nhello", File.ReadAllText(path));
        _data.DeleteReadingItem(id);
        Assert.False(File.Exists(path));
        Assert.Null(_data.ReadingList.ById(id));
    }

    [Fact]
    public void ReplacingACopyRemovesTheOldFile()
    {
        _data.ReadingList.Add("https://example.com/b", "B");
        var id = _data.ReadingList.ByUrl("https://example.com/b")!.Id;
        _data.SaveArchive(id, "one");
        var first = _data.ArchivePath(_data.ReadingList.ById(id)!.ArchiveFile!);
        _data.SaveArchive(id, "two");
        Assert.False(File.Exists(first));
        Assert.Equal("two", File.ReadAllText(_data.ArchivePath(_data.ReadingList.ById(id)!.ArchiveFile!)));
    }

    [Fact]
    public void RefusesEmptyOrHugeCopiesAndUnknownItems()
    {
        _data.ReadingList.Add("https://example.com/c", "C");
        var id = _data.ReadingList.ByUrl("https://example.com/c")!.Id;
        Assert.False(_data.SaveArchive(id, ""));
        Assert.False(_data.SaveArchive(id, new string('x', BrowserData.MaxArchiveChars + 1)));
        Assert.False(_data.SaveArchive(9_999, "data"));
    }

    [Fact]
    public void ANameFromABackupCannotPointOutsideTheArchiveFolder()
    {
        var path = _data.ArchivePath(@"..\..\secret.txt");
        Assert.Equal(Path.GetFullPath(Path.Combine(_dir, "archives", "secret.txt")), Path.GetFullPath(path));
    }
}
