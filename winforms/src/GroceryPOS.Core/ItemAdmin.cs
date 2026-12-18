using System.Globalization;
using Microsoft.Data.Sqlite;

namespace GroceryPOS.Core;

/// <summary>A line of the Items &amp; stock list. Price / Mrp: the live batch billing takes first (FIFO); 0 = no price yet.</summary>
public sealed record ItemRow(long Id, string Name, string? Brand, string Codes, string? Plu, double GstRate, bool SoldByWeight,
                             double Stock, double StockValue, double ReorderLevel, bool Active, double Mrp, double Price, int PriceCount, string? NextExpiry)
{
    public bool Low => Active && ReorderLevel > 0 && Stock <= ReorderLevel;
}

public sealed record ItemBarcode(string Code, double PackQty);

public sealed record BatchRow(long Id, string? BatchNo, double Mrp, double SellPrice, double Cost, string? Expiry, double Qty, string ReceivedOn, bool Active);

public sealed record ItemDetail(long Id, string Name, string? Brand, double? NetQty, string Unit, string? Hsn, double GstRate, string? Plu,
                                bool SoldByWeight, double ReorderLevel, bool Active, List<ItemBarcode> Barcodes, List<BatchRow> Batches);

/// <summary>Items &amp; stock: the web app's items page (save_item, add_barcode, update_batch) with every correction logged.</summary>
public static partial class Items
{
    public static readonly string[] Units = ["g", "kg", "ml", "l", "pc"];
    public static readonly double[] GstRates = [0, 5, 12, 18, 28];

    /// <summary>Items matching the text (every word in name / brand, or a barcode / PLU starting with it). lowOnly = at or under the reorder level.</summary>
    public static List<ItemRow> List(SqliteConnection con, string? search, bool includeInactive = false, bool lowOnly = false)
    {
        var rows = Db.Rows(con, """
            SELECT i.id, i.name, i.brand, i.plu, COALESCE(i.gst_rate,5) gst, COALESCE(i.sold_by_weight,0) sbw, COALESCE(i.reorder_level,0) reorder,
                   COALESCE(i.active,1) active,
                   (SELECT group_concat(barcode || CASE WHEN pack_qty > 1 THEN ' x' || CAST(pack_qty AS INTEGER) ELSE '' END, ', ')
                      FROM barcodes WHERE item_id=i.id) codes,
                   COALESCE((SELECT SUM(qty) FROM batches WHERE item_id=i.id AND active=1),0) stock,
                   COALESCE((SELECT SUM(qty*COALESCE(cost_price,0)) FROM batches WHERE item_id=i.id AND active=1 AND qty>0),0) value,
                   (SELECT MIN(expiry) FROM batches WHERE item_id=i.id AND active=1 AND qty>0 AND expiry IS NOT NULL) next_exp
            FROM items i ORDER BY i.name COLLATE NOCASE
            """);
        var words = (search ?? "").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var list = new List<ItemRow>();
        foreach (var r in rows)
        {
            var name = (string)r["name"]!; var brand = r["brand"] as string; var codes = r["codes"] as string ?? ""; var plu = r["plu"] as string;
            bool active = Convert.ToInt64(r["active"]) != 0;
            if (!active && !includeInactive) continue;
            if (words.Length > 0)
            {
                var text = (name + " " + brand).ToLowerInvariant();
                bool byWords = words.All(w => text.Contains(w.ToLowerInvariant()));
                bool byCode = words.Length == 1 && (plu == words[0] || codes.Split(", ").Any(c => c.StartsWith(words[0], StringComparison.Ordinal)));
                if (!byWords && !byCode) continue;
            }
            var id = Convert.ToInt64(r["id"]);
            var opts = Scan.PriceOptions(con, id);
            var row = new ItemRow(id, name, brand, codes, plu, Convert.ToDouble(r["gst"]), Convert.ToInt64(r["sbw"]) != 0,
                                  Math.Round(Convert.ToDouble(r["stock"]), 3), Money.R2(Convert.ToDouble(r["value"])), Convert.ToDouble(r["reorder"]), active,
                                  opts.Count > 0 ? opts[0].Mrp : 0, opts.Count > 0 ? opts[0].Price : 0, opts.Count, r["next_exp"] as string);
            if (lowOnly && !row.Low) continue;
            list.Add(row);
        }
        return list;
    }

    public static ItemDetail Get(SqliteConnection con, long id)
    {
        var r = Db.Rows(con, "SELECT * FROM items WHERE id=$i", ("$i", id)).FirstOrDefault() ?? throw new PosException("No such item", 404);
        var codes = Db.Rows(con, "SELECT barcode, pack_qty FROM barcodes WHERE item_id=$i ORDER BY pack_qty, barcode", ("$i", id))
                      .Select(b => new ItemBarcode((string)b["barcode"]!, Convert.ToDouble(b["pack_qty"]))).ToList();
        var batches = Db.Rows(con, "SELECT * FROM batches WHERE item_id=$i ORDER BY active DESC, received_on DESC, id DESC", ("$i", id))
                        .Select(b => new BatchRow(Convert.ToInt64(b["id"]), b["batch_no"] as string, Convert.ToDouble(b["mrp"]), Convert.ToDouble(b["sell_price"]),
                                                  Convert.ToDouble(b["cost_price"] ?? 0.0), b["expiry"] as string, Convert.ToDouble(b["qty"]),
                                                  (string)b["received_on"]!, Convert.ToInt64(b["active"]) != 0)).ToList();
        return new ItemDetail(id, (string)r["name"]!, r["brand"] as string, r["net_qty"] is { } nq ? Convert.ToDouble(nq) : null, r["unit"] as string ?? "g",
                              r["hsn"] as string, Convert.ToDouble(r["gst_rate"] ?? 5.0), r["plu"] as string, Convert.ToInt64(r["sold_by_weight"] ?? 0L) != 0,
                              Convert.ToDouble(r["reorder_level"] ?? 0.0), Convert.ToInt64(r["active"] ?? 1L) != 0, codes, batches);
    }

    /// <summary>Changes the item's details (not its barcodes or prices). The name must stay; a PLU must be free.</summary>
    public static void Update(SqliteConnection con, long id, NewItem n, bool active)
    {
        if (string.IsNullOrWhiteSpace(n.Name)) throw new PosException("Item name is required");
        if (!Units.Contains(n.Unit)) throw new PosException("Unit must be g, kg, ml, l or pc");
        if (!GstRates.Contains(n.GstRate)) throw new PosException("GST must be 0, 5, 12, 18 or 28 %");
        if (n.NetQty is <= 0) throw new PosException("Pack size must be more than 0");
        var plu = string.IsNullOrWhiteSpace(n.Plu) ? null : n.Plu.Trim();
        if (plu != null && Db.Scalar(con, "SELECT id FROM items WHERE plu=$p AND id<>$i", ("$p", plu), ("$i", id)) != null)
            throw new PosException($"PLU {plu} is already used by another item");
        if (Db.Run(con, """
                UPDATE items SET name=$n, brand=$b, net_qty=$q, unit=$u, hsn=$h, gst_rate=$g, plu=$p, sold_by_weight=$w, reorder_level=$r, active=$a
                WHERE id=$i
                """, ("$n", n.Name.Trim()), ("$b", string.IsNullOrWhiteSpace(n.Brand) ? null : n.Brand.Trim()), ("$q", n.NetQty), ("$u", n.Unit),
                ("$h", string.IsNullOrWhiteSpace(n.Hsn) ? null : n.Hsn.Trim()), ("$g", n.GstRate), ("$p", plu), ("$w", n.SoldByWeight ? 1 : 0),
                ("$r", Math.Max(0, n.ReorderLevel)), ("$a", active ? 1 : 0), ("$i", id)) == 0)
            throw new PosException("No such item", 404);
    }

    /// <summary>Adds a barcode (or changes its pack size). Check digit checked; a code of another item is refused.</summary>
    public static void AddBarcode(SqliteConnection con, long itemId, string raw, double packQty = 1)
    {
        var code = Barcode.Normalise(raw);
        if (code.Length == 0) throw new PosException("Scan or type the barcode");
        if (Barcode.IsMisread(code)) throw new PosException($"Barcode {code} has a wrong check digit - rescan it");
        if (packQty <= 0 || packQty != Math.Floor(packQty)) throw new PosException("Pack of: a whole number, 1 or more");
        if (Db.Scalar(con, "SELECT item_id FROM barcodes WHERE barcode=$c", ("$c", code)) is { } owner && Convert.ToInt64(owner) != itemId)
            throw new PosException($"Barcode {code} already belongs to another item");
        Db.Run(con, "INSERT OR REPLACE INTO barcodes(barcode, item_id, pack_qty) VALUES ($c,$i,$p)", ("$c", code), ("$i", itemId), ("$p", packQty));
    }

    public static void RemoveBarcode(SqliteConnection con, long itemId, string code) =>
        Db.Run(con, "DELETE FROM barcodes WHERE barcode=$c AND item_id=$i", ("$c", code), ("$i", itemId));

    /// <summary>
    /// Price or stock correction of a batch (web update_batch). Selling price never above MRP. Every changed field goes
    /// into batch_changes with the note.
    /// </summary>
    public static int UpdateBatch(SqliteConnection con, long batchId, double mrp, double sellPrice, double qty, string? expiry, bool active, string? note)
    {
        var b = Db.Rows(con, "SELECT * FROM batches WHERE id=$i", ("$i", batchId)).FirstOrDefault() ?? throw new PosException("Batch not found", 404);
        mrp = Money.R2(mrp); sellPrice = Money.R2(sellPrice); qty = Math.Round(qty, 3);
        if (mrp <= 0) throw new PosException("MRP must be more than 0");
        if (sellPrice <= 0) throw new PosException("Selling price must be more than 0");
        Money.CheckNotAboveMrp(sellPrice, mrp, "Selling price");
        expiry = string.IsNullOrWhiteSpace(expiry) ? null : expiry;
        if (expiry != null && !DateTime.TryParseExact(expiry, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            throw new PosException("Expiry date is not valid");
        static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        var changes = new List<(string Field, string? Old, string? New)>();
        void Cmp(string f, string? o, string? n) { if (o != n) changes.Add((f, o, n)); }
        Cmp("mrp", F(Convert.ToDouble(b["mrp"])), F(mrp));
        Cmp("sell_price", F(Convert.ToDouble(b["sell_price"])), F(sellPrice));
        Cmp("qty", F(Convert.ToDouble(b["qty"])), F(qty));
        Cmp("expiry", b["expiry"] as string, expiry);
        Cmp("active", Convert.ToInt64(b["active"]).ToString(), active ? "1" : "0");
        if (changes.Count == 0) return 0;
        Db.Exec(con, "BEGIN IMMEDIATE");
        try
        {
            Db.Run(con, "UPDATE batches SET mrp=$m, sell_price=$s, qty=$q, expiry=$e, active=$a WHERE id=$i",
                   ("$m", mrp), ("$s", sellPrice), ("$q", qty), ("$e", expiry), ("$a", active ? 1 : 0), ("$i", batchId));
            foreach (var c in changes)
                Db.Run(con, "INSERT INTO batch_changes(batch_id, field, old_value, new_value, note) VALUES ($b,$f,$o,$n,$t)",
                       ("$b", batchId), ("$f", c.Field), ("$o", c.Old), ("$n", c.New), ("$t", string.IsNullOrWhiteSpace(note) ? null : note.Trim()));
            Db.Exec(con, "COMMIT");
        }
        catch { Db.Exec(con, "ROLLBACK"); throw; }
        return changes.Count;
    }

    /// <summary>Price and stock corrections of an item's batches, newest first.</summary>
    public static List<(string Ts, long BatchId, string Field, string? Old, string? New, string? Note)> Changes(SqliteConnection con, long itemId) =>
        Db.Rows(con, """
            SELECT c.ts, c.batch_id, c.field, c.old_value, c.new_value, c.note FROM batch_changes c JOIN batches b ON b.id=c.batch_id
            WHERE b.item_id=$i ORDER BY c.id DESC
            """, ("$i", itemId))
          .Select(r => ((string)r["ts"]!, Convert.ToInt64(r["batch_id"]), (string)r["field"]!, r["old_value"] as string, r["new_value"] as string, r["note"] as string))
          .ToList();
}

/// <summary>The Settings window's rules (the web app saved any known key; here each is checked).</summary>
public static class ShopSettings
{
    /// <summary>Saves the known keys that changed. owner_pin empty = unchanged. Returns how many changed.</summary>
    public static int Save(SqliteConnection con, IReadOnlyDictionary<string, string> values)
    {
        var now = Db.Settings(con);
        var clean = new Dictionary<string, string>();
        foreach (var (k, raw) in values)
        {
            if (!Db.DefaultSettings.ContainsKey(k)) continue;
            var v = (raw ?? "").Trim();
            switch (k)
            {
                case "shop_name" when v.Length == 0: throw new PosException("Shop name is printed on every bill - type it");
                case "owner_pin" when v.Length == 0: continue;
                case "owner_pin" when v.Length is < 4 or > 8 || !v.All(char.IsAsciiDigit): throw new PosException("Owner PIN: 4 to 8 digits");
                case "receipt_width_mm" when v is not ("80" or "58"): throw new PosException("Paper width is 80 or 58 mm");
                case "expiry_alert_days" when !int.TryParse(v, out var d) || d is < 0 or > 365: throw new PosException("Expiry warning: 0 to 365 days");
                case "allow_negative_stock" or "print_on_save" or "lan_owner_only" or "online_lookup" or "phone_billing" when v is not ("0" or "1"): throw new PosException($"{k}: 0 or 1");
                case "upi_id" when v.Length > 0 && (!v.Contains('@') || v.Contains(' ')): throw new PosException("UPI ID looks like name@bank (no spaces)");
                case "bill_prefix" when v.Length is 0 or > 4 || !v.All(char.IsAsciiLetterOrDigit): throw new PosException("Bill prefix: 1 to 4 letters or digits");
                case "shop_gstin" when v.Length > 0 && v.Length != 15: throw new PosException("GSTIN has 15 characters (or leave it empty)");
                case "shop_gstin": v = v.ToUpperInvariant(); break;
                case "google_speech_key" when v.Length > 120 || v.Any(char.IsWhiteSpace): throw new PosException("Google speech key: paste it without spaces");
            }
            if (now.GetValueOrDefault(k) != v) clean[k] = v;
        }
        foreach (var (k, v) in clean)
            Db.Run(con, "INSERT OR REPLACE INTO settings(key, value) VALUES ($k,$v)", ("$k", k), ("$v", v));
        return clean.Count;
    }

    /// <summary>A full copy of pos.db to a file, safe while billing goes on (SQLite backup).</summary>
    public static void BackupTo(SqliteConnection con, string file)
    {
        if (File.Exists(file)) File.Delete(file);
        using var dest = new SqliteConnection($"Data Source={file};Pooling=False");
        dest.Open();
        con.BackupDatabase(dest);
    }
}

public static partial class Items
{
    /// <summary>
    /// A price for an item that has none yet, given at the billing counter: a batch with no stock (sales take it below 0;
    /// the next Purchase brings the real stock and cost). Noted in batch_changes. Refused if the item already has a price.
    /// </summary>
    public static long FirstPrice(SqliteConnection con, long itemId, double mrp, double sellPrice, double cost = 0)
    {
        if (mrp <= 0) throw new PosException("MRP must be more than 0");
        if (sellPrice <= 0) throw new PosException("Selling price must be more than 0");
        Money.CheckNotAboveMrp(sellPrice, mrp, "Selling price");
        if (Db.Scalar(con, "SELECT 1 FROM items WHERE id=$i", ("$i", itemId)) == null) throw new PosException("Item not found", 404);
        if (Db.Scalar(con, "SELECT 1 FROM batches WHERE item_id=$i AND active=1", ("$i", itemId)) != null)
            throw new PosException("This item already has a price - change it in Items (F5)", 409);
        CheckCost(cost, mrp);
        var id = Db.Insert(con, "INSERT INTO batches(item_id, mrp, sell_price, cost_price, qty, received_on) VALUES ($i,$m,$s,$c,0,date('now','localtime'))",
                           ("$i", itemId), ("$m", Money.R2(mrp)), ("$s", Money.R2(sellPrice)), ("$c", Money.R2(cost)));
        Db.Run(con, "INSERT INTO batch_changes(batch_id, field, old_value, new_value, note) VALUES ($b,'mrp',NULL,$v,'price given at the billing counter')",
               ("$b", id), ("$v", Money.R2(mrp).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)));
        return id;
    }
}

public static partial class Items
{
    static void CheckCost(double cost, double mrp)
    {
        if (cost < 0) throw new PosException("Purchase price cannot be below 0");
        if (cost > mrp + 1e-9) throw new PosException($"Purchase price {cost:0.00} is above MRP {mrp:0.00} - check it");
    }

    /// <summary>
    /// A new product made at the billing counter: name, its barcode, MRP, selling price and purchase price, in one go
    /// (GST 5 %, sold by the piece; change those later in Items F5). Prices are checked before anything is saved.
    /// </summary>
    public static long CreateAtCounter(SqliteConnection con, string name, string? barcode, double mrp, double sellPrice, double cost, string? plu = null)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new PosException("Type the item name");
        if (mrp <= 0) throw new PosException("MRP must be more than 0");
        if (sellPrice <= 0) throw new PosException("Selling price must be more than 0");
        Money.CheckNotAboveMrp(sellPrice, mrp, "Selling price");
        CheckCost(cost, mrp);
        var id = Create(con, new NewItem(name, null, null, "pc", null, 5, plu, false, barcode, 1));
        FirstPrice(con, id, mrp, sellPrice, cost);
        return id;
    }
}
