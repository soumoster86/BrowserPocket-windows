using BrowsePocket.Data;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace BrowsePocket.App;

/// <summary>
/// Saved sessions (Menu): keep this window's tabs, or every window's, under a name and open them again later in new
/// windows. Not offered in private windows, which are never saved.
/// </summary>
public sealed partial class BrowserWindow
{
    private void OnSavedSessions(object sender, RoutedEventArgs e) => _ = ShowSavedSessionsAsync();

    private async Task ShowSavedSessionsAsync()
    {
        if (IsPrivate || LockService.Locked) return;
        if (!Engine.SavedTabSets.TryLoad(out var file))
        {
            await MessageAsync("Saved sessions couldn't be read",
                "The file that holds them is damaged or in use, so BrowsePocket is leaving it alone. Close this and try again.");
            return;
        }
        var sessions = SavedSessions.Usable(file);
        var windows = App.Current!.Windows.Where(w => !w.IsPrivate).ToList();

        var name = new TextBox { PlaceholderText = "A name, for example Work or Trip planning", MaxLength = SavedSessions.MaxNameLength };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(name, "Name for the saved session");
        var every = new CheckBox { Content = $"Include all {windows.Count} windows", Visibility = windows.Count > 1 ? Visibility.Visible : Visibility.Collapsed };
        var save = new Button { Content = "Save open tabs", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Visibility = Visibility.Collapsed };
        var rows = new StackPanel { Spacing = 8 };
        var hint = new TextBlock
        {
            Text = "Saved on this PC until you delete them: clearing history leaves them, and backups don't include them. Opening one uses new windows.",
            TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.7,
        };
        var dialog = new ContentDialog
        {
            Title = "Saved sessions",
            Content = new StackPanel
            {
                Width = 460, Spacing = 10,
                Children = { name, every, save, status, new ScrollViewer { Content = rows, MaxHeight = 280 }, hint },
            },
            CloseButtonText = "Close",
        };
        SavedSession? opening = null;

        void Say(string text)
        {
            status.Text = text;
            status.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // Written first, shown second: the list on screen never claims something the file doesn't hold.
        bool Write(List<SavedSession> next)
        {
            try
            {
                Engine.SavedTabSets.Save(new SavedSessionFile { Sessions = next });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Engine.Log($"Saved sessions not written: {e.GetType().Name}");
                Say("That couldn't be saved. Try again.");
                return false;
            }
            sessions = next;
            return true;
        }

        void Render()
        {
            rows.Children.Clear();
            if (sessions.Count == 0) rows.Children.Add(new TextBlock { Text = "Nothing saved yet.", Opacity = 0.7 });
            foreach (var session in sessions)
            {
                var row = new Grid { ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var when = DateTimeOffset.FromUnixTimeMilliseconds(session.SavedAt).ToLocalTime().ToString("d MMM yyyy");
                var text = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = session.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                        new TextBlock { Text = $"{SavedSessions.Describe(session)} · saved {when}", FontSize = 12, Opacity = 0.7 },
                    },
                };
                ToolTipService.SetToolTip(text, string.Join('\n', session.Windows.SelectMany(w => w.Tabs).Take(12).Select(t => t.Title.Length > 0 ? t.Title : t.Url)));
                row.Children.Add(text);

                var open = new Button { Content = "Open", VerticalAlignment = VerticalAlignment.Center };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(open, $"Open {session.Name}");
                open.Click += (_, _) =>
                {
                    opening = session;
                    dialog.Hide();
                };
                Grid.SetColumn(open, 1);
                row.Children.Add(open);

                var delete = new Button { Content = "Delete", VerticalAlignment = VerticalAlignment.Center };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(delete, $"Delete {session.Name}");
                var sure = false;
                delete.Click += (_, _) =>
                {
                    // Two clicks, since a deleted set can't be brought back.
                    if (!sure)
                    {
                        sure = true;
                        delete.Content = "Confirm delete";
                        return;
                    }
                    if (Write(SavedSessions.Without(sessions, session.Name)))
                    {
                        Say($"Deleted “{session.Name}”.");
                        Render();
                    }
                };
                Grid.SetColumn(delete, 2);
                row.Children.Add(delete);
                rows.Children.Add(row);
            }
        }

        string? replacing = null;

        void SaveNow()
        {
            var clean = SavedSessions.CleanName(name.Text);
            if (clean.Length == 0)
            {
                Say("Type a name first.");
                return;
            }
            var chosen = every.IsChecked == true ? windows.Where(App.Current!.Windows.Contains).ToList() : [this];
            var kept = SavedSessions.Keepable(chosen.Select(w => w.Snapshot()));
            if (kept.Count == 0)
            {
                Say("There is no web page to save here.");
                return;
            }
            if (SavedSessions.Find(sessions, clean) != null && replacing != clean)
            {
                replacing = clean;
                save.Content = "Replace it";
                Say($"“{clean}” is already saved. Choose Replace it to save these tabs in its place.");
                return;
            }
            var session = new SavedSession(clean, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), kept);
            if (SavedSessions.With(sessions, session) is not { } next)
            {
                Say($"You can keep {SavedSessions.Max} saved sessions. Delete one first.");
                return;
            }
            if (!Write(next)) return;
            replacing = null;
            save.Content = "Save open tabs";
            name.Text = "";
            Say($"Saved “{clean}”: {SavedSessions.Describe(session)}.");
            Render();
        }

        save.Click += (_, _) => SaveNow();
        name.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            SaveNow();
        };
        name.TextChanged += (_, _) =>
        {
            if (replacing == null || SavedSessions.CleanName(name.Text) == replacing) return;
            replacing = null;
            save.Content = "Save open tabs";
            Say("");
        };
        Render();
        await ShowDialogAsync(dialog);
        if (opening == null) return;
        foreach (var window in opening.Windows) App.Current!.OpenSaved(window);
    }
}
