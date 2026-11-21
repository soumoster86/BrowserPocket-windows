using BrowsePocket.Data;

namespace BrowsePocket.Ai;

/// <summary>Encrypts a secret so only this Windows user can read it back (DPAPI in the app, a fake in tests).</summary>
public interface ISecretProtector
{
    /// <summary>Text safe to keep in a file.</summary>
    string Protect(string secret);

    /// <summary>The secret, or null when it can't be read (another user, another PC, a damaged file).</summary>
    string? Unprotect(string protectedText);
}

/// <summary>What is kept in ai.json: never the key itself, only its encrypted form.</summary>
public sealed class AiSettings
{
    public string Model { get; set; } = OpenAiClient.DefaultModel;
    public string KeyBlob { get; set; } = "";
    /// <summary>The last characters of the saved key, so people can tell which one it is.</summary>
    public string KeyEnding { get; set; } = "";
    /// <summary>Whether the one-time explanation of what gets sent has been accepted.</summary>
    public bool Consented { get; set; }
}

/// <summary>
/// The user's own OpenAI key and the calls made with it (FR-36). AI stays off until a key is saved. The
/// key is kept only in its DPAPI-encrypted form in its own file, which no backup includes.
/// </summary>
public sealed class AiAccount(JsonStore<AiSettings> store, ISecretProtector protector, OpenAiClient client)
{
    private AiSettings _settings = store.Load();

    public bool HasKey => _settings.KeyBlob.Length > 0;

    public string Model => string.IsNullOrWhiteSpace(_settings.Model) ? OpenAiClient.DefaultModel : _settings.Model;

    public string KeyEnding => _settings.KeyEnding;

    public bool Consented
    {
        get => _settings.Consented;
        set
        {
            _settings.Consented = value;
            Persist();
        }
    }

    /// <summary>A blank <paramref name="key"/> keeps the saved one, so the model can change on its own.</summary>
    public void Save(string key, string model)
    {
        var cleaned = new string((key ?? "").Where(c => !char.IsWhiteSpace(c)).ToArray());
        if (cleaned.Length > 0) OpenAiClient.CheckedKey(cleaned);
        _settings.Model = OpenAiClient.CheckedModel(model);
        if (cleaned.Length > 0)
        {
            _settings.KeyBlob = protector.Protect(cleaned);
            _settings.KeyEnding = cleaned.Length > 4 ? cleaned[^4..] : cleaned;
        }
        Persist();
    }

    public void Remove()
    {
        _settings = new AiSettings();
        Persist();
    }

    /// <summary>Checks a typed key, or the saved one when the field is blank.</summary>
    public Task<string> TestAsync(string typedKey, string model, CancellationToken cancel = default) =>
        client.TestKeyAsync(string.IsNullOrWhiteSpace(typedKey) ? SavedKeyOrThrow() : typedKey, model, cancel);

    public Task<string> AskAsync(string system, string user, int maxTokens, bool jsonMode = false, CancellationToken cancel = default) =>
        client.ChatAsync(SavedKeyOrThrow(), Model, system, user, maxTokens, jsonMode, cancel);

    private string SavedKeyOrThrow()
    {
        if (!HasKey) throw new AiException("Add an OpenAI API key in Settings.");
        var key = protector.Unprotect(_settings.KeyBlob);
        if (key != null) return key;
        // The encrypted copy belongs to another Windows user or PC and can never be read here.
        Remove();
        throw new AiException("The saved key can't be read on this PC. Add it again in Settings.");
    }

    private void Persist()
    {
        try
        {
            store.Save(_settings);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new AiException("BrowsePocket couldn't save the AI settings: " + e.Message);
        }
    }
}
