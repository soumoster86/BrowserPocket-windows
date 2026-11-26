using BrowsePocket.Browser;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace BrowsePocket.App;

/// <summary>Read aloud (FR-23): the menu item, Ctrl+Shift+U, and a small bar of controls over the page while it reads.</summary>
public sealed partial class BrowserWindow
{
    private static readonly double[] Speeds = [0.75, 1.0, 1.25, 1.5, 2.0];

    private BrowserTab? _readingTab;
    private string _readingUrl = "";
    private bool _readAloudSubscribed;

    private void EnsureReadAloudHooks()
    {
        if (_readAloudSubscribed) return;
        _readAloudSubscribed = true;
        ReadAloud.Instance.Changed += OnReadAloudChanged;
        Closed += (_, _) =>
        {
            ReadAloud.Instance.Changed -= OnReadAloudChanged;
            if (ReferenceEquals(ReadAloud.Instance.Owner, this)) ReadAloud.Instance.Stop();
        };
    }

    private bool ReadingHere => ReadAloud.Instance is { Active: true } reading && ReferenceEquals(reading.Owner, this);

    private async void OnReadAloud(object sender, RoutedEventArgs e) => await ToggleReadAloudAsync();

    public async Task ToggleReadAloudAsync()
    {
        EnsureReadAloudHooks();
        if (LockService.Locked) return;
        if (ReadingHere)
        {
            ReadAloud.Instance.Stop();
            return;
        }
        if (_current is not { Page: InternalPage.None } tab || !Urls.IsWeb(tab.Url))
        {
            ShowNote("Open a web page to read it aloud.");
            return;
        }
        if (ReadAloud.Voices.Count == 0)
        {
            ShowNote("Windows has no voices installed. Add one in Settings › Time & language › Speech.");
            return;
        }
        var spoken = await tab.GetSpokenPageAsync();
        if (spoken == null || spoken.Pieces.Count == 0)
        {
            ShowNote("There's nothing here to read aloud.");
            return;
        }
        _readingTab = tab;
        _readingUrl = tab.Url;
        ReadAloud.Instance.Start(this, spoken.Pieces, spoken.Language);
        var where = spoken.Source switch { "selection" => "the selected text", "article" => "the article", _ => "the page" };
        ShowNote(spoken.Truncated ? $"Reading {where} aloud, up to the first part: it's very long." : $"Reading {where} aloud");
    }

    /// <summary>A sample for the voice and speed chosen in Settings.</summary>
    public void SpeakSample()
    {
        EnsureReadAloudHooks();
        if (ReadAloud.Voices.Count == 0)
        {
            ShowNote("Windows has no voices installed. Add one in Settings › Time & language › Speech.");
            return;
        }
        _readingTab = null;
        ReadAloud.Instance.Start(this, ["This is how BrowsePocket reads a page aloud, with the voice and speed you chose."], null);
    }

    /// <summary>Reading stops when the page it was reading is left, closed, or the app is locked.</summary>
    private void StopReadingFor(BrowserTab tab)
    {
        if (_readingTab == tab && ReadingHere) ReadAloud.Instance.Stop();
    }

    private void CheckReadingPage(BrowserTab tab)
    {
        if (_readingTab == tab && ReadingHere && tab.Url != _readingUrl) ReadAloud.Instance.Stop();
    }

    private void OnReadAloudChanged()
    {
        var reading = ReadAloud.Instance;
        var ownsReading = ReferenceEquals(reading.Owner, this);
        var here = ownsReading && (reading.Active || reading.Problem != null);
        ReadAloudMenuItem.Text = reading.Active && ownsReading ? "Stop reading aloud" : "Read aloud";
        ReadAloudBar.Visibility = here ? Visibility.Visible : Visibility.Collapsed;
        if (!here) return;
        ReadAloudStatus.Text = reading.Problem ?? $"Reading aloud · {reading.Index + 1} of {reading.Count}";
        ReadAloudPauseIcon.Glyph = reading.Paused ? "" : "";
        ToolTipService.SetToolTip(ReadAloudPause, reading.Paused ? "Resume" : "Pause");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ReadAloudPause, reading.Paused ? "Resume reading" : "Pause reading");
        var rate = Engine.Settings.ReadAloudRate;
        var nearest = Array.IndexOf(Speeds, Speeds.OrderBy(s => Math.Abs(s - rate)).First());
        _changingSpeed = true;
        ReadAloudSpeed.SelectedIndex = nearest;
        _changingSpeed = false;
        ReadAloudPause.IsEnabled = reading.Active;
        ReadAloudPrevious.IsEnabled = ReadAloudNext.IsEnabled = reading.Active;
    }

    private bool _changingSpeed;

    private void OnReadAloudPause(object sender, RoutedEventArgs e) => ReadAloud.Instance.TogglePause();
    private void OnReadAloudNext(object sender, RoutedEventArgs e) => ReadAloud.Instance.Skip(1);
    private void OnReadAloudPrevious(object sender, RoutedEventArgs e) => ReadAloud.Instance.Skip(-1);
    private void OnReadAloudStop(object sender, RoutedEventArgs e) => ReadAloud.Instance.Stop();

    private void OnReadAloudSpeed(object sender, SelectionChangedEventArgs e)
    {
        if (_changingSpeed || ReadAloudSpeed.SelectedIndex < 0) return;
        var rate = Speeds[ReadAloudSpeed.SelectedIndex];
        Engine.UpdateSettings(s => s with { ReadAloudRate = rate });
    }
}
