using System.Globalization;
using System.Net;
using System.Text.Json;

namespace GroceryPOS.Core;

/// <summary>What an online product database says about a barcode: a suggested name, brand and pack size.</summary>
public sealed record ProductInfo(string Name, string? Brand, double? NetQty, string? Unit);

/// <summary>Info = found; otherwise Message says why not (not listed, no internet ...).</summary>
public sealed record LookupResult(ProductInfo? Info, string Message);

/// <summary>
/// Barcode lookup on Open Food Facts (free, public, no account). Only the barcode number is sent.
/// Many Indian products are listed, many are not; the result is a suggestion to check against the pack.
/// </summary>
public static class ProductLookup
{
    public const string Source = "Open Food Facts";
    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(6);

    /// <summary>For tests and the screen check: answers instead of the internet.</summary>
    public static HttpMessageHandler? Handler { get; set; }

    public static async Task<LookupResult> FindAsync(string raw, CancellationToken ct = default)
    {
        var code = Barcode.Normalise(raw);
        if (code.Length < 8 || !code.All(char.IsAsciiDigit)) return new(null, "Only full barcodes (8 to 14 digits) can be looked up.");
        if (Barcode.IsMisread(code)) return new(null, "The barcode's check digit is wrong - rescan it.");
        using var http = new HttpClient(Handler ?? new HttpClientHandler(), disposeHandler: Handler == null) { Timeout = Timeout };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("GroceryPOS/1.0 (desktop billing app)");
        try
        {
            using var resp = await http.GetAsync(
                $"https://world.openfoodfacts.org/api/v2/product/{code}.json?fields=product_name,product_name_en,brands,quantity,product_quantity,product_quantity_unit", ct);
            if (resp.StatusCode == HttpStatusCode.NotFound) return new(null, $"Not listed on {Source} - type the details from the pack.");
            if (!resp.IsSuccessStatusCode) return new(null, $"{Source} did not answer ({(int)resp.StatusCode}) - type the details.");
            var info = Parse(await resp.Content.ReadAsStringAsync(ct));
            return info == null ? new(null, $"Not listed on {Source} - type the details from the pack.")
                                : new(info, $"Found on {Source} - check it against the pack.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new(null, "No answer from the internet in time - type the details."); }
        catch (HttpRequestException) { return new(null, "No internet - type the details from the pack."); }
    }

    /// <summary>Reads an Open Food Facts product reply. Null when it has no product name.</summary>
    public static ProductInfo? Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!root.TryGetProperty("status", out var st) || st.ValueKind != JsonValueKind.Number || st.GetInt32() != 1) return null;
        if (!root.TryGetProperty("product", out var p) || p.ValueKind != JsonValueKind.Object) return null;
        string? Str(string k) => p.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String && v.GetString()!.Trim() is { Length: > 0 } s ? s : null;

        var name = Str("product_name_en") ?? Str("product_name");
        if (name == null) return null;
        var brand = Str("brands")?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        brand = brand == null ? null : Tidy(brand);
        name = Tidy(name);

        // size: product_quantity (number or text) in g / ml is the reliable one
        double? qty = null; string? unit = null;
        if (p.TryGetProperty("product_quantity", out var pq))
            qty = pq.ValueKind == JsonValueKind.Number ? pq.GetDouble()
                : pq.ValueKind == JsonValueKind.String && double.TryParse(pq.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
        var u = Str("product_quantity_unit")?.ToLowerInvariant();
        if (qty is > 0 && u is "g" or "ml")
        {
            unit = u;
            if (qty >= 1000) { qty /= 1000; unit = u == "g" ? "kg" : "l"; }
            qty = Math.Round(qty.Value, 3);
        }
        else qty = null;

        // a shelf name: brand first, then the size, like "Kissan Tomato Ketchup 1.2kg"
        var full = name;
        if (brand != null && !name.Contains(brand, StringComparison.OrdinalIgnoreCase)) full = brand + " " + full;
        if (qty != null && !name.Any(char.IsAsciiDigit)) full += " " + qty.Value.ToString("0.###", CultureInfo.InvariantCulture) + unit;
        return new ProductInfo(full.Length > 80 ? full[..80].TrimEnd() : full, brand, qty, unit);
    }

    /// <summary>"maggi" / "TOMATO KETCHUP" become "Maggi" / "Tomato Ketchup"; mixed case is kept as written.</summary>
    static string Tidy(string s)
    {
        s = string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        bool oneCase = s == s.ToLowerInvariant() || s == s.ToUpperInvariant();
        return oneCase ? CultureInfo.InvariantCulture.TextInfo.ToTitleCase(s.ToLowerInvariant()) : s;
    }
}
