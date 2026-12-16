namespace GroceryPOS.Core;

public class PosException(string message, int code = 400) : Exception(message)
{
    public int Code { get; } = code;
}

/// <summary>Rounding, GST split and the MRP rule (same as app/services.py).</summary>
public static class Money
{
    public static double R2(double x) => Math.Round(x + 1e-9, 2, MidpointRounding.AwayFromZero);

    /// <summary>Prices are GST-inclusive. Returns (taxable, tax).</summary>
    public static (double Taxable, double Tax) GstSplit(double lineTotal, double rate)
    {
        var taxable = lineTotal / (1 + rate / 100.0);
        return (taxable, lineTotal - taxable);
    }

    /// <summary>Never charge above the MRP printed on the pack.</summary>
    public static void CheckNotAboveMrp(double price, double mrp, string what = "Price")
    {
        if (price > mrp + 1e-9)
            throw new PosException($"{what} {price:0.00} is above MRP {mrp:0.00} - not allowed");
    }
}
