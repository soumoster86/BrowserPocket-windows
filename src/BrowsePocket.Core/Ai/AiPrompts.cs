namespace BrowsePocket.Ai;

/// <summary>What one AI action asks for: the instructions, the material, and how long an answer may be.</summary>
public sealed record AiPrompt(string System, string User, int MaxTokens, string Title, string Sends, bool Truncated);

/// <summary>
/// The three page actions (FR-36), worded as in the Android app: summarise a page, answer a question about it,
/// explain a selected passage. Page text is always marked as untrusted data, and what each action sends is
/// said in plain words before anything leaves the PC.
/// </summary>
public static class AiPrompts
{
    public const int MaxQuestion = 500;
    public const int MaxSelection = 6_000;
    public const int MinPageText = 40;

    private const string SendsPage = "The text of this page and its title go to OpenAI with your key.";

    public static AiPrompt Summarise(string pageText, string title)
    {
        var fit = PageText(pageText);
        return new AiPrompt(
            System: $"You summarise web pages for a reader. {AiText.Untrusted}",
            User: $"Summarise this page titled \"{AiText.OneLine(title, 200)}\" in at most five short bullet points, then one sentence on who it is useful for.\n\n{AiText.Document(fit.Text)}",
            MaxTokens: 500, Title: "Summary", Sends: SendsPage, Truncated: fit.Truncated);
    }

    public static AiPrompt Ask(string pageText, string title, string question)
    {
        var fit = PageText(pageText);
        var asked = question.Trim();
        if (asked.Length == 0) throw new AiException("Type a question first.");
        if (asked.Length > MaxQuestion) asked = asked[..MaxQuestion];
        return new AiPrompt(
            System: $"You answer questions about one web page. Answer only from the page; when it does not say, reply that the page does not say. {AiText.Untrusted}",
            User: $"Page title: {AiText.OneLine(title, 200)}\n\n{AiText.Document(fit.Text)}\n\nQuestion: {asked}",
            MaxTokens: 600, Title: AiText.OneLine(question, 60), Sends: SendsPage + " So does your question.", Truncated: fit.Truncated);
    }

    public static AiPrompt Explain(string selection, string pageTitle)
    {
        var text = selection.Trim();
        if (text.Length == 0) throw new AiException("Select some text on the page first.");
        var fit = AiText.FitTo(text, MaxSelection);
        return new AiPrompt(
            System: $"You explain passages from web pages in plain words for a curious reader. Define jargon, give context, and keep it under 150 words. {AiText.Untrusted}",
            User: $"The passage comes from a page titled \"{AiText.OneLine(pageTitle, 200)}\". Explain it.\n\n{AiText.Document(fit.Text)}",
            MaxTokens: 400, Title: "Explanation", Sends: "The text you selected and the page's title go to OpenAI with your key.", Truncated: fit.Truncated);
    }

    private static AiText.Fit PageText(string text)
    {
        var trimmed = (text ?? "").Trim();
        if (trimmed.Length < MinPageText) throw new AiException("This page has too little text to work with.");
        return AiText.FitTo(trimmed);
    }

    public const string TruncatedNote = "The page was long, so only its first part was sent.";
}
