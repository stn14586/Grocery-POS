using System.Globalization;
using System.Speech.Recognition;
using GroceryPOS.Core;

namespace GroceryPOS.App;

/// <summary>
/// Voice search for billing (F6): listens once on the Windows default microphone (the Bluetooth headset when it is
/// connected) for one of the shop's item names. Offline: Windows' own English recogniser, nothing leaves the PC.
/// The microphone is open only while listening.
/// </summary>
sealed class VoiceSearch : IDisposable
{
    SpeechRecognitionEngine? _engine;
    string _loadedKey = "";
    Dictionary<string, List<long>> _phrases = new();
    public bool Listening { get; private set; }

    /// <summary>Heard: the phrase and its confidence (0..1), or null phrase with a reason (silence, not understood, error).</summary>
    public event Action<string?, float, string>? Heard;

    /// <summary>Lowest confidence taken. Below it the biller is asked to say it again.</summary>
    public const float MinConfidence = 0.45f;
    /// <summary>A rejected hearing at least this sure is offered as a guess (shown in the list, Enter confirms).</summary>
    public const float MinGuess = 0.05f;
    (string Text, float Confidence)? _guess;

    /// <summary>Builds the engine and the item-name grammar (again only when the items changed). Throws when no recogniser.</summary>
    public void Prepare()
    {
        Dictionary<string, List<long>> phrases;
        string key;
        using (var con = Db.Connect())
        {
            key = Convert.ToString(Db.Scalar(con, "SELECT COUNT(*) || '-' || COALESCE(MAX(id),0) || '-' || COALESCE(SUM(LENGTH(name)),0) FROM items WHERE active=1"))!;
            phrases = key == _loadedKey ? _phrases : ItemVoice.Phrases(con);
        }
        if (_engine == null)
        {
            var info = SpeechRecognitionEngine.InstalledRecognizers().FirstOrDefault(r => r.Culture.Name == "en-IN")
                    ?? SpeechRecognitionEngine.InstalledRecognizers().FirstOrDefault(r => r.Culture.TwoLetterISOLanguageName == "en")
                    ?? throw new InvalidOperationException("Windows has no English speech recogniser installed.");
            _engine = new SpeechRecognitionEngine(info);
            _engine.InitialSilenceTimeout = TimeSpan.FromSeconds(5);
            _engine.BabbleTimeout = TimeSpan.FromSeconds(4);
            _engine.EndSilenceTimeout = TimeSpan.FromMilliseconds(500);
            // rejected = heard speech but not sure enough of any phrase: keep its best guess to offer for confirming
            _engine.SpeechRecognitionRejected += (_, e) =>
                _guess = e.Result?.Alternates.Where(a => !string.IsNullOrEmpty(a.Text)).OrderByDescending(a => a.Confidence).FirstOrDefault() is { } a
                         ? (a.Text, a.Confidence) : null;
            _engine.RecognizeCompleted += (_, e) =>
            {
                Listening = false;
                var guess = _guess; _guess = null;
                if (e.Error != null) Heard?.Invoke(null, 0, "Microphone problem: " + e.Error.Message);
                else if (e.Result != null) Heard?.Invoke(e.Result.Text, e.Result.Confidence, "");
                else if (guess is { } g && g.Confidence >= MinGuess) Heard?.Invoke(g.Text, g.Confidence, "guess");
                else if (e.InitialSilenceTimeout) Heard?.Invoke(null, 0, "Heard nothing - press F6 and say the item name");
                else Heard?.Invoke(null, 0, "Did not catch that - press F6 and say it again (or just one word of the name)");
            };
        }
        if (key != _loadedKey)
        {
            _engine.UnloadAllGrammars();
            if (phrases.Count > 0)
            {
                var gb = new GrammarBuilder(new Choices(phrases.Keys.ToArray())) { Culture = _engine.RecognizerInfo.Culture };
                _engine.LoadGrammar(new Grammar(gb) { Name = "items" });
            }
            _phrases = phrases; _loadedKey = key;
        }
    }

    public int PhraseCount => _phrases.Count;

    /// <summary>Starts listening on the default microphone; Heard fires once.</summary>
    public void Listen()
    {
        if (Listening) return;
        Prepare();
        if (_phrases.Count == 0) throw new InvalidOperationException("No items to listen for yet.");
        if (waveInGetNumDevs() == 0) throw new InvalidOperationException(NoMic);
        try { _engine!.SetInputToDefaultAudioDevice(); }
        catch (InvalidOperationException) { throw new InvalidOperationException(NoMic); }
        Listening = true;
        _engine.RecognizeAsync(RecognizeMode.Single);
    }

    /// <summary>For the screen check: recognise a recorded .wav instead of the microphone (same grammar, same engine).</summary>
    public RecognitionResult? RecogniseFile(string wav)
    {
        Prepare();
        _engine!.SetInputToWaveFile(wav);
        try { return _engine.Recognize(); }
        finally { _engine.SetInputToNull(); }
    }

    internal const string NoMic = "no microphone connected - switch on the Bluetooth headset (or connect it in Bluetooth settings), then press F6 again";

    /// <summary>Number of microphones Windows offers to desktop programs (0 = headset off / disconnected).</summary>
    [System.Runtime.InteropServices.DllImport("winmm.dll")]
    static extern int waveInGetNumDevs();
    internal static int MicCount() => waveInGetNumDevs();

    public void Stop() { if (Listening) _engine?.RecognizeAsyncCancel(); }

    public void Dispose() { try { _engine?.RecognizeAsyncCancel(); } catch { } _engine?.Dispose(); _engine = null; }
}

/// <summary>
/// Free dictation (F6 in the counter's New item box): a new product's name is not in the item list yet, so it is
/// written down as heard with Windows' offline English dictation. The biller checks and corrects the text.
/// </summary>
sealed class VoiceDictation : IDisposable
{
    SpeechRecognitionEngine? _engine;
    public bool Listening { get; private set; }
    /// <summary>The words heard (null + reason when nothing).</summary>
    public event Action<string?, string>? Heard;

    void Prepare()
    {
        if (_engine != null) return;
        var info = SpeechRecognitionEngine.InstalledRecognizers().FirstOrDefault(r => r.Culture.Name == "en-IN")
                ?? SpeechRecognitionEngine.InstalledRecognizers().FirstOrDefault(r => r.Culture.TwoLetterISOLanguageName == "en")
                ?? throw new InvalidOperationException("Windows has no English speech recogniser installed.");
        _engine = new SpeechRecognitionEngine(info)
        {
            InitialSilenceTimeout = TimeSpan.FromSeconds(5), BabbleTimeout = TimeSpan.FromSeconds(8), EndSilenceTimeout = TimeSpan.FromMilliseconds(700),
        };
        _engine.LoadGrammar(new DictationGrammar { Name = "dictation" });
        _engine.RecognizeCompleted += (_, e) =>
        {
            Listening = false;
            if (e.Error != null) Heard?.Invoke(null, "Microphone problem: " + e.Error.Message);
            else if (e.Result is { Text.Length: > 0 } r) Heard?.Invoke(r.Text, "");
            else if (e.InitialSilenceTimeout) Heard?.Invoke(null, "Heard nothing - press F6 and say the name");
            else Heard?.Invoke(null, "Did not catch that - press F6 and say it again, or type it");
        };
    }

    public void Listen()
    {
        if (Listening) return;
        Prepare();
        if (VoiceSearch.MicCount() == 0) throw new InvalidOperationException(VoiceSearch.NoMic);
        try { _engine!.SetInputToDefaultAudioDevice(); }
        catch (InvalidOperationException) { throw new InvalidOperationException(VoiceSearch.NoMic); }
        Listening = true;
        _engine.RecognizeAsync(RecognizeMode.Single);
    }

    /// <summary>For the screen check: dictate from a recorded .wav.</summary>
    public string? DictateFile(string wav)
    {
        Prepare();
        _engine!.SetInputToWaveFile(wav);
        try { return _engine.Recognize()?.Text; }
        finally { _engine.SetInputToNull(); }
    }

    public void Stop() { if (Listening) _engine?.RecognizeAsyncCancel(); }
    public void Dispose() { try { _engine?.RecognizeAsyncCancel(); } catch { } _engine?.Dispose(); _engine = null; }
}
