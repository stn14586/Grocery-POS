using System.Net;
using System.Text.Json;
using GroceryPOS.Core;

namespace GroceryPOS.Tests;

public class GoogleSpeechTests
{
    [Fact]
    public void Body_asks_Tamil_then_English_with_item_hints()
    {
        using var d = JsonDocument.Parse(GoogleSpeech.Body(new byte[4], ["seeraga podi", "Oral-B", "seeraga podi", " "]));
        var c = d.RootElement.GetProperty("config");
        Assert.Equal(("ta-IN", "en-IN", 16000), (c.GetProperty("languageCode").GetString(), c.GetProperty("alternativeLanguageCodes")[0].GetString(),
                                                 c.GetProperty("sampleRateHertz").GetInt32()));
        Assert.Equal(2, c.GetProperty("speechContexts")[0].GetProperty("phrases").GetArrayLength());
        Assert.Equal("AAAAAA==", d.RootElement.GetProperty("audio").GetProperty("content").GetString());
    }

    [Fact]
    public void Parse_takes_the_transcript_and_language()
    {
        var h = GoogleSpeech.Parse("""{"results":[{"alternatives":[{"transcript":"சீரக பொடி.","confidence":0.9}],"languageCode":"ta-in"}]}""");
        Assert.Equal(("சீரக பொடி", "ta-in"), (h.Text, h.Language));
        Assert.Null(GoogleSpeech.Parse("{}").Text);
    }

    sealed class Fake(HttpStatusCode code, string body) : HttpMessageHandler
    {
        public string? Url;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        { Url = r.RequestUri!.ToString(); return Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(body) }); }
    }

    [Fact]
    public async Task Bad_key_and_short_audio_are_explained()
    {
        var fake = new Fake(HttpStatusCode.BadRequest, """{"error":{"message":"API key not valid."}}""");
        GoogleSpeech.Handler = fake;
        try
        {
            Assert.Contains("No Google speech key", (await GoogleSpeech.RecognizeAsync(new byte[32000], "", null)).Message);
            Assert.Contains("Heard nothing", (await GoogleSpeech.RecognizeAsync(new byte[100], "k", null)).Message);
            var r = await GoogleSpeech.RecognizeAsync(new byte[32000], "abc", null);
            Assert.Contains("API key not valid", r.Message);
            Assert.StartsWith("https://speech.googleapis.com/v1p1beta1/speech:recognize?key=abc", fake.Url);
        }
        finally { GoogleSpeech.Handler = null; }
    }
}
