using BrowsePocket.Ai;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace BrowsePocket.App;

/// <summary>
/// The optional AI actions on a page (FR-36): summarise, ask a question, explain a selection. Each one tells
/// the person what it sends before anything leaves the PC (once, the first time, they agree to the notice),
/// uses only their own OpenAI key, and is never offered in a private window.
/// </summary>
public sealed partial class BrowserWindow
{
    private CancellationTokenSource? _aiCancel;
    private Func<Task<AiPrompt>>? _aiBuild;

    /// <summary>AI is offered when a key is saved, and never in a private window.</summary>
    public bool AiAvailable => !IsPrivate && Engine.Ai.HasKey;

    private void OnAiSummarise(object sender, RoutedEventArgs e) => _ = SummarisePageAsync();

    private void OnAiAsk(object sender, RoutedEventArgs e) => _ = AskPageAsync();

    public Task SummarisePageAsync()
    {
        if (_current is not { } tab || !AiAvailable) return Task.CompletedTask;
        return RunAiAsync(async () => AiPrompts.Summarise(await tab.PageTextAsync(), tab.Title));
    }

    public async Task AskPageAsync()
    {
        if (_current is not { } tab || !AiAvailable) return;
        var box = new TextBox { PlaceholderText = "For example: what does this page say about prices?", AcceptsReturn = false, MaxLength = AiPrompts.MaxQuestion, MinWidth = 380 };
        var dialog = new ContentDialog { Title = "Ask about this page", Content = box, PrimaryButtonText = "Ask", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary };
        if (await ShowDialogAsync(dialog) != ContentDialogResult.Primary || string.IsNullOrWhiteSpace(box.Text)) return;
        var question = box.Text;
        await RunAiAsync(async () => AiPrompts.Ask(await tab.PageTextAsync(), tab.Title, question));
    }

    public Task ExplainAsync(string selection, string pageTitle)
    {
        if (!AiAvailable) return Task.CompletedTask;
        return RunAiAsync(() => Task.FromResult(AiPrompts.Explain(selection, pageTitle)));
    }

    /// <summary>Builds the request, asks for consent the first time, shows progress, then the answer or a plain error.</summary>
    private async Task RunAiAsync(Func<Task<AiPrompt>> build)
    {
        _aiCancel?.Cancel();
        var cancel = _aiCancel = new CancellationTokenSource();
        _aiBuild = build;
        ShowAiPanel("AI", "", busy: true);
        try
        {
            var prompt = await build();
            if (cancel.IsCancellationRequested) return;
            ShowAiPanel(prompt.Title, prompt.Sends, busy: true);
            if (!Engine.Ai.Consented && !await ConsentToAiAsync(prompt))
            {
                CloseAiPanel();
                return;
            }
            var answer = await Engine.Ai.AskAsync(prompt.System, prompt.User, prompt.MaxTokens, cancel: cancel.Token);
            if (cancel.IsCancellationRequested) return;
            AiResult.Text = answer;
            AiNote.Text = (prompt.Truncated ? AiPrompts.TruncatedNote + " " : "") + "Written by AI. Check it before relying on it.";
            FinishAiPanel(failed: false);
        }
        catch (AiException ex)
        {
            if (cancel.IsCancellationRequested) return;
            AiError.Text = ex.Message;
            AiError.Visibility = Visibility.Visible;
            AiNote.Text = "";
            FinishAiPanel(failed: true);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task<bool> ConsentToAiAsync(AiPrompt prompt)
    {
        var accepted = await ConfirmAsync("Use AI on this page?",
            prompt.Sends + "\n\nIt goes straight to OpenAI using your own key, and only when you choose an AI action. " +
            "OpenAI handles it under its own terms, and usage is billed to your OpenAI account. SouMoster never receives it. This notice appears once.",
            "Send to OpenAI", "Cancel");
        if (accepted) Engine.Ai.Consented = true;
        return accepted;
    }

    private void ShowAiPanel(string title, string sends, bool busy)
    {
        AiTitle.Text = title;
        AiSends.Text = sends.Length > 0 ? "Sent to OpenAI: " + sends : "";
        AiResult.Text = "";
        AiError.Visibility = Visibility.Collapsed;
        AiNote.Text = "";
        AiBusy.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        AiCopy.Visibility = AiRetry.Visibility = Visibility.Collapsed;
        AiPanel.Visibility = Visibility.Visible;
    }

    private void FinishAiPanel(bool failed)
    {
        AiBusy.Visibility = Visibility.Collapsed;
        AiCopy.Visibility = failed ? Visibility.Collapsed : Visibility.Visible;
        AiRetry.Visibility = Visibility.Visible;
    }

    private void CloseAiPanel()
    {
        _aiCancel?.Cancel();
        _aiCancel = null;
        AiPanel.Visibility = Visibility.Collapsed;
        AiResult.Text = "";
    }

    private void OnAiClose(object sender, RoutedEventArgs e) => CloseAiPanel();

    private void OnAiRetry(object sender, RoutedEventArgs e)
    {
        if (_aiBuild != null) _ = RunAiAsync(_aiBuild);
    }

    private void OnAiCopy(object sender, RoutedEventArgs e)
    {
        var data = new DataPackage();
        data.SetText(AiResult.Text);
        Clipboard.SetContent(data);
        ShowNote("Copied");
    }
}
