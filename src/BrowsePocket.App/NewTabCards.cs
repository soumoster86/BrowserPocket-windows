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
        WeatherCard.Visibility = weather ? Visibility.Visible : Visibility.Collapsed;
        NewsSection.Visibility = news ? Visibility.Visible : Visibility.Collapsed;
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

    private void RenderNews(NewTabFeeds feeds)
    {
        NewsList.Children.Clear();
        var now = DateTimeOffset.UtcNow;
        foreach (var item in feeds.News)
        {
            var title = new TextBlock { Text = item.Title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis };
            var ago = NewsMerge.Ago(item.Published, now);
            var meta = new TextBlock { Text = ago.Length > 0 ? $"{item.Source} · {ago}" : item.Source, FontSize = 12, Foreground = ThemeBrush("PocketMuted"), TextTrimming = TextTrimming.CharacterEllipsis };
            var content = new StackPanel { Spacing = 2 };
            content.Children.Add(title);
            content.Children.Add(meta);
            var button = new Button
            {
                Content = content, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(14, 10, 14, 10), CornerRadius = new CornerRadius(16), Background = ThemeBrush("PocketSurface"),
                BorderBrush = ThemeBrush("PocketOutline"), BorderThickness = new Thickness(1), Tag = item.Url,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, $"{item.Title}, {item.Source}");
            ToolTipService.SetToolTip(button, Urls.Short(item.Url));
            var url = item.Url;
            button.Click += (_, _) => OpenUrl(url, newTab: IsCtrlDown());
            NewsList.Children.Add(button);
        }
        NewsNote.Text = feeds.NewsProblem ?? (feeds.News.Count == 0 && feeds.Loading ? "Loading headlines…" : "");
        NewsNote.Visibility = NewsNote.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        NewsRefresh.IsEnabled = !feeds.Loading;
    }

    /// <summary>The new-tab column is up to 760 wide and shrinks with the page (a half-width side of a split view is narrower).</summary>
    private void OnNewTabPageSizeChanged(object sender, SizeChangedEventArgs e) =>
        NewTabColumn.Width = Math.Max(240, Math.Min(760, e.NewSize.Width - 48));

    private void OnRefreshFeeds(object sender, RoutedEventArgs e) => _ = Engine.Feeds.RefreshAsync(force: true);
}
