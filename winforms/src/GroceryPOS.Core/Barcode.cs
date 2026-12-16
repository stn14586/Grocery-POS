namespace GroceryPOS.Core;

/// <summary>EAN/UPC check digits and weighing-scale labels (same rules as app/barcode.py).</summary>
public static class Barcode
{
    static readonly string[] ScalePrefixes = { "21", "22", "23", "24", "25", "26", "27", "28", "29" };

    /// <summary>Check digit for a GTIN body (all digits except the last).</summary>
    public static int EanCheckDigit(string body)
    {
        int total = 0;
        for (int i = 0; i < body.Length; i++)
        {
            int d = body[body.Length - 1 - i] - '0';
            total += d * (i % 2 == 0 ? 3 : 1); // 3,1,3,1... from the rightmost body digit
        }
        return (10 - total % 10) % 10;
    }

    static bool AllDigits(string s) => s.Length > 0 && s.All(char.IsAsciiDigit);

    /// <summary>True for a valid EAN-8, UPC-A (12), EAN-13 or GTIN-14.</summary>
    public static bool IsValidGtin(string code) =>
        AllDigits(code) && code.Length is 8 or 12 or 13 or 14
        && EanCheckDigit(code[..^1]) == code[^1] - '0';

    /// <summary>Looks like a GTIN (8/12/13/14 digits) but the check digit is wrong: a misread.</summary>
    public static bool IsMisread(string code) =>
        AllDigits(code) && code.Length is 8 or 12 or 13 or 14 && !IsValidGtin(code);

    /// <summary>
    /// In-store scale label: PP CCCCC WWWWW K (prefix 21-29, PLU, grams, check digit).
    /// Returns null when the code is not a scale label.
    /// </summary>
    public static ScaleLabel? ParseScale(string code)
    {
        if (code.Length != 13 || !AllDigits(code) || !ScalePrefixes.Contains(code[..2])) return null;
        if (!IsValidGtin(code)) return null;
        var plu = code.Substring(2, 5).TrimStart('0');
        return new ScaleLabel(plu.Length == 0 ? "0" : plu, int.Parse(code.Substring(7, 5)));
    }

    /// <summary>Trim scanner noise; keep leading zeros (barcodes are text, never numbers).</summary>
    public static string Normalise(string raw) =>
        new string(raw.Trim().Where(char.IsLetterOrDigit).ToArray());
}

public sealed record ScaleLabel(string Plu, int Grams)
{
    public double Kg => Grams / 1000.0;
}
