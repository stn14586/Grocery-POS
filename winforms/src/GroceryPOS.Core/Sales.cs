using Microsoft.Data.Sqlite;

namespace GroceryPOS.Core;

/// <summary>One line on the bill being typed.</summary>
public sealed class BillLine
{
    public long ItemId { get; set; }
    public string Name { get; set; } = "";
    public long? BatchId { get; set; }
    public double Qty { get; set; }
    public double PackQty { get; set; } = 1;     // 4 = the barcode was a 4-pack: stock goes down by 4 x qty
    public double Mrp { get; set; }
    public double Price { get; set; }
    public double GstRate { get; set; }
    public string? Hsn { get; set; }
    public bool SoldByWeight { get; set; }
    public string UnitText { get; set; } = "pc";
    /// <summary>What was scanned or typed for this line (shown in the Code column only; not saved).</summary>
    public string Code { get; set; } = "";

    public double Amount => Money.R2(Qty * Price);
    public double StockQty => Qty * PackQty;

    /// <summary>Scanning the same pack again adds to this line (never for loose items: each weighing is its own line).</summary>
    public bool SameAs(BillLine o) =>
        !SoldByWeight && !o.SoldByWeight && ItemId == o.ItemId && BatchId == o.BatchId && PackQty == o.PackQty && Price == o.Price;

    public BillLine Copy() => (BillLine)MemberwiseClone();

    public static BillLine From(ScanResult s, PriceOption o, double qty) => new()
    {
        ItemId = s.Item.Id, Name = s.Item.Name + (s.PackQty > 1 ? $" (pack of {s.PackQty:0.###})" : ""),
        BatchId = o.BatchId, Qty = qty, PackQty = s.PackQty, Mrp = o.Mrp, Price = o.Price,
        GstRate = s.Item.GstRate, Hsn = s.Item.Hsn, SoldByWeight = s.Item.SoldByWeight, UnitText = s.Item.UnitText,
    };
}

/// <summary>The bill on the counter: lines and the F9 discount. All money GST-inclusive.</summary>
public sealed class BillDraft
{
    public List<BillLine> Lines { get; set; } = new();
    public double DiscPct { get; set; }
    public double DiscRs { get; set; }

    public double Gross => Money.R2(Lines.Sum(l => l.Amount));
    public double Discount => Math.Min(Gross, Money.R2(Gross * DiscPct / 100.0) + DiscRs);
    public double Net => Gross - Discount;
    /// <summary>Rounded to the rupee, the same as the web app (Python round(): half to even).</summary>
    public double Payable => Math.Round(Money.R2(Net), MidpointRounding.ToEven);
    public double RoundOff => Money.R2(Payable - Net);
    public double MrpValue => Money.R2(Lines.Sum(l => l.Mrp * l.Qty));
    public double Savings => Money.R2(MrpValue - Gross + Discount);
}

/// <summary>How a bill is paid: any mix of cash, UPI, card and credit (credit needs a customer).</summary>
public sealed class Payment
{
    public double Cash { get; set; }
    public double Upi { get; set; }
    public double Card { get; set; }
    public double Credit { get; set; }
    public double? Tendered { get; set; }
    public long? CustomerId { get; set; }
    public string? CustomerName { get; set; }
    public string? CustomerMobile { get; set; }

    public double Total => Money.R2(Cash + Upi + Card + Credit);
    public double Change => Tendered is { } t && Cash > 0 && t > Cash ? Money.R2(t - Cash) : 0;

    /// <summary>CASH / UPI / CARD / CREDIT when the whole bill is one mode, else SPLIT.</summary>
    public string Mode
    {
        get
        {
            var used = Parts().Where(p => p.amount > 0).Select(p => p.mode).ToList();
            return used.Count == 0 ? "CASH" : used.Count == 1 ? used[0] : "SPLIT";
        }
    }

    public IEnumerable<(string mode, double amount)> Parts() =>
        [("CASH", Cash), ("UPI", Upi), ("CARD", Card), ("CREDIT", Credit)];

    public static Payment AllCash(double amount, double? tendered = null) => new() { Cash = amount, Tendered = tendered ?? amount };
}

public sealed record Customer(long Id, string Name, string? Mobile, double Outstanding)
{
    public override string ToString() =>
        $"{(Name.Length > 24 ? Name[..24] : Name),-24} {Mobile ?? "",-11} {(Outstanding > 0.004 ? "owes " + Outstanding.ToString("0.00") : "")}";
}

public sealed record SaleSummary(long Id, string BillNo, string Ts, int Items, double Total, string Mode, string? Customer, bool Cancelled);

public sealed record GstRow(double Rate, double Taxable, double Cgst, double Sgst);

/// <summary>A saved bill read back for printing, reprinting or editing.</summary>
public sealed class SaleDetail
{
    public long Id; public string BillNo = ""; public string Ts = "";
    public double Gross, Discount, RoundOff, Total; public double? Tendered;
    public string Mode = "CASH"; public string? Customer; public string? CustomerMobile; public long? CustomerId;
    public bool Cancelled;
    public List<BillLine> Lines = new();
    public List<(string mode, double amount)> Payments = new();
    public List<GstRow> Gst = new();
    public double MrpValue => Money.R2(Lines.Sum(l => l.Mrp * l.Qty));
    public double Savings => Money.R2(Lines.Sum(l => (l.Mrp - l.Price) * l.Qty) + Discount);
    public double Paid(string mode) => Payments.Where(p => p.mode == mode).Sum(p => p.amount);
    public double Change => Tendered is { } t && Paid("CASH") > 0 && t > Paid("CASH") ? Money.R2(t - Paid("CASH")) : 0;

    /// <summary>The bill back on the counter for F2 > Edit (the discount comes back in rupees).</summary>
    public BillDraft ToDraft() => new() { Lines = Lines.Select(l => l.Copy()).ToList(), DiscRs = Discount };
}

/// <summary>Saving, editing, cancelling and reading bills (save_sale / cancel_sale / sale_detail in app/services.py).</summary>
public static class Sales
{
    public static string NextBillNo(SqliteConnection con, string prefix) =>
        $"{prefix}{Convert.ToInt64(Db.Scalar(con, "SELECT COALESCE(MAX(id),0)+1 FROM sales")):000000}";

    /// <summary>Saves a new bill, or replaces bill <paramref name="editId"/> (same bill number; its stock is put back first).
    /// <paramref name="label"/> goes in the customer column when there is no customer ("Phone" for bills from the phone app).</summary>
    public static (long Id, string BillNo, double Total) Save(SqliteConnection con, BillDraft bill, Payment pay, long? editId = null, string? label = null,
                                                              string? ts = null, bool forceStock = false, Action<long>? beforeCommit = null)
    {
        if (bill.Lines.Count == 0) throw new PosException("Bill is empty");
        var s = Db.Settings(con);
        // forceStock: a bill already handed over (made offline on the phone) is saved even if stock goes below 0
        bool allowNeg = forceStock || s.GetValueOrDefault("allow_negative_stock", "1") == "1";
        var payable = bill.Payable;

        foreach (var l in bill.Lines)
        {
            if (l.Qty <= 0) throw new PosException($"Quantity for {l.Name} must be more than 0");
            if (l.Price <= 0) throw new PosException($"{l.Name}: price must be more than 0");
            Money.CheckNotAboveMrp(l.Price, l.Mrp, l.Name + ": price");
        }
        if (bill.DiscPct < 0 || bill.DiscPct > 100 || bill.DiscRs < 0 || bill.Discount > bill.Gross + 1e-9)
            throw new PosException("Discount is invalid");
        if (pay.Parts().Any(p => p.amount < 0)) throw new PosException("Payment amounts cannot be negative");
        if (Math.Abs(pay.Total - payable) > 0.005)
            throw new PosException($"Payment Rs {pay.Total:0.00} does not match the bill Rs {payable:0.00}");
        if (pay.Cash > 0 && pay.Tendered is { } t && t + 0.005 < pay.Cash) throw new PosException("Cash received is less than the cash part");
        var custName = string.IsNullOrWhiteSpace(pay.CustomerName) ? null : pay.CustomerName.Trim().ToUpperInvariant();
        if (pay.Credit > 0 && custName == null) throw new PosException("Credit bill: the customer's name is needed");

        Db.Exec(con, "BEGIN IMMEDIATE");
        try
        {
            string billNo;
            long sid;
            if (editId is { } eid)
            {
                var old = Db.Rows(con, "SELECT bill_no, total, cancelled FROM sales WHERE id=$i", ("$i", eid)).FirstOrDefault()
                          ?? throw new PosException("Bill not found", 404);
                if (Convert.ToInt64(old["cancelled"]) != 0) throw new PosException("A cancelled bill cannot be edited");
                billNo = (string)old["bill_no"]!;
                PutStockBack(con, eid);
                Db.Run(con, "DELETE FROM sale_lines WHERE sale_id=$i", ("$i", eid));
                Db.Run(con, "DELETE FROM sale_payments WHERE sale_id=$i", ("$i", eid));
                sid = eid;
                Log(con, sid, "EDIT", $"Rs {Convert.ToDouble(old["total"]):0.00} -> Rs {payable:0.00}");
            }
            else
            {
                billNo = NextBillNo(con, s.GetValueOrDefault("bill_prefix", "B"));
                sid = 0;
            }

            // stock check per batch, after an edit has put its old stock back
            if (!allowNeg)
                foreach (var g in bill.Lines.Where(l => l.BatchId != null).GroupBy(l => l.BatchId))
                {
                    var have = Convert.ToDouble(Db.Scalar(con, "SELECT qty FROM batches WHERE id=$b", ("$b", g.Key)) ?? 0.0);
                    var need = g.Sum(l => l.StockQty);
                    if (have < need - 1e-9) throw new PosException($"Only {have:0.###} of {g.First().Name} in stock");
                }

            long? custId = custName == null ? null : CustomerFor(con, pay.CustomerId, custName, pay.CustomerMobile);
            (string, object?)[] head =
            [
                ("$n", bill.Lines.Count), ("$g", bill.Gross), ("$d", Money.R2(bill.Discount)), ("$r", bill.RoundOff),
                ("$t", payable), ("$m", pay.Mode), ("$te", pay.Cash > 0 ? pay.Tendered ?? pay.Cash : null), ("$c", custName ?? label),
            ];
            if (sid == 0)
                sid = Db.Insert(con, """
                    INSERT INTO sales(bill_no, ts, item_count, gross, discount, round_off, total, payment_mode, tendered, customer)
                    VALUES ($b,COALESCE($ts,datetime('now','localtime')),$n,$g,$d,$r,$t,$m,$te,$c)
                    """, [("$b", billNo), ("$ts", ts), .. head]);
            else
                Db.Run(con, """
                    UPDATE sales SET item_count=$n, gross=$g, discount=$d, round_off=$r, total=$t, payment_mode=$m, tendered=$te, customer=$c
                    WHERE id=$id
                    """, [("$id", sid), .. head]);

            foreach (var l in bill.Lines)
            {
                var item = Db.Rows(con, "SELECT gst_rate, hsn FROM items WHERE id=$i", ("$i", l.ItemId)).FirstOrDefault()
                           ?? throw new PosException($"{l.Name}: item no longer exists");
                Db.Run(con, """
                    INSERT INTO sale_lines(sale_id, item_id, batch_id, name, qty, stock_qty, mrp, price, gst_rate, hsn, line_total)
                    VALUES ($s,$i,$b,$n,$q,$sq,$mrp,$p,$gst,$hsn,$tot)
                    """,
                    ("$s", sid), ("$i", l.ItemId), ("$b", l.BatchId), ("$n", l.Name), ("$q", l.Qty), ("$sq", l.StockQty),
                    ("$mrp", l.Mrp), ("$p", l.Price), ("$gst", Convert.ToDouble(item["gst_rate"] ?? 0.0)), ("$hsn", item["hsn"]), ("$tot", l.Amount));
                if (l.BatchId != null)
                    Db.Run(con, "UPDATE batches SET qty = qty - $q WHERE id=$b", ("$q", l.StockQty), ("$b", l.BatchId));
            }
            foreach (var (mode, amount) in pay.Parts().Where(p => p.amount > 0))
                Db.Run(con, "INSERT INTO sale_payments(sale_id, mode, amount, customer_id) VALUES ($s,$m,$a,$c)",
                       ("$s", sid), ("$m", mode), ("$a", Money.R2(amount)), ("$c", mode == "CREDIT" ? custId : null));
            beforeCommit?.Invoke(sid);
            Db.Exec(con, "COMMIT");
            return (sid, billNo, payable);
        }
        catch
        {
            Db.Exec(con, "ROLLBACK");
            throw;
        }
    }

    static void PutStockBack(SqliteConnection con, long saleId)
    {
        foreach (var r in Db.Rows(con, "SELECT batch_id, stock_qty FROM sale_lines WHERE sale_id=$i AND batch_id IS NOT NULL", ("$i", saleId)))
            Db.Run(con, "UPDATE batches SET qty = qty + $q WHERE id=$b", ("$q", r["stock_qty"]), ("$b", r["batch_id"]));
    }

    public static void Cancel(SqliteConnection con, long saleId, string? reason = null)
    {
        Db.Exec(con, "BEGIN IMMEDIATE");
        try
        {
            var c = Db.Scalar(con, "SELECT cancelled FROM sales WHERE id=$i", ("$i", saleId)) ?? throw new PosException("Bill not found", 404);
            if (Convert.ToInt64(c) != 0) throw new PosException("Bill already cancelled");
            PutStockBack(con, saleId);
            Db.Run(con, "UPDATE sales SET cancelled=1 WHERE id=$i", ("$i", saleId));
            Log(con, saleId, "CANCEL", reason);
            Db.Exec(con, "COMMIT");
        }
        catch
        {
            Db.Exec(con, "ROLLBACK");
            throw;
        }
    }

    public static void Log(SqliteConnection con, long saleId, string action, string? note = null) =>
        Db.Run(con, "INSERT INTO sale_log(sale_id, action, note) VALUES ($s,$a,$n)", ("$s", saleId), ("$a", action), ("$n", note));

    /// <summary>Records a print. True when the bill was printed before (the copy says DUPLICATE).</summary>
    public static bool LogPrint(SqliteConnection con, long saleId)
    {
        bool before = Convert.ToInt64(Db.Scalar(con, "SELECT COUNT(*) FROM sale_log WHERE sale_id=$s AND action IN ('PRINT','REPRINT')", ("$s", saleId))) > 0;
        Log(con, saleId, before ? "REPRINT" : "PRINT");
        return before;
    }

    public static long? LastSaleId(SqliteConnection con) =>
        Db.Scalar(con, "SELECT MAX(id) FROM sales WHERE cancelled=0") is { } v ? Convert.ToInt64(v) : null;

    public static SaleDetail Load(SqliteConnection con, long saleId)
    {
        var h = Db.Rows(con, "SELECT * FROM sales WHERE id=$i", ("$i", saleId)).FirstOrDefault() ?? throw new PosException("Bill not found", 404);
        var d = new SaleDetail
        {
            Id = saleId, BillNo = (string)h["bill_no"]!, Ts = (string)h["ts"]!,
            Gross = Convert.ToDouble(h["gross"]), Discount = Convert.ToDouble(h["discount"]), RoundOff = Convert.ToDouble(h["round_off"]),
            Total = Convert.ToDouble(h["total"]), Tendered = h["tendered"] is { } te ? Convert.ToDouble(te) : null,
            Mode = (string)h["payment_mode"]!, Customer = h["customer"] as string, Cancelled = Convert.ToInt64(h["cancelled"]) != 0,
        };
        foreach (var r in Db.Rows(con, """
                 SELECT l.*, COALESCE(i.sold_by_weight,0) sbw, i.net_qty, COALESCE(i.unit,'g') unit
                 FROM sale_lines l JOIN items i ON i.id=l.item_id WHERE l.sale_id=$i ORDER BY l.id
                 """, ("$i", saleId)))
        {
            double qty = Convert.ToDouble(r["qty"]), stockQty = Convert.ToDouble(r["stock_qty"]);
            bool sbw = Convert.ToInt64(r["sbw"]) != 0;
            double? net = r["net_qty"] is { } n ? Convert.ToDouble(n) : null;
            d.Lines.Add(new BillLine
            {
                ItemId = Convert.ToInt64(r["item_id"]), Name = (string)r["name"]!, BatchId = r["batch_id"] is { } b ? Convert.ToInt64(b) : null,
                Qty = qty, PackQty = qty > 0 ? stockQty / qty : 1, Mrp = Convert.ToDouble(r["mrp"]), Price = Convert.ToDouble(r["price"]),
                GstRate = Convert.ToDouble(r["gst_rate"]), Hsn = r["hsn"] as string, SoldByWeight = sbw,
                UnitText = sbw ? "kg" : net is > 0 ? $"{net:0.###} {r["unit"]}" : "pc",
            });
        }
        foreach (var p in Db.Rows(con, "SELECT p.mode, p.amount, p.customer_id, c.mobile FROM sale_payments p LEFT JOIN customers c ON c.id=p.customer_id WHERE p.sale_id=$i ORDER BY p.id", ("$i", saleId)))
        {
            d.Payments.Add(((string)p["mode"]!, Convert.ToDouble(p["amount"])));
            if (p["customer_id"] is { } cid) { d.CustomerId = Convert.ToInt64(cid); d.CustomerMobile = p["mobile"] as string; }
        }
        if (d.Payments.Count == 0) d.Payments.Add((d.Mode, d.Total));     // a bill made by the web app
        if (d.CustomerId == null && d.Customer != null)
            foreach (var c in Db.Rows(con, "SELECT id, mobile FROM customers WHERE name=$n COLLATE NOCASE", ("$n", d.Customer)))
            { d.CustomerId = Convert.ToInt64(c["id"]); d.CustomerMobile = c["mobile"] as string; }

        foreach (var g in d.Lines.GroupBy(l => l.GstRate).OrderBy(g => g.Key))
        {
            double taxable = 0, tax = 0;
            foreach (var l in g) { var (tx, t) = Money.GstSplit(l.Amount, l.GstRate); taxable += tx; tax += t; }
            d.Gst.Add(new GstRow(g.Key, Money.R2(taxable), Money.R2(tax / 2), Money.R2(tax / 2)));
        }
        return d;
    }

    /// <summary>Bills of one day (yyyy-MM-dd), newest first.</summary>
    public static List<SaleSummary> List(SqliteConnection con, string day) =>
        Db.Rows(con, "SELECT id, bill_no, ts, item_count, total, payment_mode, customer, cancelled FROM sales WHERE substr(ts,1,10)=$d ORDER BY id DESC", ("$d", day))
          .Select(r => new SaleSummary(Convert.ToInt64(r["id"]), (string)r["bill_no"]!, (string)r["ts"]!, Convert.ToInt32(r["item_count"]),
                                       Convert.ToDouble(r["total"]), (string)r["payment_mode"]!, r["customer"] as string, Convert.ToInt64(r["cancelled"]) != 0))
          .ToList();

    // ---------------------------------------------------------------- customers

    const string CustSql = """
        SELECT c.id, c.name, c.mobile,
               COALESCE((SELECT SUM(p.amount) FROM sale_payments p JOIN sales s ON s.id=p.sale_id
                         WHERE p.customer_id=c.id AND p.mode='CREDIT' AND s.cancelled=0),0)
             - COALESCE((SELECT SUM(amount + less) FROM customer_payments cp WHERE cp.customer_id=c.id),0) owes
        FROM customers c
        """;

    static Customer ReadCust(Dictionary<string, object?> r) =>
        new(Convert.ToInt64(r["id"]), (string)r["name"]!, r["mobile"] as string, Money.R2(Convert.ToDouble(r["owes"])));

    /// <summary>Customers whose name or mobile contains the text.</summary>
    public static List<Customer> FindCustomers(SqliteConnection con, string text, int limit = 20) =>
        Db.Rows(con, CustSql + " WHERE c.name LIKE $q OR COALESCE(c.mobile,'') LIKE $q ORDER BY c.name LIMIT $l",
                ("$q", "%" + text.Trim() + "%"), ("$l", limit)).Select(ReadCust).ToList();

    /// <summary>The customer's id: the one picked, else one with this name, else a new customer. A mobile fills an empty one.</summary>
    static long CustomerFor(SqliteConnection con, long? pickedId, string name, string? mobile)
    {
        mobile = string.IsNullOrWhiteSpace(mobile) ? null : mobile.Trim();
        long id = pickedId ?? (Db.Scalar(con, "SELECT id FROM customers WHERE name=$n COLLATE NOCASE", ("$n", name)) is { } v ? Convert.ToInt64(v) : 0);
        if (id == 0) return Db.Insert(con, "INSERT INTO customers(name, mobile) VALUES ($n,$m)", ("$n", name), ("$m", mobile));
        if (mobile != null) Db.Run(con, "UPDATE customers SET mobile=$m WHERE id=$i AND COALESCE(mobile,'')=''", ("$m", mobile), ("$i", id));
        return id;
    }
}
