using Microsoft.Data.Sqlite;

namespace GroceryPOS.Core;

/// <summary>An item as the billing screen needs it (one row of items + its live stock).</summary>
public sealed record ItemInfo(
    long Id, string Name, string? Brand, double? NetQty, string Unit, string? Hsn, double GstRate,
    string? Plu, bool SoldByWeight, double Stock, double? Price)
{
    /// <summary>"500 g", "1 kg", "loose (per kg)" for the Unit column.</summary>
    public string UnitText => SoldByWeight ? "kg" : NetQty is { } n && n > 0 ? $"{n:0.###} {Unit}" : "pc";
    public override string ToString() =>
        $"{(Name.Length > 34 ? Name[..34] : Name),-34} {(Price is { } p ? "Rs " + p.ToString("0.00") : "no price"),12}  stk {Stock:0.###}";
}

/// <summary>A live batch price for an item (batches with the same MRP and price merged, oldest first).</summary>
public sealed record PriceOption(long BatchId, string? BatchNo, double Mrp, double Price, string? Expiry, double Stock);

/// <summary>What a scan resolved to: one price (add it) or several MRPs (show the picker).</summary>
public sealed record ScanResult(ItemInfo Item, double Qty, double PackQty, bool FromScale, IReadOnlyList<PriceOption> Options)
{
    public bool NeedsChoice => Options.Count > 1;
}

/// <summary>Barcode / PLU / scale label lookups. Same rules as app/services.py scan().</summary>
public static class Scan
{
    const string ItemSql =
        """
        SELECT i.id, i.name, i.brand, i.net_qty, COALESCE(i.unit,'g') unit, i.hsn, COALESCE(i.gst_rate,0) gst_rate, i.plu,
               COALESCE(i.sold_by_weight,0) sbw,
               (SELECT COALESCE(SUM(qty),0) FROM batches b WHERE b.item_id=i.id AND b.active=1) stock,
               (SELECT sell_price FROM batches b WHERE b.item_id=i.id AND b.active=1 ORDER BY received_on DESC, id DESC LIMIT 1) price
        FROM items i
        """;

    static ItemInfo Read(SqliteDataReader r) => new(
        r.GetInt64(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.IsDBNull(3) ? null : r.GetDouble(3),
        r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5), r.GetDouble(6), r.IsDBNull(7) ? null : r.GetString(7),
        r.GetInt64(8) != 0, r.GetDouble(9), r.IsDBNull(10) ? null : r.GetDouble(10));

    static ItemInfo? One(SqliteConnection con, string where, params (string, object?)[] args)
    {
        using var cmd = Db.Cmd(con, ItemSql + " WHERE " + where + " LIMIT 1", args);
        using var r = cmd.ExecuteReader();
        return r.Read() ? Read(r) : null;
    }

    public static ItemInfo Item(SqliteConnection con, long id) =>
        One(con, "i.id=$id", ("$id", id)) ?? throw new PosException("Item not found", 404);

    /// <summary>Name / brand / PLU / barcode-start search for the item finder (active items only).</summary>
    public static List<ItemInfo> Search(SqliteConnection con, string q, int limit = 40)
    {
        q = (q ?? "").Trim();
        var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // every word must be in the name or brand ("toor 1kg" finds "Toor Dal 1kg")
        var conds = new List<string>();
        var args = new List<(string, object?)> { ("$q", q), ("$pre", q + "%"), ("$lim", limit) };
        for (int i = 0; i < words.Length; i++)
        {
            conds.Add($"(i.name LIKE $w{i} OR COALESCE(i.brand,'') LIKE $w{i})");
            args.Add(($"$w{i}", "%" + words[i] + "%"));
        }
        var byWords = conds.Count == 0 ? "0" : string.Join(" AND ", conds);
        using var cmd = Db.Cmd(con, ItemSql +
            $" WHERE i.active=1 AND (({byWords}) OR i.plu=$q OR i.id IN (SELECT item_id FROM barcodes WHERE barcode LIKE $pre))" +
            " ORDER BY CASE WHEN i.plu=$q THEN 0 WHEN i.name LIKE $pre THEN 1 ELSE 2 END, i.name LIMIT $lim", args.ToArray());
        using var r = cmd.ExecuteReader();
        var list = new List<ItemInfo>();
        while (r.Read()) list.Add(Read(r));
        return list;
    }

    /// <summary>Live batches, oldest first, merged where MRP and selling price are the same (FIFO: the oldest batch id is kept).
    /// Out of stock everywhere: the newest batch, so the item can still be billed.</summary>
    public static List<PriceOption> PriceOptions(SqliteConnection con, long itemId)
    {
        var rows = Db.Rows(con, "SELECT id, batch_no, mrp, sell_price, expiry, qty FROM batches WHERE item_id=$i AND active=1 ORDER BY received_on, id",
                           ("$i", itemId));
        return MergeOptions(rows);
    }

    /// <summary>PriceOptions for one item's live batch rows (id, batch_no, mrp, sell_price, expiry, qty), oldest first.</summary>
    public static List<PriceOption> MergeOptions(List<Dictionary<string, object?>> rows)
    {
        var inStock = rows.Where(r => Convert.ToDouble(r["qty"]) > 0).ToList();
        var use = inStock.Count > 0 ? inStock : rows.TakeLast(1).ToList();
        var opts = new List<PriceOption>();
        foreach (var r in use)
        {
            double mrp = Convert.ToDouble(r["mrp"]), price = Convert.ToDouble(r["sell_price"]), qty = Convert.ToDouble(r["qty"]);
            int at = opts.FindIndex(o => o.Mrp == mrp && o.Price == price);
            if (at < 0) opts.Add(new PriceOption((long)r["id"]!, r["batch_no"] as string, mrp, price, r["expiry"] as string, qty));
            else opts[at] = opts[at] with { Stock = opts[at].Stock + qty };
        }
        return opts;
    }

    /// <summary>Price choices for one item, as a bill line would use them (pack_qty multiplies MRP and price).</summary>
    public static ScanResult ForItem(SqliteConnection con, ItemInfo item, double qty = 1, double pack = 1, bool fromScale = false)
    {
        var opts = PriceOptions(con, item.Id);
        if (opts.Count == 0) throw new PosException($"{item.Name} has no price yet - enter it in Purchase first", 409);
        var scaled = opts.Select(o => o with { Mrp = Money.R2(o.Mrp * pack), Price = Money.R2(o.Price * pack) }).ToList();
        return new ScanResult(item, qty, pack, fromScale, scaled);
    }

    /// <summary>
    /// Resolve a scanned / typed code. Throws PosException: 404 unknown code, 422 misread barcode, 409 no price yet.
    /// </summary>
    public static ScanResult Code(SqliteConnection con, string raw)
    {
        var (item, pack, scale) = Find(con, raw);
        return scale != null ? ForItem(con, item, scale.Kg, 1, fromScale: true) : ForItem(con, item, 1, pack);
    }

    /// <summary>The item for a code, priced or not (purchase uses this). Throws 404 unknown, 422 misread.</summary>
    public static (ItemInfo Item, double PackQty, ScaleLabel? Scale) Find(SqliteConnection con, string raw)
    {
        var code = Barcode.Normalise(raw);
        if (code.Length == 0) throw new PosException("Empty code");

        if (Barcode.ParseScale(code) is { } scale)
        {
            var it = One(con, "i.plu=$p AND i.active=1", ("$p", scale.Plu))
                     ?? throw new PosException($"Scale label PLU {scale.Plu} is not set up", 404);
            return (it, 1, scale);
        }

        double pack = 1;
        ItemInfo? item = null;
        var b = Db.Rows(con, "SELECT item_id, pack_qty FROM barcodes WHERE barcode=$c", ("$c", code)).FirstOrDefault();
        if (b != null)
        {
            item = Item(con, Convert.ToInt64(b["item_id"]));
            pack = Convert.ToDouble(b["pack_qty"]);
        }
        else item = One(con, "i.plu=$p AND i.active=1", ("$p", code));

        if (item == null && Barcode.IsMisread(code))
            throw new PosException($"Misread barcode {code} (check digit wrong) - scan again", 422);
        if (item == null) throw new PosException($"Unknown code {code}", 404);
        return (item, pack, null);
    }
}

/// <summary>Quantity typing rules for the bill.</summary>
public static class Qty
{
    /// <summary>
    /// Pieces: a whole number. Loose (by weight) items: kg, where "250" or "250g" = 250 g and "1.5" = 1.5 kg
    /// (a whole number of 50 or more is grams, like vvmbill; gramsRule false = plain kg, for purchase sacks). Null = not a valid quantity.
    /// </summary>
    public static double? Parse(string text, bool byWeight, bool gramsRule = true)
    {
        var t = (text ?? "").Trim().ToLowerInvariant().Replace(" ", "");
        bool grams = false;
        if (t.EndsWith("kg")) t = t[..^2];
        else if (t.EndsWith("g")) { t = t[..^1]; grams = true; }
        if (!double.TryParse(t, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var v) || v <= 0)
            return null;
        if (!byWeight) return v == Math.Floor(v) ? v : null;
        if (grams || (gramsRule && !t.Contains('.') && v >= 50)) v /= 1000.0;
        return Math.Round(v, 3);
    }

    /// <summary>A scanner fires into the Qty box: 7 to 14 digits is a barcode, not a quantity.</summary>
    public static bool LooksLikeBarcode(string text)
    {
        var t = (text ?? "").Trim();
        return t.Length is >= 7 and <= 14 && t.All(char.IsAsciiDigit);
    }

    public static string Text(double q, bool byWeight) => byWeight ? q.ToString("0.000") : q.ToString("0.###");
}
