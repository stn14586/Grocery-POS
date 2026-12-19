using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace GroceryPOS.Core;

/// <summary>
/// Offline billing for the VSV Bill phone app. The phone keeps a copy of the items, barcodes and live batch prices
/// (Catalog) so it can scan and bill with no PC in reach, and queues its bills and new items. When it reaches the PC
/// it sends the queue (Push), then fetches a fresh Catalog.
///
/// Rules on the PC side:
/// - Every entry carries the phone's own id (uid); phone_sync remembers it, so sending the same queue twice saves nothing twice.
/// - A new item whose barcode (or PLU) is already on the PC joins that item instead of making a second one.
/// - The MRP of a bill line is never taken on the phone's word: it must be an MRP this item's batch has (or had, before a
///   change in Items F5). Otherwise the bill is refused and stays on the phone with the reason, for the owner to check.
/// - Stock: the sale already happened, so an offline bill is saved even if it takes stock below 0
///   (whatever allow_negative_stock says). The bill keeps the time it was made on the phone.
/// </summary>
public static class PhoneSync
{
    // ---------------------------------------------------------------- catalog (PC -> phone)

    /// <summary>Everything the phone needs to bill offline: active items with their price choices, barcodes and shop settings.</summary>
    public static object Catalog(SqliteConnection con)
    {
        var cfg = Db.Settings(con);
        var batches = new Dictionary<long, List<Dictionary<string, object?>>>();
        foreach (var r in Db.Rows(con, "SELECT id, item_id, batch_no, mrp, sell_price, expiry, qty FROM batches WHERE active=1 ORDER BY received_on, id"))
        {
            var id = Convert.ToInt64(r["item_id"]);
            if (!batches.TryGetValue(id, out var list)) batches[id] = list = new();
            list.Add(r);
        }
        var items = new List<object>();
        foreach (var r in Db.Rows(con, """
                 SELECT id, name, brand, plu, COALESCE(sold_by_weight,0) sbw, COALESCE(gst_rate,0) gst, net_qty, COALESCE(unit,'g') unit
                 FROM items WHERE active=1 ORDER BY name
                 """))
        {
            var id = Convert.ToInt64(r["id"]);
            var opts = batches.TryGetValue(id, out var rows) ? Scan.MergeOptions(rows) : new List<PriceOption>();
            items.Add(new
            {
                id, name = r["name"], brand = r["brand"], plu = r["plu"], sbw = Convert.ToInt64(r["sbw"]) != 0, gst = Convert.ToDouble(r["gst"]),
                opts = opts.Select(o => new { b = o.BatchId, no = o.BatchNo, mrp = o.Mrp, price = o.Price, exp = o.Expiry, stock = o.Stock }).ToList(),
            });
        }
        var codes = Db.Rows(con, "SELECT b.barcode, b.item_id, b.pack_qty FROM barcodes b JOIN items i ON i.id=b.item_id WHERE i.active=1")
            .Select(r => new object[] { (string)r["barcode"]!, Convert.ToInt64(r["item_id"]), Convert.ToDouble(r["pack_qty"]) }).ToList();
        return new
        {
            version = PhoneServer.Version,
            made = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            shop = cfg.GetValueOrDefault("shop_name", ""),
            upi_id = cfg.GetValueOrDefault("upi_id", "").Trim(),
            phone_billing = cfg.GetValueOrDefault("phone_billing", "1") == "1",
            items, barcodes = codes,
        };
    }

    // ---------------------------------------------------------------- push (phone -> PC)

    /// <summary>
    /// {"items":[{uid,name,barcode,plu,mrp,price,cost,sold_by_weight}], "bills":[{uid,ref,ts,discount,payment_mode,total,lines:[...]}]}.
    /// A line has item_id (PC item) or item_uid (an item made on the phone), batch_id, qty, pack_qty, mrp, price.
    /// Each entry is answered on its own: {"uid","ok":true,...} or {"uid","ok":false,"error":"..."}.
    /// </summary>
    public static object Push(SqliteConnection con, JsonNode? body)
    {
        var itemIds = new Dictionary<string, long>();
        var itemResults = new List<object>();
        foreach (var n in body?["items"] as JsonArray ?? [])
        {
            if (n == null) continue;
            var uid = Str(n["uid"]);
            try
            {
                var (id, note) = PushItem(con, n);
                itemIds[uid] = id;
                itemResults.Add(new { uid, ok = true, item_id = id, note });
            }
            catch (PosException e) { itemResults.Add(new { uid, ok = false, error = e.Message }); }
        }

        var billResults = new List<object>();
        foreach (var n in body?["bills"] as JsonArray ?? [])
        {
            if (n == null) continue;
            var uid = Str(n["uid"]);
            try { billResults.Add(PushBill(con, n, itemIds)); }
            catch (PosException e) { billResults.Add(new { uid, ok = false, error = e.Message }); }
        }
        return new { items = itemResults, bills = billResults };
    }

    static (long Id, string? Note) PushItem(SqliteConnection con, JsonNode n)
    {
        var uid = Str(n["uid"]);
        if (uid.Length == 0) throw new PosException("Item has no phone id");
        if (Synced(con, uid, "ITEM") is { } done) return (done, null);

        var name = Str(n["name"]);
        var code = Barcode.Normalise(Str(n["barcode"]));
        var plu = Str(n["plu"]);
        double mrp = Num(n["mrp"]), price = Num(n["price"]), cost = Num(n["cost"]);
        bool byWeight = n["sold_by_weight"] is JsonValue v && v.GetValueKind() == JsonValueKind.True;
        if (code.Length > 0 && Barcode.IsMisread(code)) throw new PosException($"Barcode {code} has a wrong check digit - scan it again");
        if (mrp <= 0) throw new PosException($"{name}: MRP must be more than 0");
        if (price <= 0) throw new PosException($"{name}: selling price must be more than 0");
        Money.CheckNotAboveMrp(price, mrp, name + ": selling price");
        if (cost < 0 || cost > mrp + 1e-9) cost = 0;     // a wrong purchase price is left for Purchase to fill in

        // Added on the PC (or by an earlier sync) while the phone was away: use that item, never a second copy.
        object? existing = code.Length > 0 ? Db.Scalar(con, "SELECT item_id FROM barcodes WHERE barcode=$c", ("$c", code)) : null;
        existing ??= plu.Length > 0 ? Db.Scalar(con, "SELECT id FROM items WHERE plu=$p", ("$p", plu)) : null;
        string? note = null;
        long id;
        if (existing != null)
        {
            id = Convert.ToInt64(existing);
            note = $"{(code.Length > 0 ? "Barcode " + code : "PLU " + plu)} was already on the PC: added to that item";
            if (Db.Scalar(con, "SELECT 1 FROM batches WHERE item_id=$i AND active=1", ("$i", id)) == null)
                Items.FirstPrice(con, id, mrp, price, cost);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(name)) throw new PosException("Item name is missing");
            id = Items.Create(con, new Items.NewItem(name.Trim(), null, null, byWeight ? "kg" : "pc", null, 5,
                                                     plu.Length > 0 ? plu : null, byWeight, code.Length > 0 ? code : null, 1));
            Items.FirstPrice(con, id, mrp, price, cost);
            Db.Run(con, "UPDATE batch_changes SET note='price given on the phone app' WHERE batch_id IN (SELECT id FROM batches WHERE item_id=$i)", ("$i", id));
        }
        Db.Run(con, "INSERT OR IGNORE INTO phone_sync(uid, kind, pc_id, note) VALUES ($u,'ITEM',$i,$n)", ("$u", uid), ("$i", id), ("$n", note));
        return (id, note);
    }

    static object PushBill(SqliteConnection con, JsonNode n, Dictionary<string, long> itemIds)
    {
        var uid = Str(n["uid"]);
        if (uid.Length == 0) throw new PosException("Bill has no phone id");
        if (Synced(con, uid, "BILL") is { } done)
        {
            var old = Db.Rows(con, "SELECT bill_no, total FROM sales WHERE id=$i", ("$i", done)).FirstOrDefault();
            return new { uid, ok = true, sale_id = done, bill_no = old?["bill_no"], total = old?["total"] };
        }
        var lines = n["lines"] as JsonArray;
        if (lines == null || lines.Count == 0) throw new PosException("Bill is empty");
        var mode = Str(n["payment_mode"]).ToUpperInvariant();
        if (mode.Length == 0) mode = "CASH";
        if (mode is not ("CASH" or "UPI" or "CARD")) throw new PosException("Payment must be Cash, UPI or Card");

        var bill = new BillDraft { DiscRs = Num(n["discount"]) };
        foreach (var l in lines)
        {
            if (l == null) continue;
            long itemId;
            var itemUid = Str(l["item_uid"]);
            if (itemUid.Length > 0)
            {
                if (!itemIds.TryGetValue(itemUid, out itemId))
                    itemId = Synced(con, itemUid, "ITEM") ?? throw new PosException("A new item on this bill was not saved on the PC - see the item's error");
            }
            else itemId = (long)Num(l["item_id"]);
            var item = Scan.Item(con, itemId);
            double pack = Num(l["pack_qty"]) is > 0 and var p ? p : 1;
            double phoneMrp = Money.R2(Num(l["mrp"]));
            long? askedBatch = l["batch_id"] is null ? null : (long)Num(l["batch_id"]);
            var batchId = BatchForMrp(con, itemId, askedBatch, phoneMrp, pack)
                          ?? throw new PosException($"{item.Name}: MRP Rs {phoneMrp:0.00} is not an MRP of this item on the PC - check its price in Items (F5)");
            bill.Lines.Add(new BillLine
            {
                ItemId = itemId, Name = item.Name + (pack > 1 ? $" (pack of {pack:0.###})" : ""), BatchId = batchId,
                Qty = Math.Round(Num(l["qty"]), 3), PackQty = pack, Mrp = phoneMrp, Price = Money.R2(Num(l["price"])),
                GstRate = item.GstRate, Hsn = item.Hsn, SoldByWeight = item.SoldByWeight, UnitText = item.UnitText,
            });
        }

        var total = bill.Payable;
        var pay = new Payment();
        switch (mode)
        {
            case "UPI": pay.Upi = total; break;
            case "CARD": pay.Card = total; break;
            default: pay.Cash = total; pay.Tendered = total; break;
        }
        var reference = Str(n["ref"]);
        var phoneTotal = Num(n["total"]);
        var note = "offline " + reference + (Math.Abs(phoneTotal - total) > 0.005 && phoneTotal > 0 ? $" (phone showed Rs {phoneTotal:0.00})" : "");
        var (id, billNo, t) = Sales.Save(con, bill, pay, label: "Phone", ts: Ts(Str(n["ts"])), forceStock: true, beforeCommit: sid =>
        {
            Sales.Log(con, sid, "PHONE", note.Trim());
            Db.Run(con, "INSERT INTO phone_sync(uid, kind, pc_id, note) VALUES ($u,'BILL',$i,$n)", ("$u", uid), ("$i", sid), ("$n", reference));
        });
        return new { uid, ok = true, sale_id = id, bill_no = billNo, total = t };
    }

    /// <summary>
    /// The batch a phone line is billed from: the asked batch if its MRP matches, else this item's batch with that MRP
    /// (live first, newest first), else a batch whose MRP was that before a change in Items (F5). Null = no such MRP.
    /// </summary>
    static long? BatchForMrp(SqliteConnection con, long itemId, long? asked, double mrp, double pack)
    {
        bool Same(object? m) => m != null && Math.Abs(Money.R2(Convert.ToDouble(m, CultureInfo.InvariantCulture) * pack) - mrp) < 0.005;
        if (asked is { } a)
        {
            var b = Db.Rows(con, "SELECT mrp FROM batches WHERE id=$b AND item_id=$i", ("$b", a), ("$i", itemId)).FirstOrDefault();
            if (b != null && Same(b["mrp"])) return a;
        }
        foreach (var r in Db.Rows(con, "SELECT id, mrp FROM batches WHERE item_id=$i ORDER BY active DESC, received_on DESC, id DESC", ("$i", itemId)))
            if (Same(r["mrp"])) return Convert.ToInt64(r["id"]);
        foreach (var r in Db.Rows(con, """
                 SELECT c.batch_id, c.old_value FROM batch_changes c JOIN batches b ON b.id=c.batch_id
                 WHERE b.item_id=$i AND c.field='mrp' AND c.old_value IS NOT NULL ORDER BY c.id DESC
                 """, ("$i", itemId)))
            if (double.TryParse((string?)r["old_value"], NumberStyles.Float, CultureInfo.InvariantCulture, out var old) && Same(old))
                return Convert.ToInt64(r["batch_id"]);
        return null;
    }

    static long? Synced(SqliteConnection con, string uid, string kind) =>
        Db.Scalar(con, "SELECT pc_id FROM phone_sync WHERE uid=$u AND kind=$k", ("$u", uid), ("$k", kind)) is { } v ? Convert.ToInt64(v) : null;

    /// <summary>"2026-12-19 10:42:05" from the phone, or null (now) when it is missing, odd or in the future.</summary>
    static string? Ts(string s)
    {
        if (!DateTime.TryParseExact(s, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)) return null;
        if (t > DateTime.Now.AddMinutes(10) || t < DateTime.Now.AddDays(-60)) return null;
        return t.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    }

    static string Str(JsonNode? n)
    {
        if (n == null) return "";
        try { return n.GetValueKind() == JsonValueKind.String ? ((string?)n ?? "").Trim() : n.ToJsonString().Trim('"').Trim(); }
        catch { return ""; }
    }

    static double Num(JsonNode? n)
    {
        if (n == null) return 0;
        try
        {
            return n.GetValueKind() switch
            {
                JsonValueKind.Number => n.GetValue<double>(),
                JsonValueKind.String => double.TryParse((string?)n, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0,
                _ => 0,
            };
        }
        catch { return 0; }
    }
}
