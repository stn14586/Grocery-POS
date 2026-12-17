using System.Net;
using System.Text;
using System.Text.Json;

namespace GroceryPOS.Core;

/// <summary>What Google heard: the text (Tamil script or English) and its language, or why not.</summary>
public sealed record SpeechHeard(string? Text, string? Language, string Message);

/// <summary>
/// Google Cloud Speech-to-Text (online), used when the shop has put its own API key in Settings: Tamil (ta-IN) with
/// Indian English as the second language, so a name said either way comes back as written. Only the recording of the
/// spoken name is sent (16 kHz mono, a few seconds), with the shop's item names as hints. The key is the shop's own.
/// </summary>
public static class GoogleSpeech
{
    public const string Primary = "ta-IN", Second = "en-IN";
    const string Url = "https://speech.googleapis.com/v1p1beta1/speech:recognize?key=";

    /// <summary>For tests and the screen check: answers instead of Google.</summary>
    public static HttpMessageHandler? Handler { get; set; }

    /// <summary>The request body: 16-bit 16 kHz mono PCM, Tamil first, English second, item names as hints.</summary>
    public static string Body(byte[] pcm, IEnumerable<string>? hints)
    {
        var phrases = (hints ?? []).Where(h => !string.IsNullOrWhiteSpace(h)).Select(h => h.Trim()).Distinct()
                                    .Where(h => h.Length <= 100).Take(500).ToArray();
        var config = new Dictionary<string, object>
        {
            ["encoding"] = "LINEAR16", ["sampleRateHertz"] = 16000, ["audioChannelCount"] = 1,
            ["languageCode"] = Primary, ["alternativeLanguageCodes"] = new[] { Second },
            ["maxAlternatives"] = 1, ["profanityFilter"] = false, ["model"] = "default",
        };
        if (phrases.Length > 0) config["speechContexts"] = new[] { new { phrases, boost = 10 } };
        return JsonSerializer.Serialize(new { config, audio = new { content = Convert.ToBase64String(pcm) } });
    }

    /// <summary>Reads Google's reply: the first transcript and its language.</summary>
    public static SpeechHeard Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array)
            foreach (var r in results.EnumerateArray())
                if (r.TryGetProperty("alternatives", out var alts) && alts.GetArrayLength() > 0 &&
                    alts[0].TryGetProperty("transcript", out var t) && t.GetString() is { } text && text.Trim().Length > 0)
                {
                    var lang = r.TryGetProperty("languageCode", out var l) ? l.GetString() : null;
                    return new SpeechHeard(text.Trim().TrimEnd('.', '।').Trim(), lang, "");
                }
        return new SpeechHeard(null, null, "Did not catch that - press F6 and say it again");
    }

    public static async Task<SpeechHeard> RecognizeAsync(byte[] pcm, string key, IEnumerable<string>? hints, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(key)) return new(null, null, "No Google speech key in Settings (F12)");
        if (pcm.Length < 16000) return new(null, null, "Heard nothing - press F6 and say the name");      // under half a second
        using var http = new HttpClient(Handler ?? new HttpClientHandler(), disposeHandler: Handler == null) { Timeout = TimeSpan.FromSeconds(12) };
        try
        {
            using var content = new StringContent(Body(pcm, hints), Encoding.UTF8, "application/json");
            using var resp = await http.PostAsync(Url + Uri.EscapeDataString(key.Trim()), content, ct);
            var json = await resp.Content.ReadAsStringAsync(ct);
            if (resp.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
                return new(null, null, "Google refused the key - check the Google speech key in Settings (F12) " + ErrorText(json));
            if (!resp.IsSuccessStatusCode) return new(null, null, $"Google speech did not answer ({(int)resp.StatusCode}) - type it");
            return Parse(json);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new(null, null, "No answer from Google in time - type it"); }
        catch (HttpRequestException) { return new(null, null, "No internet - type it"); }
    }

    static string ErrorText(string json)
    {
        try
        {
            using var d = JsonDocument.Parse(json);
            return d.RootElement.TryGetProperty("error", out var e) && e.TryGetProperty("message", out var m) ? $"({m.GetString()})" : "";
        }
        catch { return ""; }
    }
}
