using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Media.SpeechSynthesis;

namespace BrowsePocket.App;

/// <summary>
/// Read aloud (FR-23): speaks a page one paragraph at a time with the voices installed in Windows (on this PC; the text
/// is never sent anywhere). The next paragraph is prepared while the current one plays, so there is no gap between them.
/// One reading at a time for the whole app: starting another stops the first.
/// </summary>
public sealed class ReadAloud
{
    public static ReadAloud Instance { get; } = new();

    private ReadAloud() { }

    private SpeechSynthesizer? _synth;
    private MediaPlayer? _player;
    private CancellationTokenSource? _cancel;
    private IReadOnlyList<string> _pieces = [];
    private string? _lang;

    /// <summary>The window that started the reading, which shows its controls.</summary>
    public object? Owner { get; private set; }

    public bool Active { get; private set; }
    public bool Paused { get; private set; }
    public int Index { get; private set; }
    public int Count => _pieces.Count;

    /// <summary>Set when the voice failed; the controls show it and the reading ends.</summary>
    public string? Problem { get; private set; }

    /// <summary>Raised on the UI thread whenever the state or the position changes.</summary>
    public event Action? Changed;

    /// <summary>The voices Windows has, by language then name.</summary>
    public static IReadOnlyList<VoiceInformation> Voices
    {
        get
        {
            try
            {
                return SpeechSynthesizer.AllVoices.OrderBy(v => v.Language, StringComparer.OrdinalIgnoreCase).ThenBy(v => v.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException)
            {
                return [];
            }
        }
    }

    /// <summary>The voice for a reading: the one chosen in Settings, else one that speaks the page's language, else Windows' default.</summary>
    public static VoiceInformation? PickVoice(string? chosenId, string? pageLanguage)
    {
        var voices = Voices;
        if (voices.Count == 0) return null;
        if (!string.IsNullOrEmpty(chosenId) && voices.FirstOrDefault(v => v.Id == chosenId) is { } chosen) return chosen;
        var language = (pageLanguage ?? "").Split('-', '_')[0].Trim();
        if (language.Length >= 2)
        {
            var defaultVoice = SpeechSynthesizer.DefaultVoice;
            if (defaultVoice.Language.StartsWith(language, StringComparison.OrdinalIgnoreCase)) return defaultVoice;
            if (voices.FirstOrDefault(v => v.Language.StartsWith(language, StringComparison.OrdinalIgnoreCase)) is { } match) return match;
        }
        return SpeechSynthesizer.DefaultVoice;
    }

    /// <summary>Starts reading <paramref name="pieces"/> from the first (stopping any reading already going).</summary>
    public void Start(object owner, IReadOnlyList<string> pieces, string? pageLanguage)
    {
        Stop();
        if (pieces.Count == 0) return;
        Owner = owner;
        _pieces = pieces;
        _lang = pageLanguage;
        Problem = null;
        Active = true;
        Paused = false;
        Index = 0;
        Changed?.Invoke();
        RunFrom(0);
    }

    public void Stop()
    {
        var was = Active;
        _cancel?.Cancel();
        _cancel = null;
        DisposePlayer();
        Active = false;
        Paused = false;
        if (was || Owner != null)
        {
            Owner = null;
            Changed?.Invoke();
        }
    }

    public void Pause()
    {
        if (!Active || Paused) return;
        Paused = true;
        _player?.Pause();
        Changed?.Invoke();
    }

    public void Resume()
    {
        if (!Active || !Paused) return;
        Paused = false;
        _player?.Play();
        Changed?.Invoke();
    }

    public void TogglePause()
    {
        if (Paused) Resume();
        else Pause();
    }

    /// <summary>Moves by whole paragraphs; past either end it does nothing. Reading goes on from there.</summary>
    public void Skip(int by)
    {
        if (!Active) return;
        var target = Math.Clamp(Index + by, 0, _pieces.Count - 1);
        if (target == Index && by < 0) { RunFrom(Index); return; }
        if (target == Index) return;
        Paused = false;
        RunFrom(target);
    }

    private void RunFrom(int start)
    {
        _cancel?.Cancel();
        DisposePlayer();
        var cancel = _cancel = new CancellationTokenSource();
        _ = RunAsync(start, cancel.Token);
    }

    private void DisposePlayer()
    {
        var player = _player;
        _player = null;
        if (player == null) return;
        try
        {
            player.Pause();
            player.Dispose();
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or ObjectDisposedException)
        {
            Engine.Log($"Read aloud player cleanup: {e.Message}");
        }
    }

    private async Task RunAsync(int start, CancellationToken cancel)
    {
        try
        {
            _synth ??= new SpeechSynthesizer();
            if (PickVoice(Engine.Settings.ReadAloudVoice, _lang) is { } voice) _synth.Voice = voice;
            Task<SpeechSynthesisStream>? upcoming = null;
            for (var i = start; i < _pieces.Count && !cancel.IsCancellationRequested; i++)
            {
                Index = i;
                Changed?.Invoke();
                _synth.Options.SpeakingRate = Math.Clamp(Engine.Settings.ReadAloudRate, 0.5, 2.5);
                var stream = await (upcoming ?? Synthesize(i));
                if (cancel.IsCancellationRequested) { stream.Dispose(); return; }
                upcoming = i + 1 < _pieces.Count ? Synthesize(i + 1) : null;
                await PlayAsync(stream, cancel);
            }
            if (!cancel.IsCancellationRequested) Stop();
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or OperationCanceledException or ArgumentException)
        {
            if (cancel.IsCancellationRequested) return;
            Engine.Log($"Read aloud failed: {e.Message}");
            Problem = "Windows couldn't speak this with the chosen voice. Pick another voice in Settings.";
            Active = false;
            Paused = false;
            DisposePlayer();
            Changed?.Invoke();
        }
    }

    private Task<SpeechSynthesisStream> Synthesize(int index) => _synth!.SynthesizeTextToStreamAsync(_pieces[index]).AsTask();

    private async Task PlayAsync(SpeechSynthesisStream stream, CancellationToken cancel)
    {
        var player = new MediaPlayer { AutoPlay = false };
        // Reading aloud isn't media to hand to the system's media keys and overlay.
        player.CommandManager.IsEnabled = false;
        var done = new TaskCompletionSource();
        player.MediaEnded += (_, _) => done.TrySetResult();
        player.MediaFailed += (_, e) => done.TrySetException(new InvalidOperationException(e.ErrorMessage));
        using var registration = cancel.Register(() => done.TrySetCanceled());
        _player = player;
        player.Source = MediaSource.CreateFromStream(stream, stream.ContentType);
        if (!Paused) player.Play();
        try
        {
            await done.Task;
        }
        finally
        {
            if (_player == player) _player = null;
            player.Dispose();
            stream.Dispose();
        }
    }
}
