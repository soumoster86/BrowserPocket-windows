using BrowsePocket.Data;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using VirtualKey = Windows.System.VirtualKey;

namespace BrowsePocket.App;

/// <summary>The lock screen laid over a window while the app is locked (FR-37).</summary>
public sealed partial class LockOverlay : UserControl
{
    private DispatcherQueueTimer? _wait;
    private long _waitUntil;
    private bool _helloOffered;

    public LockOverlay() => InitializeComponent();

    public BrowserWindow? Owner { get; set; }

    /// <summary>Call when the overlay is shown: clears the box, and offers Windows Hello once if that is the user's choice.</summary>
    public async void OnShown()
    {
        PinBox.Password = "";
        Problem.Visibility = Visibility.Collapsed;
        var hello = Engine.Settings.LockMethod == "HELLO" && await LockService.HelloAvailableAsync();
        HelloButton.Visibility = hello ? Visibility.Visible : Visibility.Collapsed;
        Hint.Text = hello ? "Use Windows Hello or enter your PIN to open your tabs." : "Enter your PIN to open your tabs.";
        PinBox.Focus(FocusState.Programmatic);
        if (hello && !_helloOffered && Owner != null)
        {
            // Once per lock: a Windows Hello prompt that keeps coming back would be a nuisance.
            _helloOffered = true;
            await TryHelloAsync();
        }
    }

    /// <summary>Call when the app unlocks.</summary>
    public void OnHidden()
    {
        _helloOffered = false;
        PinBox.Password = "";
        _wait?.Stop();
    }

    private void OnPinKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            OnUnlock(sender, e);
        }
    }

    private async void OnUnlock(object sender, RoutedEventArgs e)
    {
        var pin = PinBox.Password;
        if (pin.Length == 0) return;
        UnlockButton.IsEnabled = PinBox.IsEnabled = false;
        var check = await LockService.VerifyPinAsync(pin);
        PinBox.Password = "";
        switch (check.Result)
        {
            case PinResult.Ok:
                LockService.Unlock();
                break;
            case PinResult.LockedOut:
                StartWait(check.WaitMs);
                return;
            default:
                Say(check.TriesBeforeWait > 0
                    ? $"That PIN isn't right. {check.TriesBeforeWait} {(check.TriesBeforeWait == 1 ? "try" : "tries")} left before a short wait."
                    : "That PIN isn't right.");
                break;
        }
        UnlockButton.IsEnabled = PinBox.IsEnabled = true;
        PinBox.Focus(FocusState.Programmatic);
    }

    private async void OnHello(object sender, RoutedEventArgs e) => await TryHelloAsync();

    private async Task TryHelloAsync()
    {
        if (Owner == null) return;
        if (await LockService.VerifyWithHelloAsync(Owner, "Unlock BrowsePocket")) LockService.Unlock();
        else Say("Windows Hello didn't unlock BrowsePocket. You can use your PIN.");
    }

    private void Say(string text)
    {
        Problem.Text = text;
        Problem.Visibility = Visibility.Visible;
    }

    /// <summary>Too many misses: the PIN box waits, with a countdown.</summary>
    private void StartWait(long milliseconds)
    {
        _waitUntil = Environment.TickCount64 + milliseconds;
        UnlockButton.IsEnabled = PinBox.IsEnabled = false;
        if (_wait == null)
        {
            _wait = DispatcherQueue.CreateTimer();
            _wait.Interval = TimeSpan.FromSeconds(1);
            _wait.IsRepeating = true;
            _wait.Tick += (_, _) => UpdateWait();
        }
        UpdateWait();
        _wait.Start();
    }

    private void UpdateWait()
    {
        var left = (int)Math.Ceiling((_waitUntil - Environment.TickCount64) / 1000.0);
        if (left <= 0)
        {
            _wait?.Stop();
            Problem.Visibility = Visibility.Collapsed;
            UnlockButton.IsEnabled = PinBox.IsEnabled = true;
            PinBox.Focus(FocusState.Programmatic);
            return;
        }
        Say($"Too many wrong PINs. Try again in {(left >= 90 ? $"{(left + 59) / 60} minutes" : $"{left} seconds")}.");
    }
}
