using BrowsePocket.Data;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace BrowsePocket.App;

/// <summary>The dialogs for setting up and changing the app lock's PIN (FR-37).</summary>
public static class LockDialogs
{
    /// <summary>Asks for a new PIN twice. Returns it, or null when the user cancels.</summary>
    public static async Task<string?> AskNewPinAsync(BrowserWindow window, string title)
    {
        var first = new PasswordBox { Header = $"New PIN ({PinLock.MinLength} to {PinLock.MaxLength} characters)", MaxLength = PinLock.MaxLength };
        var second = new PasswordBox { Header = "Enter it again", MaxLength = PinLock.MaxLength };
        var problem = new TextBlock { Foreground = window.ThemeBrush("PocketPrimary"), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        var hint = new TextBlock
        {
            Text = "The PIN stays on this PC as a salted hash. It can't be recovered: if you forget it, you'll need to clear BrowsePocket's data to open the app again.",
            TextWrapping = TextWrapping.Wrap, Opacity = 0.75, FontSize = 12,
        };
        var panel = new StackPanel { Spacing = 10, MinWidth = 340 };
        panel.Children.Add(first);
        panel.Children.Add(second);
        panel.Children.Add(problem);
        panel.Children.Add(hint);
        var dialog = new ContentDialog { Title = title, Content = panel, PrimaryButtonText = "Save PIN", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            string? error = !PinLock.IsValidFormat(first.Password) ? $"Use {PinLock.MinLength} to {PinLock.MaxLength} characters."
                : first.Password != second.Password ? "The two PINs don't match."
                : null;
            if (error == null) return;
            args.Cancel = true;
            problem.Text = error;
            problem.Visibility = Visibility.Visible;
        };
        return await window.ShowDialogAsync(dialog) == ContentDialogResult.Primary ? first.Password : null;
    }

    /// <summary>Asks for the current PIN and checks it, with the same waits as the lock screen. True when it was right.</summary>
    public static async Task<bool> AskCurrentPinAsync(BrowserWindow window, string title, string message)
    {
        var box = new PasswordBox { Header = "PIN", MaxLength = PinLock.MaxLength };
        var problem = new TextBlock { Foreground = window.ThemeBrush("PocketPrimary"), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        var panel = new StackPanel { Spacing = 10, MinWidth = 340 };
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(box);
        panel.Children.Add(problem);
        var dialog = new ContentDialog { Title = title, Content = panel, PrimaryButtonText = "Continue", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary };
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                var check = await LockService.VerifyPinAsync(box.Password);
                if (check.Result == PinResult.Ok) return;
                args.Cancel = true;
                box.Password = "";
                problem.Text = check.Result == PinResult.LockedOut
                    ? $"Too many wrong PINs. Try again in {Math.Max(1, (check.WaitMs + 999) / 1000)} seconds."
                    : "That PIN isn't right.";
                problem.Visibility = Visibility.Visible;
            }
            finally
            {
                deferral.Complete();
            }
        };
        return await window.ShowDialogAsync(dialog) == ContentDialogResult.Primary;
    }
}
