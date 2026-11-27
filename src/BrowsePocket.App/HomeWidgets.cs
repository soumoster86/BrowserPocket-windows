using System.Globalization;
using BrowsePocket.Data;
using BrowsePocket.Home;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace BrowsePocket.App;

/// <summary>The sticky note and the tasks (widgets.json), shared by every window. Kept on this PC only.</summary>
internal static class WidgetData
{
    public static readonly string[] NoteColors = ["YELLOW", "GREEN", "BLUE", "PINK"];

    private static readonly JsonStore<WidgetNotes> Store = new(Path.Combine(Engine.DataDirectory, "widgets.json"));
    private static WidgetNotes? _notes;

    /// <summary>False when widgets.json is there but couldn't be read: it is then never written over.</summary>
    private static bool _readable = true;

    public static WidgetNotes Notes
    {
        get
        {
            if (_notes == null)
            {
                _readable = Store.TryLoad(out var notes);
                _notes = notes;
                if (!_readable) Engine.Log("widgets.json couldn't be read; it is left as it is.");
            }
            return _notes;
        }
    }

    /// <summary>The note or the tasks changed; the argument is the window that changed them (null for Settings).</summary>
    public static event Action<object?>? Changed;

    public static void Save(object? source)
    {
        if (_readable)
        {
            try
            {
                Store.Save(Notes);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Engine.Log($"widgets.json not saved: {e.Message}");
            }
        }
        Changed?.Invoke(source);
    }

    public static int ClearDoneTasks()
    {
        var removed = Notes.ClearDone();
        if (removed > 0) Save(null);
        return removed;
    }

    /// <summary>The converter's currencies: those chosen, else the PC region's currency and US dollars (or euros).</summary>
    public static (string From, string To) Currencies(Settings s)
    {
        var from = ExchangeRates.IsKnown(s.CurrencyFrom) ? s.CurrencyFrom : ExchangeRates.DefaultFrom(RegionInfo.CurrentRegion);
        var to = ExchangeRates.IsKnown(s.CurrencyTo) ? s.CurrencyTo : ExchangeRates.DefaultTo(from);
        return (from, to);
    }

    public static int CurrencyIndex(string code) => ExchangeRates.Currencies.ToList().FindIndex(c => c.Code == code);

    /// <summary>A sticky note's paper colour; the same in light and dark mode, with dark writing on it.</summary>
    public static Windows.UI.Color NoteColor(string key) => key switch
    {
        "GREEN" => Windows.UI.Color.FromArgb(255, 0xD7, 0xF0, 0xC4),
        "BLUE" => Windows.UI.Color.FromArgb(255, 0xCE, 0xE5, 0xFA),
        "PINK" => Windows.UI.Color.FromArgb(255, 0xFA, 0xD3, 0xE3),
        _ => Windows.UI.Color.FromArgb(255, 0xFF, 0xF0, 0xA6),
    };
}

/// <summary>
/// The home page's widgets: a card each, with its name and a More options menu (move, settings, remove), two to a row
/// when the page is wide enough, and Add widget to pick more. Private windows show none.
/// </summary>
public sealed partial class BrowserWindow
{
    /// <summary>The page width from which narrow widgets sit two to a row; below it each takes the whole width.</summary>
    private const double SideBySideWidth = 720;

    /// <summary>The weather card is narrow: it lists the coming days down the card.</summary>
    private bool _weatherTall;

    /// <summary>The privacy card is narrow: numbers over the chart, one list.</summary>
    private bool _privacyCompact;

    private readonly Dictionary<string, Border> _widgetFrames = [];
    private readonly Dictionary<string, Button> _widgetMenus = [];
    private readonly Dictionary<string, Border> _widgetExtras = [];
    private string? _boardSignature;
    private string? _frameSignature;
    private bool _widgetDataSubscribed;

    private static Style NavStyle => (Style)Application.Current.Resources["NavButton"];

    private bool Shows(string id) => !IsPrivate && Widgets.IsOn(Engine.Settings, id);

    /// <summary>
    /// Lays out the cards for the widgets that are on (again only when the set, the order or the room changed), then,
    /// when <paramref name="contents"/> or the layout changed, draws what each shows.
    /// </summary>
    private void RenderWidgets(bool contents)
    {
        var s = Engine.Settings;
        WidgetsSection.Visibility = IsPrivate ? Visibility.Collapsed : Visibility.Visible;
        if (IsPrivate) return;
        var shown = Widgets.Shown(s);
        WidgetsEmpty.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        // Code-made cards take their colours when made, so a new theme, accent or note colour makes them again.
        var frames = $"{IsDark}|{s.AccentColor}|{s.ThemePreset}|{s.NoteColor}";
        if (frames != _frameSignature)
        {
            _frameSignature = frames;
            SaveNote();
            foreach (var frame in _widgetFrames.Values) Detach(frame);
            _currencyBody = null;
            _calendarBody = null;
            _noteBody = null;
            _tipBody = null;
            _tasksBody = null;
            _tasksLeft = null;
            foreach (var extras in _widgetExtras.Values) extras.Child = null;
            _widgetFrames.Clear();
            _widgetMenus.Clear();
            _widgetExtras.Clear();
            _boardSignature = null;
        }

        var width = NewTabColumn.Width;
        var two = width >= SideBySideWidth;
        var cardWidth = two ? (width - 16) / 2 : width;
        var board = $"{string.Join(',', shown)}|{two}|{cardWidth < 560}|{cardWidth < 600}|{NewsColumnsFor(width)}";
        if (board != _boardSignature)
        {
            _boardSignature = board;
            BuildBoard(shown, two);
            LayoutWeather(tall: cardWidth < 560);
            LayoutPrivacy(compact: cardWidth < 600);
            contents = true;
        }
        if (!contents) return;
        foreach (var id in shown) RenderWidget(id);
    }

    private void RenderWidget(string id)
    {
        switch (id)
        {
            case Widgets.Weather: RenderWeather(Engine.Settings, Engine.Feeds); break;
            case Widgets.Privacy: RenderPrivacy(); break;
            case Widgets.News: RenderNews(Engine.Feeds); break;
            case Widgets.Currency: RenderCurrency(); break;
            case Widgets.Calendar: RenderCalendar(); break;
            case Widgets.Notes: RenderNote(); break;
            case Widgets.Tip: RenderTip(); break;
            case Widgets.Tasks: RenderTasks(); break;
        }
    }

    /// <summary>Rough card heights, to put each narrow card in the shorter of the two columns.</summary>
    private static double EstimatedHeight(string id) => id switch
    {
        Widgets.Weather => 330,
        Widgets.Privacy => 440,
        Widgets.Calendar => 330,
        Widgets.Currency => 260,
        Widgets.Notes => 230,
        Widgets.Tip => 150,
        Widgets.Tasks => 130 + 40 * Math.Min(10, WidgetData.Notes.Tasks.Count),
        _ => 300,
    };

    private void BuildBoard(IReadOnlyList<string> shown, bool two)
    {
        foreach (var frame in _widgetFrames.Values) Detach(frame);
        WidgetBoard.Children.Clear();
        StackPanel? left = null, right = null;
        double leftHeight = 0, rightHeight = 0;
        foreach (var id in shown)
        {
            var frame = FrameFor(id);
            if (!two || Widgets.Find(id)!.Wide)
            {
                left = right = null;
                WidgetBoard.Children.Add(frame);
                continue;
            }
            if (left == null || right == null)
            {
                var row = new Grid { ColumnSpacing = 16 };
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition());
                left = new StackPanel { Spacing = 16 };
                right = new StackPanel { Spacing = 16 };
                Grid.SetColumn(right, 1);
                row.Children.Add(left);
                row.Children.Add(right);
                WidgetBoard.Children.Add(row);
                leftHeight = rightHeight = 0;
            }
            if (leftHeight <= rightHeight)
            {
                left.Children.Add(frame);
                leftHeight += EstimatedHeight(id) + 16;
            }
            else
            {
                right.Children.Add(frame);
                rightHeight += EstimatedHeight(id) + 16;
            }
        }
    }

    private void Detach(FrameworkElement element)
    {
        // The pieces written in the markup start in WidgetStore, whose children don't always report it as their parent.
        WidgetStore.Children.Remove(element);
        switch (element.Parent ?? VisualTreeHelper.GetParent(element))
        {
            case Panel panel: panel.Children.Remove(element); break;
            case Border border: border.Child = null; break;
            case ContentControl control: control.Content = null; break;
        }
    }

    /// <summary>A widget's card: its icon, name, any controls of its own and the More options button, over its body.</summary>
    private Border FrameFor(string id)
    {
        if (_widgetFrames.TryGetValue(id, out var existing)) return existing;
        var info = Widgets.Find(id)!;
        var s = Engine.Settings;
        Brush background = ThemeBrush("PocketSurface");
        Brush? fore = null;
        var outline = true;
        if (id == Widgets.Weather)
        {
            background = ThemeBrush("PocketContainer");
            fore = ThemeBrush("PocketOnContainer");
            outline = false;
        }
        else if (id == Widgets.Notes)
        {
            background = new SolidColorBrush(WidgetData.NoteColor(s.NoteColor));
            fore = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x26, 0x22, 0x1A));
            outline = false;
        }

        var header = new Grid { ColumnSpacing = 8, MinHeight = 32 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new FontIcon { Glyph = info.Glyph, FontSize = 16, VerticalAlignment = VerticalAlignment.Center, Foreground = fore ?? ThemeBrush("PocketPrimary") });
        var title = new TextBlock { Text = info.Name, FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        if (fore != null) title.Foreground = fore;
        Grid.SetColumn(title, 1);
        header.Children.Add(title);
        var extras = new Border { VerticalAlignment = VerticalAlignment.Center, Child = HeaderExtras(id) };
        Grid.SetColumn(extras, 2);
        header.Children.Add(extras);
        _widgetExtras[id] = extras;
        var moreIcon = new FontIcon { Glyph = "", FontSize = 14 };
        if (fore != null) moreIcon.Foreground = fore;
        var more = new Button { Style = NavStyle, Content = moreIcon, VerticalAlignment = VerticalAlignment.Center };
        ToolTipService.SetToolTip(more, "More options");
        AutomationProperties.SetName(more, $"{info.Name}: more options");
        more.Click += (_, _) => ShowWidgetMenu(id, more);
        Grid.SetColumn(more, 3);
        header.Children.Add(more);
        _widgetMenus[id] = more;

        var body = Body(id);
        Detach(body);
        var grid = new Grid { RowSpacing = 10 };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.Children.Add(header);
        Grid.SetRow(body, 1);
        grid.Children.Add(body);
        var frame = new Border
        {
            Padding = new Thickness(18, 10, 12, 18), CornerRadius = new CornerRadius(24), Background = background,
            BorderBrush = outline ? ThemeBrush("PocketOutline") : null, BorderThickness = new Thickness(outline ? 1 : 0), Child = grid,
        };
        // The note is paper-coloured in both modes: its controls take the light look, with dark writing.
        if (id == Widgets.Notes) frame.RequestedTheme = ElementTheme.Light;
        AutomationProperties.SetName(frame, info.Name);
        _widgetFrames[id] = frame;
        return frame;
    }

    private FrameworkElement? HeaderExtras(string id)
    {
        FrameworkElement? extras = id switch
        {
            Widgets.Privacy => PrivacyHeaderExtras,
            Widgets.News => NewsHeaderExtras,
            Widgets.Tasks => _tasksLeft ??= new TextBlock { FontSize = 12, Foreground = ThemeBrush("PocketMuted"), VerticalAlignment = VerticalAlignment.Center },
            _ => null,
        };
        if (extras != null) Detach(extras);
        return extras;
    }

    private FrameworkElement Body(string id) => id switch
    {
        Widgets.Weather => WeatherCard,
        Widgets.Privacy => PrivacyCard,
        Widgets.News => NewsSection,
        Widgets.Currency => _currencyBody ??= BuildCurrency(),
        Widgets.Calendar => _calendarBody ??= BuildCalendar(),
        Widgets.Notes => _noteBody ??= BuildNote(),
        Widgets.Tip => _tipBody ??= BuildTip(),
        Widgets.Tasks => _tasksBody ??= BuildTasks(),
        _ => new Grid(),
    };

    // ---- Menu, Add widget, settings ------------------------------------------------------------------

    private void ShowWidgetMenu(string id, FrameworkElement anchor)
    {
        var info = Widgets.Find(id)!;
        var menu = new MenuFlyout();
        void Add(string text, string glyph, Action action, bool enabled = true)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph }, IsEnabled = enabled };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        var s = Engine.Settings;
        Add("Move up", "", () => MoveWidget(id, -1), Widgets.CanMove(s, id, -1));
        Add("Move down", "", () => MoveWidget(id, 1), Widgets.CanMove(s, id, 1));
        if (id == Widgets.Tasks)
        {
            Add("Remove ticked-off tasks", "", () =>
            {
                var removed = WidgetData.ClearDoneTasks();
                ShowNote(removed switch { 0 => "No ticked-off tasks to remove", 1 => "1 task removed", _ => $"{removed} tasks removed" });
            }, WidgetData.Notes.Tasks.Any(t => t.Done));
        }
        if (id != Widgets.Tip) Add("Widget settings", "", OpenWidgetSettings);
        menu.Items.Add(new MenuFlyoutSeparator());
        Add("Remove from home page", "", () =>
        {
            Engine.UpdateSettings(x => Widgets.WithOn(x, id, false));
            ShowNote($"{info.Name} removed. Add it again with Add widget.");
            AddWidgetButton.Focus(FocusState.Programmatic);
        });
        menu.ShowAt(anchor);
    }

    private void MoveWidget(string id, int step)
    {
        Engine.UpdateSettings(s => Widgets.Move(s, id, step));
        RevealWidget(id, focusMenu: true);
    }

    /// <summary>Scrolls a widget's card into view (after the board has been laid out) and puts the focus on its menu button.</summary>
    private void RevealWidget(string id, bool focusMenu)
    {
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!_widgetFrames.TryGetValue(id, out var frame) || frame.Parent == null) return;
            frame.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = true, VerticalAlignmentRatio = 0.3 });
            if (focusMenu && _widgetMenus.TryGetValue(id, out var more)) more.Focus(FocusState.Programmatic);
        });
    }

    private void OnWidgetSettings(object sender, RoutedEventArgs e) => OpenWidgetSettings();

    private void OpenWidgetSettings()
    {
        OpenInternal(InternalPage.Settings);
        SettingsView.Reveal("Home page widgets");
    }

    /// <summary>Every widget in a list: one not on the home page yet is added at the end; one already there is scrolled to.</summary>
    private void OnAddWidget(object sender, RoutedEventArgs e)
    {
        var s = Engine.Settings;
        var flyout = new Flyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
        var list = new StackPanel { Spacing = 2, Width = 340 };
        list.Children.Add(new TextBlock { Text = "Add a widget", FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(8, 0, 0, 6) });
        foreach (var w in Widgets.All)
        {
            var on = Widgets.IsOn(s, w.Id);
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new Border
            {
                Width = 36, Height = 36, CornerRadius = new CornerRadius(12), Background = ThemeBrush("PocketContainer"),
                Child = new FontIcon { Glyph = w.Glyph, FontSize = 16, Foreground = ThemeBrush("PocketOnContainer") },
            });
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(new TextBlock { Text = w.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            words.Children.Add(new TextBlock { Text = w.Description, FontSize = 12, Foreground = ThemeBrush("PocketMuted"), TextWrapping = TextWrapping.Wrap });
            Grid.SetColumn(words, 1);
            row.Children.Add(words);
            var state = new FontIcon { Glyph = on ? "" : "", FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Foreground = ThemeBrush("PocketPrimary") };
            ToolTipService.SetToolTip(state, on ? "On the home page" : "Add");
            Grid.SetColumn(state, 2);
            row.Children.Add(state);
            var button = new Button
            {
                Content = row, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), Padding = new Thickness(8), CornerRadius = new CornerRadius(12),
            };
            AutomationProperties.SetName(button, on ? $"{w.Name}, on the home page. Shows it." : $"Add {w.Name}. {w.Description}");
            var id = w.Id;
            button.Click += (_, _) =>
            {
                flyout.Hide();
                if (!Widgets.IsOn(Engine.Settings, id)) Engine.UpdateSettings(x => Widgets.Add(x, id));
                RevealWidget(id, focusMenu: true);
            };
            list.Children.Add(button);
        }
        list.Children.Add(new HyperlinkButton { Content = "Widget settings", Margin = new Thickness(0, 6, 0, 0) });
        ((HyperlinkButton)list.Children[^1]).Click += (_, _) => { flyout.Hide(); OpenWidgetSettings(); };
        flyout.Content = new ScrollViewer { Content = list, MaxHeight = 560, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        flyout.ShowAt(AddWidgetButton);
    }

    // ---- Layouts of the weather and privacy cards ------------------------------------------------------

    private void LayoutWeather(bool tall)
    {
        // Narrow, the coming days are a list under "now"; wide, a row to its right.
        Place(WeatherDays, row: tall ? 1 : 0, column: tall ? 0 : 1, span: tall ? 2 : 1);
        Place(WeatherChoosePlace, row: tall ? 2 : 1, column: 0, span: 2);
        Place(WeatherNote, row: tall ? 3 : 2, column: 0, span: 2);
        while (WeatherCard.RowDefinitions.Count < 4) WeatherCard.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        WeatherDays.HorizontalAlignment = tall ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
        WeatherDays.Margin = tall ? new Thickness(0, 4, 0, 0) : new Thickness(0);
        _weatherTall = tall;
    }

    private void LayoutPrivacy(bool compact)
    {
        _privacyCompact = compact;
        // Numbers: two side by side with the week under them, or all three in a row.
        PrivacyNumbers.ColumnDefinitions[2].Width = compact ? new GridLength(0) : new GridLength(1.3, GridUnitType.Star);
        Place(PrivacyWeekPanel, row: compact ? 1 : 0, column: compact ? 0 : 2, span: compact ? 2 : 1);
        // Lists: side by side, or only the trackers when narrow.
        PrivacyLists.ColumnDefinitions[1].Width = compact ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        PrivacyLists.ColumnSpacing = compact ? 0 : 20;
        PrivacySitesPanel.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
    }

    private static void Place(FrameworkElement element, int row, int column, int span)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        Grid.SetColumnSpan(element, span);
    }

    // ---- Currency converter ----------------------------------------------------------------------------

    private Grid? _currencyBody;
    private NumberBox _currencyAmount = null!;
    private ComboBox _currencyFrom = null!, _currencyTo = null!;
    private TextBlock _currencyResult = null!, _currencyRate = null!;
    private bool _currencySetting;

    private Grid BuildCurrency()
    {
        var grid = new Grid { ColumnSpacing = 6, RowSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < 4; i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _currencyAmount = new NumberBox
        {
            Value = 1, Minimum = 0, Maximum = 1e12, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden,
            PlaceholderText = "Amount", ValidationMode = NumberBoxValidationMode.InvalidInputOverwritten,
        };
        AutomationProperties.SetName(_currencyAmount, "Amount to convert");
        _currencyAmount.ValueChanged += (_, _) => RenderCurrency();
        Grid.SetColumnSpan(_currencyAmount, 3);
        grid.Children.Add(_currencyAmount);

        ComboBox Choice(string name)
        {
            var box = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, MaxDropDownHeight = 360 };
            foreach (var (code, full) in ExchangeRates.Currencies) box.Items.Add(new ComboBoxItem { Content = $"{code} · {full}", Tag = code });
            AutomationProperties.SetName(box, name);
            box.SelectionChanged += (_, _) => OnCurrencyChosen();
            Grid.SetRow(box, 1);
            return box;
        }
        _currencyFrom = Choice("Convert from");
        grid.Children.Add(_currencyFrom);
        var swap = new Button { Style = NavStyle, Content = new FontIcon { Glyph = "", FontSize = 14 }, VerticalAlignment = VerticalAlignment.Center };
        ToolTipService.SetToolTip(swap, "Swap currencies");
        AutomationProperties.SetName(swap, "Swap currencies");
        swap.Click += (_, _) =>
        {
            var (from, to) = WidgetData.Currencies(Engine.Settings);
            Engine.UpdateSettings(s => s with { CurrencyFrom = to, CurrencyTo = from });
        };
        Grid.SetRow(swap, 1);
        Grid.SetColumn(swap, 1);
        grid.Children.Add(swap);
        _currencyTo = Choice("Convert to");
        Grid.SetColumn(_currencyTo, 2);
        grid.Children.Add(_currencyTo);

        _currencyResult = new TextBlock { FontSize = 24, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        Grid.SetRow(_currencyResult, 2);
        Grid.SetColumnSpan(_currencyResult, 3);
        grid.Children.Add(_currencyResult);
        _currencyRate = new TextBlock { FontSize = 11, Foreground = ThemeBrush("PocketMuted"), TextWrapping = TextWrapping.Wrap };
        Grid.SetRow(_currencyRate, 3);
        Grid.SetColumnSpan(_currencyRate, 3);
        grid.Children.Add(_currencyRate);
        return grid;
    }

    private void OnCurrencyChosen()
    {
        if (_currencySetting || _currencyFrom.SelectedItem is not ComboBoxItem { Tag: string from } || _currencyTo.SelectedItem is not ComboBoxItem { Tag: string to }) return;
        Engine.UpdateSettings(s => s with { CurrencyFrom = from, CurrencyTo = to });
    }

    private static string Money(double value) =>
        value.ToString(value != 0 && Math.Abs(value) < 1 ? "#,0.####" : "#,0.##", CultureInfo.CurrentCulture);

    private void RenderCurrency()
    {
        if (_currencyBody == null) return;
        var (from, to) = WidgetData.Currencies(Engine.Settings);
        _currencySetting = true;
        _currencyFrom.SelectedIndex = WidgetData.CurrencyIndex(from);
        _currencyTo.SelectedIndex = WidgetData.CurrencyIndex(to);
        _currencySetting = false;
        var feeds = Engine.Feeds;
        var amount = double.IsNaN(_currencyAmount.Value) ? 0 : _currencyAmount.Value;
        if (feeds.Rates is { } rates && rates.Convert(amount, from, to) is { } value && rates.Convert(1, from, to) is { } one)
        {
            _currencyResult.Text = $"{Money(amount)} {from} = {Money(value)} {to}";
            _currencyRate.Text = (feeds.RatesProblem != null ? feeds.RatesProblem + " " : "")
                + $"1 {from} = {Money(one)} {to}. European Central Bank rate for {rates.Date.ToString("d MMMM yyyy", CultureInfo.CurrentCulture)}, from Frankfurter.";
        }
        else
        {
            _currencyResult.Text = "";
            _currencyRate.Text = feeds.RatesProblem ?? "Loading exchange rates…";
        }
        AutomationProperties.SetName(_currencyResult, _currencyResult.Text);
    }

    // ---- Calendar ----------------------------------------------------------------------------------------

    private StackPanel? _calendarBody;
    private TextBlock _calendarMonth = null!;
    private Grid _calendarDays = null!;
    private HyperlinkButton _calendarToday = null!;
    private int _calendarOffset;

    private StackPanel BuildCalendar()
    {
        var panel = new StackPanel { Spacing = 8 };
        var top = new Grid { ColumnSpacing = 2 };
        top.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < 3; i++) top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _calendarMonth = new TextBlock { FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        top.Children.Add(_calendarMonth);
        _calendarToday = new HyperlinkButton { Content = "Today", Padding = new Thickness(6, 2, 6, 2), VerticalAlignment = VerticalAlignment.Center };
        _calendarToday.Click += (_, _) => { _calendarOffset = 0; RenderCalendar(); };
        Grid.SetColumn(_calendarToday, 1);
        top.Children.Add(_calendarToday);
        Button Step(string glyph, string name, int step, int column)
        {
            var b = new Button { Style = NavStyle, Content = new FontIcon { Glyph = glyph, FontSize = 12 } };
            ToolTipService.SetToolTip(b, name);
            AutomationProperties.SetName(b, name);
            b.Click += (_, _) => { _calendarOffset += step; RenderCalendar(); };
            Grid.SetColumn(b, column);
            top.Children.Add(b);
            return b;
        }
        Step("", "Previous month", -1, 2);
        Step("", "Next month", 1, 3);
        panel.Children.Add(top);
        _calendarDays = new Grid { RowSpacing = 2 };
        for (var c = 0; c < 7; c++) _calendarDays.ColumnDefinitions.Add(new ColumnDefinition());
        for (var r = 0; r < 7; r++) _calendarDays.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.Children.Add(_calendarDays);
        return panel;
    }

    private void RenderCalendar()
    {
        if (_calendarBody == null) return;
        var culture = CultureInfo.CurrentCulture;
        var today = DateOnly.FromDateTime(DateTime.Now);
        var month = new DateOnly(today.Year, today.Month, 1).AddMonths(_calendarOffset);
        var firstDay = MonthGrid.FirstDay(Engine.Settings.CalendarWeekStart, culture);
        _calendarMonth.Text = month.ToString("MMMM yyyy", culture);
        _calendarToday.Visibility = _calendarOffset == 0 ? Visibility.Collapsed : Visibility.Visible;
        _calendarDays.Children.Clear();
        var names = MonthGrid.DayNames(firstDay, culture);
        for (var c = 0; c < 7; c++)
        {
            var name = new TextBlock { Text = names[c], FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = ThemeBrush("PocketMuted"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 2) };
            Grid.SetColumn(name, c);
            _calendarDays.Children.Add(name);
        }
        var days = MonthGrid.Days(month.Year, month.Month, firstDay);
        for (var i = 0; i < days.Count; i++)
        {
            var day = days[i];
            var isToday = day == today;
            var inMonth = day.Month == month.Month;
            var number = new TextBlock
            {
                Text = day.Day.ToString(culture), FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                FontWeight = isToday ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
            };
            if (isToday) number.Foreground = ThemeBrush("PocketBackground");
            var cell = new Border
            {
                Width = 30, Height = 30, CornerRadius = new CornerRadius(15), HorizontalAlignment = HorizontalAlignment.Center, Child = number,
                Background = isToday ? ThemeBrush("PocketPrimary") : null, Opacity = inMonth ? 1 : 0.4,
            };
            AutomationProperties.SetName(cell, day.ToString("dddd d MMMM yyyy", culture) + (isToday ? ", today" : ""));
            Grid.SetRow(cell, 1 + i / 7);
            Grid.SetColumn(cell, i % 7);
            _calendarDays.Children.Add(cell);
        }
        AutomationProperties.SetName(_calendarBody, $"Calendar, {_calendarMonth.Text}");
    }

    // ---- Sticky note -------------------------------------------------------------------------------------

    private Grid? _noteBody;
    private TextBox _noteBox = null!;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _noteTimer;
    private bool _noteSetting;

    private Grid BuildNote()
    {
        SubscribeWidgetData();
        var ink = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x26, 0x22, 0x1A));
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        _noteBox = new TextBox
        {
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 150, MaxHeight = 360, MaxLength = WidgetNotes.MaxNote,
            PlaceholderText = "Write a note…", BorderThickness = new Thickness(0), Padding = new Thickness(0, 2, 0, 2), FontSize = 15,
            Background = clear, Foreground = ink,
        };
        ScrollViewer.SetVerticalScrollBarVisibility(_noteBox, ScrollBarVisibility.Auto);
        // The box stays part of the paper when pointed at or typed in.
        foreach (var key in new[] { "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused", "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused" })
            _noteBox.Resources[key] = clear;
        foreach (var key in new[] { "TextControlForeground", "TextControlForegroundPointerOver", "TextControlForegroundFocused" })
            _noteBox.Resources[key] = ink;
        AutomationProperties.SetName(_noteBox, "Sticky note");
        _noteBox.TextChanged += (_, _) =>
        {
            if (_noteSetting) return;
            _noteTimer ??= CreateNoteTimer();
            _noteTimer.Stop();
            _noteTimer.Start();
        };
        _noteBox.LostFocus += (_, _) => SaveNote();
        var grid = new Grid();
        grid.Children.Add(_noteBox);
        return grid;
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer CreateNoteTimer()
    {
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(700);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => SaveNote();
        return timer;
    }

    private void SaveNote()
    {
        _noteTimer?.Stop();
        if (_noteBody == null || _noteBox.Text == WidgetData.Notes.Note) return;
        WidgetData.Notes.Note = _noteBox.Text;
        WidgetData.Save(this);
    }

    private void RenderNote()
    {
        if (_noteBody == null || _noteBox.FocusState != FocusState.Unfocused || _noteBox.Text == WidgetData.Notes.Note) return;
        _noteSetting = true;
        _noteBox.Text = WidgetData.Notes.Note;
        _noteSetting = false;
    }

    private void SubscribeWidgetData()
    {
        if (_widgetDataSubscribed) return;
        _widgetDataSubscribed = true;
        void Changed(object? source)
        {
            if (ReferenceEquals(source, this) || _current?.IsBlank != true) return;
            if (Shows(Widgets.Notes)) RenderNote();
            if (Shows(Widgets.Tasks)) RenderTasks();
        }
        WidgetData.Changed += Changed;
        Closed += (_, _) =>
        {
            SaveNote();
            WidgetData.Changed -= Changed;
        };
    }

    // ---- Tip of the day ------------------------------------------------------------------------------------

    private StackPanel? _tipBody;
    private TextBlock _tipText = null!;
    private int _tipOffset;

    private StackPanel BuildTip()
    {
        var panel = new StackPanel { Spacing = 6 };
        _tipText = new TextBlock { FontSize = 14, TextWrapping = TextWrapping.Wrap };
        panel.Children.Add(_tipText);
        var next = new HyperlinkButton { Content = "Next tip", Padding = new Thickness(0, 4, 0, 4) };
        next.Click += (_, _) => { _tipOffset++; RenderTip(); };
        panel.Children.Add(next);
        return panel;
    }

    private void RenderTip()
    {
        if (_tipBody == null) return;
        _tipText.Text = Tips.For(DateOnly.FromDateTime(DateTime.Now), _tipOffset);
    }

    // ---- Tasks ---------------------------------------------------------------------------------------------

    private StackPanel? _tasksBody;
    private TextBox _taskInput = null!;
    private StackPanel _taskList = null!;
    private TextBlock? _tasksLeft;

    private StackPanel BuildTasks()
    {
        SubscribeWidgetData();
        var panel = new StackPanel { Spacing = 8 };
        var add = new Grid { ColumnSpacing = 6 };
        add.ColumnDefinitions.Add(new ColumnDefinition());
        add.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _taskInput = new TextBox { PlaceholderText = "Add a task", MaxLength = WidgetNotes.MaxTaskText };
        AutomationProperties.SetName(_taskInput, "New task");
        _taskInput.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            AddTask();
        };
        add.Children.Add(_taskInput);
        var plus = new Button { Content = new FontIcon { Glyph = "", FontSize = 14 }, VerticalAlignment = VerticalAlignment.Stretch };
        ToolTipService.SetToolTip(plus, "Add task");
        AutomationProperties.SetName(plus, "Add task");
        plus.Click += (_, _) => AddTask();
        Grid.SetColumn(plus, 1);
        add.Children.Add(plus);
        panel.Children.Add(add);
        _taskList = new StackPanel { Spacing = 0 };
        panel.Children.Add(_taskList);
        return panel;
    }

    private void AddTask()
    {
        if (!WidgetData.Notes.AddTask(_taskInput.Text))
        {
            if (WidgetData.Notes.Tasks.Count >= WidgetNotes.MaxTasks) ShowNote($"The list holds up to {WidgetNotes.MaxTasks} tasks. Remove some first.");
            return;
        }
        _taskInput.Text = "";
        WidgetData.Save(this);
        RenderTasks();
    }

    private void RenderTasks()
    {
        if (_tasksBody == null) return;
        var keepDone = Engine.Settings.ShowDoneTasks;
        var tasks = WidgetData.Notes.Tasks;
        var left = tasks.Count(t => !t.Done);
        if (_tasksLeft != null) _tasksLeft.Text = tasks.Count == 0 ? "" : left == 0 ? "All done" : $"{left} to do";
        _taskList.Children.Clear();
        foreach (var task in tasks.Where(t => keepDone || !t.Done))
        {
            var row = new Grid { ColumnSpacing = 4 };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = new TextBlock { Text = task.Text, TextWrapping = TextWrapping.Wrap };
            if (task.Done)
            {
                text.TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough;
                text.Opacity = 0.6;
            }
            var box = new CheckBox { Content = text, IsChecked = task.Done, MinWidth = 0 };
            AutomationProperties.SetName(box, task.Text);
            var entry = task;
            box.Click += (_, _) =>
            {
                entry.Done = box.IsChecked == true;
                WidgetData.Save(this);
                RenderTasks();
                FocusTask(entry.Id);
            };
            row.Children.Add(box);
            var delete = new Button { Style = NavStyle, Content = new FontIcon { Glyph = "", FontSize = 12 }, VerticalAlignment = VerticalAlignment.Center, Tag = entry.Id };
            ToolTipService.SetToolTip(delete, "Delete task");
            AutomationProperties.SetName(delete, $"Delete {task.Text}");
            delete.Click += (_, _) =>
            {
                WidgetData.Notes.Tasks.Remove(entry);
                WidgetData.Save(this);
                RenderTasks();
                _taskInput.Focus(FocusState.Programmatic);
            };
            Grid.SetColumn(delete, 1);
            row.Children.Add(delete);
            row.Tag = entry.Id;
            _taskList.Children.Add(row);
        }
        if (_taskList.Children.Count == 0)
        {
            _taskList.Children.Add(new TextBlock
            {
                Text = tasks.Count == 0 ? "Nothing to do yet. Type a task above and press Enter." : "All done. Ticked-off tasks are hidden (Widget settings).",
                FontSize = 13, Foreground = ThemeBrush("PocketMuted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0),
            });
        }
    }

    /// <summary>After a tick redraws the list, the focus goes back to that task's box (or the input when it is hidden now).</summary>
    private void FocusTask(string id)
    {
        var box = _taskList.Children.OfType<Grid>().FirstOrDefault(r => (string?)r.Tag == id)?.Children.OfType<CheckBox>().FirstOrDefault();
        if (box != null) box.Focus(FocusState.Programmatic);
        else _taskInput.Focus(FocusState.Programmatic);
    }
}
