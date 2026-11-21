using BrowsePocket.Data;
using BrowsePocket.Browser;
using BrowsePocket.Feeds;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace BrowsePocket.App;

/// <summary>The weather card and the headlines on the new-tab page (opt-in in Settings › New tab page; never in private windows).</summary>
public sealed partial class BrowserWindow
{
    private bool _feedsSubscribed;

    /// <summary>The date and a greeting for the time of day, refreshed each time the page shows.</summary>
    private void UpdateGreeting()
    {
        var now = DateTime.Now;
        HomeDate.Text = now.ToString("dddd, d MMMM", System.Globalization.CultureInfo.CurrentCulture);
        Greeting.Text = now.Hour switch
        {
            < 5 => "Good night",
            < 12 => "Good morning",
            < 18 => "Good afternoon",
            _ => "Good evening",
        };
    }

    /// <summary>Shows or hides the cards for the settings, draws what is known, and asks for anything out of date.</summary>
    private void RefreshFeedsView()
    {
        var s = Engine.Settings;
        var weather = !IsPrivate && s.ShowWeather && s.WeatherPlace != null;
        var news = !IsPrivate && s.ShowNews;
        if (!_feedsSubscribed)
        {
            _feedsSubscribed = true;
            Engine.Feeds.Changed += RenderFeeds;
            Closed += (_, _) => Engine.Feeds.Changed -= RenderFeeds;
        }
        RenderBackdrop();
        WeatherCard.Visibility = weather ? Visibility.Visible : Visibility.Collapsed;
        PrivacyCard.Visibility = ShowsPrivacy ? Visibility.Visible : Visibility.Collapsed;
        NewsSection.Visibility = news ? Visibility.Visible : Visibility.Collapsed;
        LayoutHomeWidgets();
        RenderPrivacy();
        if (!weather && !news) return;
        Engine.Feeds.LoadFromCache();
        RenderFeeds();
        _ = Engine.Feeds.RefreshAsync(force: false);
    }

    private void RenderFeeds()
    {
        var s = Engine.Settings;
        var feeds = Engine.Feeds;
        if (WeatherCard.Visibility == Visibility.Visible) RenderWeather(s, feeds);
        if (NewsSection.Visibility == Visibility.Visible) RenderNews(feeds);
    }

    private void RenderWeather(Settings s, NewTabFeeds feeds)
    {
        WeatherPlaceText.Text = s.WeatherPlace?.Label ?? "";
        if (feeds.Weather is not { } forecast)
        {
            WeatherSymbol.Text = "🌡️";
            WeatherTemp.Text = "";
            WeatherText.Text = feeds.WeatherProblem ?? (feeds.Loading ? "Loading the weather…" : "");
            WeatherDays.Children.Clear();
            WeatherNoteRun.Text = "";
            return;
        }
        var (text, symbol) = WeatherCodes.Describe(forecast.Now.Code, forecast.Now.IsDay);
        WeatherSymbol.Text = symbol;
        WeatherTemp.Text = $"{Math.Round(forecast.Now.Temperature)}{forecast.TemperatureUnit}";
        WeatherText.Text = $"{text} · feels like {Math.Round(forecast.Now.FeelsLike)}°";
        WeatherNoteRun.Text = (feeds.WeatherProblem != null ? feeds.WeatherProblem + " " : "") +
            $"Humidity {forecast.Now.Humidity}% · wind {Math.Round(forecast.Now.Wind)} {forecast.WindUnit}";
        WeatherDays.Children.Clear();
        if (_weatherTall)
        {
            // Beside the privacy card the weather has height to spare: the coming days as a list, with their conditions.
            WeatherDays.Orientation = Orientation.Vertical;
            WeatherDays.Spacing = 2;
            foreach (var day in forecast.Days.Skip(1).Take(6))
            {
                var (dayText, daySymbol) = WeatherCodes.Describe(day.Code);
                var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(0, 5, 0, 5) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var onContainer = ThemeBrush("PocketOnContainer");
                row.Children.Add(new TextBlock { Text = day.Date.ToString("ddd"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = onContainer, VerticalAlignment = VerticalAlignment.Center });
                var icon = new TextBlock { Text = daySymbol, FontSize = 20, FontFamily = new FontFamily("Segoe UI Emoji"), VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(icon, 1);
                row.Children.Add(icon);
                var words = new TextBlock { Text = dayText, Foreground = onContainer, Opacity = 0.85, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(words, 2);
                row.Children.Add(words);
                var temps = new TextBlock { Text = $"{Math.Round(day.High)}° / {Math.Round(day.Low)}°", Foreground = onContainer, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(temps, 3);
                row.Children.Add(temps);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, $"{day.Date:dddd}: {dayText}, high {Math.Round(day.High)}, low {Math.Round(day.Low)}");
                WeatherDays.Children.Add(row);
            }
            return;
        }
        WeatherDays.Orientation = Orientation.Horizontal;
        WeatherDays.Spacing = 4;
        foreach (var day in forecast.Days.Skip(1).Take(4))
        {
            var column = new StackPanel { Spacing = 2, MinWidth = 54, HorizontalAlignment = HorizontalAlignment.Center };
            column.Children.Add(new TextBlock { Text = day.Date.ToString("ddd"), FontSize = 12, Opacity = 0.75, HorizontalAlignment = HorizontalAlignment.Center });
            column.Children.Add(new TextBlock { Text = WeatherCodes.Describe(day.Code).Symbol, FontSize = 22, HorizontalAlignment = HorizontalAlignment.Center });
            column.Children.Add(new TextBlock { Text = $"{Math.Round(day.High)}° {Math.Round(day.Low)}°", FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center });
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(column, $"{day.Date:dddd}: {WeatherCodes.Describe(day.Code).Text}, high {Math.Round(day.High)}, low {Math.Round(day.Low)}");
            WeatherDays.Children.Add(column);
        }
    }

    private int _newsColumns;

    private static int NewsColumnsFor(double width) => width >= 640 ? 2 : 1;

    /// <summary>Headline cards in a grid: one or two columns by width, the first story featured across the top.</summary>
    private void RenderNews(NewTabFeeds feeds)
    {
        var columns = _newsColumns = NewsColumnsFor(NewTabColumn.Width);
        NewsList.Children.Clear();
        NewsList.ColumnDefinitions.Clear();
        NewsList.RowDefinitions.Clear();
        for (var c = 0; c < columns; c++) NewsList.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var now = DateTimeOffset.UtcNow;
        var index = 0;
        foreach (var item in feeds.News)
        {
            var featured = index == 0;
            var title = new TextBlock
            {
                Text = item.Title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, MaxLines = featured ? 4 : 3,
                TextTrimming = TextTrimming.CharacterEllipsis, FontSize = featured ? 22 : 15,
            };
            var ago = NewsMerge.Ago(item.Published, now);
            var source = new TextBlock { Text = item.Source.ToUpperInvariant(), FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, CharacterSpacing = 60, Foreground = ThemeBrush("PocketPrimary"), TextTrimming = TextTrimming.CharacterEllipsis };
            var meta = new TextBlock { Text = ago, FontSize = 12, Foreground = ThemeBrush("PocketMuted") };
            var content = new StackPanel { Spacing = featured ? 8 : 6, VerticalAlignment = VerticalAlignment.Top };
            content.Children.Add(source);
            content.Children.Add(title);
            if (ago.Length > 0) content.Children.Add(meta);
            var button = new Button
            {
                Content = content, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left, VerticalContentAlignment = VerticalAlignment.Top,
                Padding = featured ? new Thickness(22, 18, 22, 18) : new Thickness(16, 14, 16, 14), CornerRadius = new CornerRadius(featured ? 24 : 20),
                Background = featured ? ThemeBrush("PocketContainer") : ThemeBrush("PocketSurface"),
                BorderBrush = ThemeBrush("PocketOutline"), BorderThickness = new Thickness(featured ? 0 : 1), Tag = item.Url,
            };
            if (featured) content.Children.OfType<TextBlock>().ToList().ForEach(t => { if (t != source) t.Foreground = ThemeBrush("PocketOnContainer"); });
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, $"{item.Title}, {item.Source}");
            ToolTipService.SetToolTip(button, Urls.Short(item.Url));
            var url = item.Url;
            button.Click += (_, _) => OpenUrl(url, newTab: IsCtrlDown());

            int row, column, span;
            if (featured)
            {
                (row, column, span) = (0, 0, columns);
            }
            else
            {
                var slot = index - 1;
                (row, column, span) = (1 + slot / columns, slot % columns, 1);
            }
            while (NewsList.RowDefinitions.Count <= row) NewsList.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(button, row);
            Grid.SetColumn(button, column);
            Grid.SetColumnSpan(button, span);
            NewsList.Children.Add(button);
            index++;
        }
        NewsNote.Text = feeds.NewsProblem ?? (feeds.News.Count == 0 && feeds.Loading ? "Loading headlines…" : "");
        NewsNote.Visibility = NewsNote.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        NewsRefresh.IsEnabled = !feeds.Loading;
    }

    /// <summary>The new-tab column is up to 840 wide and shrinks with the page (a half-width side of a split view is narrower).</summary>
    private void OnNewTabPageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        NewTabColumn.Width = Math.Max(240, Math.Min(840, e.NewSize.Width - 48));
        // Weather and privacy share a row only when there's room; the privacy card is redrawn when its layout changes.
        if (LayoutHomeWidgets() && PrivacyCard.Visibility == Visibility.Visible) RenderPrivacy();
        // The headlines are one column when narrow and two when wide: lay them out again if that changed.
        if (NewsSection.Visibility == Visibility.Visible && NewsColumnsFor(NewTabColumn.Width) != _newsColumns) RenderNews(Engine.Feeds);
    }

    private void OnRefreshFeeds(object sender, RoutedEventArgs e) => _ = Engine.Feeds.RefreshAsync(force: true);
}
