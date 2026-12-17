using System.Globalization;
using Microsoft.Data.Sqlite;

namespace GroceryPOS.Core;

/// <summary>One line of a purchase (goods received). Cost is per unit (per pack, or per kg for loose items).</summary>
public sealed class PurchaseLine
{
    public long ItemId { get; set; }
    public string Name { get; set; } = "";
    public string Code { get; set; } = "";          // shown only
    public bool SoldByWeight { get; set; }
    public string? BatchNo { get; set; }
    public double Mrp { get; set; }
    public double SellPrice { get; set; }
    public double Cost { get; set; }
    public string? Expiry { get; set; }              // yyyy-MM-dd
    public double Qty { get; set; }
    public double Value => Money.R2(Qty * Cost);
    /// <summary>Selling below cost: the screen warns, saving is still allowed (clearance stock).</summary>
    public bool BelowCost => Cost > 0 && SellPrice > 0 && SellPrice + 1e-9 < Cost;
}

public sealed record Supplier(long Id, string Name, string? Gstin, string? Phone);

public sealed record PurchaseSummary(long Id, string Date, string? Supplier, string? InvoiceNo, int Lines, double Total, string? PayMode, string? Note);

/// <summary>Purchase entry (GRN): save_purchase in app/services.py plus how it was paid.</summary>
public static class Purchases
{
    public static readonly string[] PayModes = ["CREDIT", "CASH", "UPI"];

    /// <summary>A purchase line for an item: last batch's MRP, selling price and cost filled in (newest first).</summary>
    public static PurchaseLine LineFor(SqliteConnection con, ItemInfo item, string code = "")
    {
        var l = new PurchaseLine { ItemId = item.Id, Name = item.Name, Code = code, SoldByWeight = item.SoldByWeight };
        var last = Db.Rows(con, "SELECT mrp, sell_price, cost_price FROM batches WHERE item_id=$i ORDER BY received_on DESC, id DESC LIMIT 1", ("$i", item.Id)).FirstOrDefault();
        if (last != null)
        {
            l.Mrp = Convert.ToDouble(last["mrp"]);
            l.SellPrice = Convert.ToDouble(last["sell_price"]);
            l.Cost = Convert.ToDouble(last["cost_price"] ?? 0.0);
        }
        return l;
    }

    /// <summary>Saves the goods received. Same item + MRP + price + expiry + batch no still live: that batch is topped up.</summary>
    public static (long Id, double Total) Save(SqliteConnection con, string? supplier, string? invoiceNo, string date,
                                               IReadOnlyList<PurchaseLine> lines, string payMode, string? note = null)
    {
        if (lines.Count == 0) throw new PosException("Add at least one item");
        if (!PayModes.Contains(payMode)) throw new PosException("Pick how it was paid");
        if (!DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) throw new PosException("Date is not valid");
        supplier = string.IsNullOrWhiteSpace(supplier) ? null : supplier.Trim();
        if (payMode == "CREDIT" && supplier == null) throw new PosException("A credit purchase needs the supplier's name");
        foreach (var l in lines)
        {
            if (l.Mrp <= 0) throw new PosException($"{l.Name}: type the MRP");
            if (l.Qty <= 0) throw new PosException($"{l.Name}: type the quantity");
            if (l.SellPrice <= 0) l.SellPrice = l.Mrp;
            Money.CheckNotAboveMrp(l.SellPrice, l.Mrp, l.Name + ": selling price");
            if (l.Cost < 0) throw new PosException($"{l.Name}: cost cannot be negative");
            if (l.Expiry is { Length: > 0 } e && !DateTime.TryParseExact(e, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                throw new PosException($"{l.Name}: expiry date is not valid");
        }

        Db.Exec(con, "BEGIN IMMEDIATE");
        try
        {
            long? supId = null;
            if (supplier != null)
                supId = Db.Scalar(con, "SELECT id FROM suppliers WHERE name=$n", ("$n", supplier)) is { } s
                    ? Convert.ToInt64(s)
                    : Db.Insert(con, "INSERT INTO suppliers(name) VALUES ($n)", ("$n", supplier));
            var pid = Db.Insert(con, "INSERT INTO purchases(supplier_id, invoice_no, pdate) VALUES ($s,$i,$d)",
                                ("$s", supId), ("$i", string.IsNullOrWhiteSpace(invoiceNo) ? null : invoiceNo.Trim()), ("$d", date));
            double total = 0;
            var now = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);    // same as the web app
            foreach (var l in lines)
            {
                var batchNo = string.IsNullOrWhiteSpace(l.BatchNo) ? null : l.BatchNo.Trim();
                var expiry = string.IsNullOrWhiteSpace(l.Expiry) ? null : l.Expiry;
                var ex = Db.Scalar(con, """
                    SELECT id FROM batches WHERE item_id=$i AND active=1 AND mrp=$m AND sell_price=$p
                    AND COALESCE(expiry,'')=COALESCE($e,'') AND COALESCE(batch_no,'')=COALESCE($b,'')
                    """, ("$i", l.ItemId), ("$m", l.Mrp), ("$p", l.SellPrice), ("$e", expiry), ("$b", batchNo));
                long bid;
                if (ex != null)
                {
                    bid = Convert.ToInt64(ex);
                    Db.Run(con, "UPDATE batches SET qty=qty+$q, cost_price=$c WHERE id=$id", ("$q", l.Qty), ("$c", l.Cost), ("$id", bid));
                }
                else
                    bid = Db.Insert(con, """
                        INSERT INTO batches(item_id, batch_no, mrp, sell_price, cost_price, expiry, qty, received_on)
                        VALUES ($i,$b,$m,$p,$c,$e,$q,$r)
                        """, ("$i", l.ItemId), ("$b", batchNo), ("$m", l.Mrp), ("$p", l.SellPrice), ("$c", l.Cost),
                        ("$e", expiry), ("$q", l.Qty), ("$r", now));
                Db.Run(con, "INSERT INTO purchase_lines(purchase_id, batch_id, qty, cost_price) VALUES ($p,$b,$q,$c)",
                       ("$p", pid), ("$b", bid), ("$q", l.Qty), ("$c", l.Cost));
                total += l.Qty * l.Cost;
            }
            Db.Run(con, "UPDATE purchases SET total=$t WHERE id=$p", ("$t", Money.R2(total)), ("$p", pid));
            Db.Run(con, "INSERT INTO purchase_info(purchase_id, pay_mode, note) VALUES ($p,$m,$n)",
                   ("$p", pid), ("$m", payMode), ("$n", string.IsNullOrWhiteSpace(note) ? null : note.Trim()));
            Db.Exec(con, "COMMIT");
            return (pid, Money.R2(total));
        }
        catch
        {
            Db.Exec(con, "ROLLBACK");
            throw;
        }
    }

    public static List<Supplier> Suppliers(SqliteConnection con) =>
        Db.Rows(con, "SELECT id, name, gstin, phone FROM suppliers ORDER BY name")
          .Select(r => new Supplier(Convert.ToInt64(r["id"]), (string)r["name"]!, r["gstin"] as string, r["phone"] as string)).ToList();

    /// <summary>Purchases between two dates (yyyy-MM-dd, both included), newest first.</summary>
    public static List<PurchaseSummary> List(SqliteConnection con, string from, string to) =>
        Db.Rows(con, """
            SELECT p.id, p.pdate, s.name supplier, p.invoice_no, p.total, i.pay_mode, i.note,
                   (SELECT COUNT(*) FROM purchase_lines l WHERE l.purchase_id=p.id) n
            FROM purchases p LEFT JOIN suppliers s ON s.id=p.supplier_id LEFT JOIN purchase_info i ON i.purchase_id=p.id
            WHERE p.pdate BETWEEN $f AND $t ORDER BY p.pdate DESC, p.id DESC
            """, ("$f", from), ("$t", to))
          .Select(r => new PurchaseSummary(Convert.ToInt64(r["id"]), (string)r["pdate"]!, r["supplier"] as string, r["invoice_no"] as string,
                                           Convert.ToInt32(r["n"]), Convert.ToDouble(r["total"]), r["pay_mode"] as string, r["note"] as string))
          .ToList();

    /// <summary>The lines of one purchase, as received.</summary>
    public static List<PurchaseLine> Lines(SqliteConnection con, long purchaseId) =>
        Db.Rows(con, """
            SELECT i.id item_id, i.name, COALESCE(i.sold_by_weight,0) sbw, b.batch_no, b.mrp, b.sell_price, l.cost_price, b.expiry, l.qty
            FROM purchase_lines l JOIN batches b ON b.id=l.batch_id JOIN items i ON i.id=b.item_id
            WHERE l.purchase_id=$p ORDER BY l.id
            """, ("$p", purchaseId))
          .Select(r => new PurchaseLine
          {
              ItemId = Convert.ToInt64(r["item_id"]), Name = (string)r["name"]!, SoldByWeight = Convert.ToInt64(r["sbw"]) != 0,
              BatchNo = r["batch_no"] as string, Mrp = Convert.ToDouble(r["mrp"]), SellPrice = Convert.ToDouble(r["sell_price"]),
              Cost = Convert.ToDouble(r["cost_price"]), Expiry = r["expiry"] as string, Qty = Convert.ToDouble(r["qty"]),
          }).ToList();

    /// <summary>
    /// Expiry as typed on the pack: "03/27" or "3-2027" = end of that month; "15-03-2027" or "15/3/27" = that day;
    /// "2027-03-15" as is. Empty = no expiry (returns ""). Null = not a date.
    /// </summary>
    public static string? ParseExpiry(string text)
    {
        var t = (text ?? "").Trim().Replace('.', '/').Replace('-', '/');
        if (t.Length == 0) return "";
        var parts = t.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(p => !p.All(char.IsAsciiDigit))) return null;
        int Year(string y) => y.Length == 2 ? 2000 + int.Parse(y) : y.Length == 4 ? int.Parse(y) : -1;
        try
        {
            DateTime d;
            if (parts.Length == 2)
            {
                int m = int.Parse(parts[0]), y = Year(parts[1]);
                d = new DateTime(y, m, DateTime.DaysInMonth(y, m));
            }
            else if (parts.Length == 3 && parts[0].Length == 4)
                d = new DateTime(int.Parse(parts[0]), int.Parse(parts[1]), int.Parse(parts[2]));
            else if (parts.Length == 3)
                d = new DateTime(Year(parts[2]), int.Parse(parts[1]), int.Parse(parts[0]));
            else return null;
            return d.Year is < 2000 or > 2100 ? null : d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        catch (ArgumentOutOfRangeException) { return null; }
    }
}

/// <summary>New items from the purchase screen (save_item / add_barcode in app/services.py).</summary>
public static partial class Items
{
    public sealed record NewItem(string Name, string? Brand, double? NetQty, string Unit, string? Hsn, double GstRate,
                                 string? Plu, bool SoldByWeight, string? Barcode, double PackQty = 1, double ReorderLevel = 0);

    public static long Create(SqliteConnection con, NewItem n)
    {
        if (string.IsNullOrWhiteSpace(n.Name)) throw new PosException("Item name is required");
        var plu = string.IsNullOrWhiteSpace(n.Plu) ? null : n.Plu.Trim();
        var code = n.Barcode == null ? "" : Barcode.Normalise(n.Barcode);
        if (Barcode.IsMisread(code)) throw new PosException($"Barcode {code} has a wrong check digit - rescan it");
        if (code.Length > 0 && Db.Scalar(con, "SELECT item_id FROM barcodes WHERE barcode=$c", ("$c", code)) != null)
            throw new PosException($"Barcode {code} already belongs to another item");
        if (plu != null && Db.Scalar(con, "SELECT id FROM items WHERE plu=$p", ("$p", plu)) != null)
            throw new PosException($"PLU {plu} is already used");
        Db.Exec(con, "BEGIN IMMEDIATE");
        try
        {
            var id = Db.Insert(con, """
                INSERT INTO items(name, brand, net_qty, unit, hsn, gst_rate, plu, sold_by_weight, reorder_level)
                VALUES ($n,$b,$q,$u,$h,$g,$p,$w,$r)
                """, ("$n", n.Name.Trim()), ("$b", string.IsNullOrWhiteSpace(n.Brand) ? null : n.Brand.Trim()), ("$q", n.NetQty),
                ("$u", n.Unit), ("$h", string.IsNullOrWhiteSpace(n.Hsn) ? null : n.Hsn.Trim()), ("$g", n.GstRate), ("$p", plu), ("$w", n.SoldByWeight ? 1 : 0), ("$r", Math.Max(0, n.ReorderLevel)));
            if (code.Length > 0)
                Db.Run(con, "INSERT INTO barcodes(barcode, item_id, pack_qty) VALUES ($c,$i,$p)", ("$c", code), ("$i", id), ("$p", n.PackQty > 0 ? n.PackQty : 1));
            Db.Exec(con, "COMMIT");
            return id;
        }
        catch
        {
            Db.Exec(con, "ROLLBACK");
            throw;
        }
    }
}
