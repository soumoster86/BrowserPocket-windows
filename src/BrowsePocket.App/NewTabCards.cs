using BrowsePocket.Data;
using BrowsePocket.Browser;
using BrowsePocket.Feeds;
using BrowsePocket.Home;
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

    /// <summary>Lays out the widgets for the settings, draws what is known, and asks for anything out of date.</summary>
    private void RefreshFeedsView()
    {
        if (!_feedsSubscribed)
        {
            _feedsSubscribed = true;
            Engine.Feeds.Changed += RenderFeeds;
            Closed += (_, _) => Engine.Feeds.Changed -= RenderFeeds;
        }
        RenderBackdrop();
        var feeds = Shows(Widgets.Weather) || Shows(Widgets.News) || Shows(Widgets.Currency);
        if (feeds) Engine.Feeds.LoadFromCache();
        RenderWidgets(contents: true);
        if (feeds) _ = Engine.Feeds.RefreshAsync(force: false);
    }

    /// <summary>Draws the widgets that show what the feeds brought.</summary>
    private void RenderFeeds()
    {
        if (Shows(Widgets.Weather)) RenderWeather(Engine.Settings, Engine.Feeds);
        if (Shows(Widgets.News)) RenderNews(Engine.Feeds);
        if (Shows(Widgets.Currency)) RenderCurrency();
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

    private int _newsPage;

    /// <summary>Headline cards side by side: three on a wide page, two on a narrower one, one on a narrow one.</summary>
    private static int NewsColumnsFor(double width) => width >= 720 ? 3 : width >= 460 ? 2 : 1;

    /// <summary>Headlines as a page of cards of the same size, with buttons in the card's title row for the others.</summary>
    private void RenderNews(NewTabFeeds feeds)
    {
        var columns = NewsColumnsFor(NewTabColumn.Width);
        var perPage = columns == 1 ? 4 : columns * 2;
        var pages = Math.Max(1, (feeds.News.Count + perPage - 1) / perPage);
        _newsPage = Math.Clamp(_newsPage, 0, pages - 1);
        NewsList.Children.Clear();
        NewsList.ColumnDefinitions.Clear();
        NewsList.RowDefinitions.Clear();
        for (var c = 0; c < columns; c++) NewsList.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var now = DateTimeOffset.UtcNow;
        var index = 0;
        foreach (var item in feeds.News.Skip(_newsPage * perPage).Take(perPage))
        {
            var title = new TextBlock
            {
                Text = item.Title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, MaxLines = 3,
                TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 14,
            };
            var ago = NewsMerge.Ago(item.Published, now);
            var source = new TextBlock { Text = item.Source.ToUpperInvariant(), FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, CharacterSpacing = 60, Foreground = ThemeBrush("PocketPrimary"), TextTrimming = TextTrimming.CharacterEllipsis };
            var content = new Grid { RowSpacing = 6 };
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.RowDefinitions.Add(new RowDefinition());
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.Children.Add(source);
            Grid.SetRow(title, 1);
            content.Children.Add(title);
            if (ago.Length > 0)
            {
                var meta = new TextBlock { Text = ago, FontSize = 12, Foreground = ThemeBrush("PocketMuted") };
                Grid.SetRow(meta, 2);
                content.Children.Add(meta);
            }
            var button = new Button
            {
                Content = content, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch, Height = 132,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
                Padding = new Thickness(14, 12, 14, 12), CornerRadius = new CornerRadius(18),
                Background = ThemeBrush("PocketBackground"), BorderBrush = ThemeBrush("PocketOutline"), BorderThickness = new Thickness(1), Tag = item.Url,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, $"{item.Title}, {item.Source}");
            ToolTipService.SetToolTip(button, $"{item.Title}\n{Urls.Short(item.Url)}");
            var url = item.Url;
            button.Click += (_, _) => OpenUrl(url, newTab: IsCtrlDown());
            var row = index / columns;
            while (NewsList.RowDefinitions.Count <= row) NewsList.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(button, row);
            Grid.SetColumn(button, index % columns);
            NewsList.Children.Add(button);
            index++;
        }
        NewsPageText.Text = pages > 1 ? $"{_newsPage + 1} of {pages}" : "";
        NewsPrevious.Visibility = NewsNext.Visibility = pages > 1 ? Visibility.Visible : Visibility.Collapsed;
        NewsPrevious.IsEnabled = _newsPage > 0;
        NewsNext.IsEnabled = _newsPage < pages - 1;
        NewsNote.Text = feeds.NewsProblem ?? (feeds.News.Count == 0 && feeds.Loading ? "Loading headlines…" : "");
        NewsNote.Visibility = NewsNote.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        NewsRefresh.IsEnabled = !feeds.Loading;
    }

    private void OnNewsPage(object sender, RoutedEventArgs e)
    {
        _newsPage += int.Parse((string)((Button)sender).Tag, System.Globalization.CultureInfo.InvariantCulture);
        RenderNews(Engine.Feeds);
        // The button pressed may be switched off now (first or last page): keep the focus in the row.
        if (sender is Button { IsEnabled: false }) (ReferenceEquals(sender, NewsNext) ? NewsPrevious : NewsNext).Focus(FocusState.Programmatic);
    }

    /// <summary>The new-tab column is up to 840 wide and shrinks with the page (a half-width side of a split view is narrower).</summary>
    private void OnNewTabPageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        NewTabColumn.Width = Math.Max(240, Math.Min(840, e.NewSize.Width - 48));
        // Widgets go two to a row only when there's room; they are laid out and drawn again when that changes.
        RenderWidgets(contents: false);
    }

    private void OnRefreshFeeds(object sender, RoutedEventArgs e) => _ = Engine.Feeds.RefreshAsync(force: true);
}
