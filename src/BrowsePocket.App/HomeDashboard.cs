using BrowsePocket.Blocking;
using BrowsePocket.Ui;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace BrowsePocket.App;

/// <summary>
/// The new-tab page's privacy dashboard (blocked ads and trackers, who and where, the protections in force), the
/// theme's backdrop behind the page, and the accent-coloured tab strip and toolbar (Settings › Themes, Appearance).
/// </summary>
public sealed partial class BrowserWindow
{
    private static readonly int[] PeriodDays = [7, 30, 90];

    // ---- Privacy dashboard -------------------------------------------------------------------------

    /// <summary>Draws the dashboard from the counts on this PC. Private windows don't show it: they never count.</summary>
    private bool ShowsPrivacy => !IsPrivate && Engine.Settings.ShowPrivacyDashboard;

    private void RenderPrivacy()
    {
        var s = Engine.Settings;
        PrivacyCard.Visibility = ShowsPrivacy ? Visibility.Visible : Visibility.Collapsed;
        if (!ShowsPrivacy) return;

        var today = DateOnly.FromDateTime(DateTime.Now);
        var days = PeriodDays[Math.Clamp(PrivacyPeriod.SelectedIndex, 0, PeriodDays.Length - 1)];
        var summary = Engine.Stats.Summarize(today, days);
        PrivacyBlocked.Text = summary.Blocked.ToString("N0");
        PrivacySaved.Text = Size(summary.BytesSaved);
        RenderWeek(summary, today);
        const int top = 3;
        RenderTop(PrivacyTrackers, summary.TopTrackers.Take(top).ToList(), "No trackers blocked in this period yet.");
        RenderTop(PrivacySites, summary.TopSites.Take(top).ToList(), "No sites with trackers in this period yet.");
        RenderProtections(s);

        // One short line; the details are in its tooltip.
        PrivacyFoot.Text = !s.KeepPrivacyStats ? "Counting is off (Settings › Privacy and security)."
            : !s.Blocking ? "Blocking is off, so nothing is counted."
            : summary.CountingSince is { } since ? $"{summary.AllTime:N0} blocked since {since:d MMM yyyy}. Counted on this PC only."
            : "Counted on this PC only.";
        ToolTipService.SetToolTip(PrivacyFoot,
            $"Data not downloaded is an estimate of {PrivacyStats.EstimatedBytesPerRequest / 1024} KB for each blocked request. "
            + "The counts stay on this PC and never include private windows. Clearing history removes the site and tracker names; the totals stay.");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(PrivacyCard,
            $"Privacy: {summary.Blocked:N0} ads and trackers blocked in the last {days} days");
    }

    private static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.#} MB",
        >= 1L << 10 => $"{bytes / 1024} KB",
        _ => "0 KB",
    };

    /// <summary>The last seven days as thin bars on one baseline: one series in the accent, a tooltip with each day's number.</summary>
    private void RenderWeek(PrivacySummary summary, DateOnly today)
    {
        PrivacyWeek.Children.Clear();
        PrivacyWeek.ColumnDefinitions.Clear();
        PrivacyWeekDays.Children.Clear();
        PrivacyWeekDays.ColumnDefinitions.Clear();
        var max = Math.Max(1, summary.LastSevenDays.Max());
        var height = PrivacyWeek.Height;
        for (var i = 0; i < 7; i++)
        {
            PrivacyWeek.ColumnDefinitions.Add(new ColumnDefinition());
            PrivacyWeekDays.ColumnDefinitions.Add(new ColumnDefinition());
            var day = today.AddDays(i - 6);
            var count = summary.LastSevenDays[i];
            // A day with any blocks gets at least a visible stub; an empty day is just the baseline.
            var barHeight = count == 0 ? 0 : Math.Max(4, height * count / max);
            var slot = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
            slot.Children.Add(new Border { Height = 1, VerticalAlignment = VerticalAlignment.Bottom, Background = ThemeBrush("PocketOutline") });
            if (barHeight > 0)
            {
                slot.Children.Add(new Border
                {
                    Height = barHeight, Width = 12, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center,
                    CornerRadius = new CornerRadius(4, 4, 0, 0), Background = ThemeBrush("PocketPrimary"),
                });
            }
            var label = $"{day:dddd d MMMM}: {count:N0} blocked";
            ToolTipService.SetToolTip(slot, label);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(slot, label);
            Grid.SetColumn(slot, i);
            PrivacyWeek.Children.Add(slot);
            var name = new TextBlock
            {
                Text = day.ToString("ddd")[..Math.Min(3, day.ToString("ddd").Length)], FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center,
                Foreground = ThemeBrush("PocketMuted"), FontWeight = i == 6 ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
            };
            Grid.SetColumn(name, i);
            PrivacyWeekDays.Children.Add(name);
        }
    }

    /// <summary>Up to five names with their count, each over a thin bar showing its share of the first.</summary>
    private void RenderTop(StackPanel list, IReadOnlyList<KeyValuePair<string, int>> top, string empty)
    {
        list.Children.Clear();
        if (top.Count == 0)
        {
            list.Children.Add(new TextBlock { Text = empty, FontSize = 12, Foreground = ThemeBrush("PocketMuted"), TextWrapping = TextWrapping.Wrap });
            return;
        }
        var first = Math.Max(1, top[0].Value);
        foreach (var (name, count) in top)
        {
            var row = new Grid { RowSpacing = 3 };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            row.Children.Add(new TextBlock { Text = name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis });
            var number = new TextBlock { Text = count.ToString("N0"), FontSize = 13, Foreground = ThemeBrush("PocketMuted"), Margin = new Thickness(8, 0, 0, 0) };
            Grid.SetColumn(number, 1);
            row.Children.Add(number);
            var track = new Grid { Height = 4, CornerRadius = new CornerRadius(2), Background = ThemeBrush("PocketContainer") };
            track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(count, GridUnitType.Star) });
            track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(first - count, GridUnitType.Star) });
            track.Children.Add(new Border { CornerRadius = new CornerRadius(2), Background = ThemeBrush("PocketPrimary") });
            Grid.SetRow(track, 1);
            Grid.SetColumnSpan(track, 2);
            row.Children.Add(track);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, $"{name}: {count:N0}");
            list.Children.Add(row);
        }
    }

    /// <summary>The protections as one line: how many are on, and the names of any that are off.</summary>
    private void RenderProtections(BrowsePocket.Data.Settings s)
    {
        var all = new (string Name, bool On)[]
        {
            ("Ad and tracker blocking", s.Blocking),
            ("Third-party cookie blocking", s.Block3pCookies),
            ("Cookie-banner hiding", s.HideCookieBanners),
            ("Tracking-parameter stripping", s.StripTrackingParams),
            ("HTTPS-only", s.HttpsOnly),
            ("Do-not-sell (GPC)", s.Gpc),
            ("SmartScreen", s.SafeBrowsing),
            ("Look-alike warnings", s.LookalikeWarnings),
        };
        var off = all.Where(p => !p.On).Select(p => p.Name).ToList();
        var on = all.Length - off.Count;
        var text = off.Count switch
        {
            0 => $"All {all.Length} protections are on",
            1 => $"{on} of {all.Length} protections on · {off[0]} is off",
            _ => $"{on} of {all.Length} protections on · off: {string.Join(", ", off)}",
        };
        PrivacyProtectionText.Text = text;
        // An icon and words together, never colour alone: a tick when all are on, an alert otherwise.
        PrivacyProtectionIcon.Glyph = off.Count == 0 ? "\uE73E" : "\uE7BA";
        ToolTipService.SetToolTip(PrivacyProtectionSummary, string.Join("\n", all.Select(p => $"{p.Name}: {(p.On ? "on" : "off")}")));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(PrivacyProtectionSummary, text + ". Opens privacy settings.");
    }

    private void OnPrivacyPeriodChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PrivacyCard != null && PrivacyCard.Visibility == Visibility.Visible) RenderPrivacy();
    }

    private void OnPrivacySettings(object sender, RoutedEventArgs e) => OpenPrivacySettings();

    public void OpenPrivacySettings()
    {
        OpenInternal(InternalPage.Settings);
        SettingsView.Reveal("Privacy and security");
    }

    // ---- Layout: weather and privacy side by side ------------------------------------------------

    /// <summary>The page width from which weather and privacy share a row; below it they stack.</summary>
    private const double SideBySideWidth = 720;

    /// <summary>The weather card is beside the privacy card: it lists the coming days down the card.</summary>
    private bool _weatherTall;

    /// <summary>The privacy card is narrow (beside the weather, or on a narrow page): numbers over the chart, lists stacked.</summary>
    private bool _privacyCompact;

    /// <summary>
    /// Puts the weather and the privacy cards side by side when both show and the page is wide enough, otherwise one
    /// above the other at full width; then arranges each card for the room it has. True when the privacy card changed
    /// between its wide and compact layout (it then needs drawing again).
    /// </summary>
    private bool LayoutHomeWidgets()
    {
        var width = NewTabColumn.Width;
        var weather = WeatherCard.Visibility == Visibility.Visible;
        var privacy = PrivacyCard.Visibility == Visibility.Visible;
        var side = weather && privacy && width >= SideBySideWidth;

        WidgetRow.Visibility = weather || privacy ? Visibility.Visible : Visibility.Collapsed;
        WidgetRow.ColumnDefinitions[1].Width = side ? new GridLength(1.25, GridUnitType.Star) : new GridLength(0);
        WidgetRow.ColumnSpacing = side ? 16 : 0;
        WidgetRow.RowSpacing = weather && privacy && !side ? 16 : 0;
        Place(WeatherCard, row: 0, column: 0, span: side ? 1 : 2);
        // The privacy card is the taller one: the weather keeps its own height rather than stretching into an empty block.
        WeatherCard.VerticalAlignment = VerticalAlignment.Top;
        Place(PrivacyCard, row: side || !weather ? 0 : 1, column: side ? 1 : 0, span: side ? 1 : 2);

        // Weather: beside privacy, or on a page too narrow for a row of days, the coming days are a list under "now";
        // otherwise a row to its right.
        var tall = side || width < SideBySideWidth;
        Place(WeatherDays, row: tall ? 1 : 0, column: tall ? 0 : 1, span: tall ? 2 : 1);
        WeatherDays.HorizontalAlignment = tall ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
        WeatherDays.Margin = tall ? new Thickness(0, 8, 0, 0) : new Thickness(0);
        if (tall != _weatherTall)
        {
            _weatherTall = tall;
            if (weather) RenderWeather(Engine.Settings, Engine.Feeds);
        }

        var compact = side || width < 600;
        var changed = compact != _privacyCompact;
        _privacyCompact = compact;
        // Numbers: two side by side with the week under them, or all three in a row.
        PrivacyNumbers.ColumnDefinitions[2].Width = compact ? new GridLength(0) : new GridLength(1.3, GridUnitType.Star);
        PrivacyNumbers.ColumnSpacing = 20;
        Place(PrivacyWeekPanel, row: compact ? 1 : 0, column: compact ? 0 : 2, span: compact ? 2 : 1);
        // Lists: one above the other, or side by side.
        PrivacyLists.ColumnDefinitions[1].Width = compact ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        PrivacyLists.ColumnSpacing = compact ? 0 : 20;
        Place(PrivacySitesPanel, row: 0, column: 1, span: 1);
        // Short card: when narrow, only the trackers list; the sites list returns when there's room beside it.
        PrivacySitesPanel.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        return changed;
    }

    private static void Place(FrameworkElement element, int row, int column, int span)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        Grid.SetColumnSpan(element, span);
    }

    // ---- Theme backdrop and tinted chrome ----------------------------------------------------------

    private string? _backdropSignature;

    /// <summary>Paints behind the new-tab page: the chosen picture under a veil, else the theme's gradient, else nothing.</summary>
    private void RenderBackdrop()
    {
        var s = Engine.Settings;
        var dark = IsDark;
        var picture = !IsPrivate && s.HomeBackgroundImage.Length > 0 && File.Exists(s.HomeBackgroundImage) ? s.HomeBackgroundImage : null;
        var gradient = IsPrivate ? null : Themes.Gradient(s.ThemePreset, dark);
        var signature = $"{picture}|{s.ThemePreset}|{dark}|{IsPrivate}";
        if (signature == _backdropSignature) return;
        _backdropSignature = signature;

        if (picture != null)
        {
            HomeBackdropImage.Source = new BitmapImage(new Uri(picture));
            HomeBackdropImage.Visibility = Visibility.Visible;
            HomeBackdropVeil.Visibility = Visibility.Visible;
            HomeBackdrop.Background = null;
        }
        else
        {
            HomeBackdropImage.Source = null;
            HomeBackdropImage.Visibility = Visibility.Collapsed;
            HomeBackdropVeil.Visibility = Visibility.Collapsed;
            HomeBackdrop.Background = gradient == null ? null : Gradient(gradient);
        }
    }

    private static LinearGradientBrush Gradient(Rgb[] colours)
    {
        var brush = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 1) };
        for (var i = 0; i < colours.Length; i++)
        {
            brush.GradientStops.Add(new GradientStop
            {
                Color = Windows.UI.Color.FromArgb(255, colours[i].R, colours[i].G, colours[i].B),
                Offset = colours.Length == 1 ? 0 : (double)i / (colours.Length - 1),
            });
        }
        return brush;
    }

    /// <summary>The tab strip and toolbar in the accent's container colour, or the plain surfaces.</summary>
    private bool _chromeTouched;

    private void ApplyChromeLook()
    {
        var tinted = Engine.Settings.TintedChrome && !IsPrivate;
        // Until tinting is first used, the markup's theme brushes stay in charge (they follow theme changes by themselves).
        if (!tinted && !_chromeTouched) return;
        _chromeTouched = true;
        ToolbarHost.Background = ThemeBrush(tinted ? "PocketContainer" : "PocketSurface");
        BarHost.Background = ThemeBrush(tinted ? "PocketContainer" : "PocketSurface");
        Tabs.Background = tinted ? ThemeBrush("PocketContainer") : null;
    }
}
