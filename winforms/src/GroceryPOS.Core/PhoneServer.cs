using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using QRCoder;

namespace GroceryPOS.Core;

/// <summary>
/// The VSV Bill phone app's service on port 8765, inside the PC app (it replaces the old web app's /m, /owner
/// and /api/owner/ pages). The phone opens http://PC:8765/m; every API call carries the owner PIN (X-PIN).
/// Prices, the batch MRP picker and stock come from pos.db, and the bill is saved with Sales.Save, so the
/// phone can never charge above MRP and its bills show in F2 bills and the reports like any counter bill.
/// </summary>
public sealed class PhoneServer : IAsyncDisposable
{
    public const int DefaultPort = 8765;
    public const string Version = "winforms-3";   // 2: offline sync (/api/sync/), 3: version check with the phone app

    /// <summary>
    /// The version of the phone sync messages (/api/sync/), not of the app. The phone app sends its own number in X-App-Protocol;
    /// no header = 1 (VSV Bill phone app 0.4.0). Add 1 here and in the app (Compat.java) when the messages change. When phones on an
    /// old number can no longer work with this PC, raise MinPhoneProtocol too: they are then told to update and keep their bills.
    /// </summary>
    public const int SyncProtocol = 2;
    public const int MinPhoneProtocol = 1;
    readonly int _minPhone;

    readonly WebApplication _app;
    readonly string? _dbPath;
    readonly ConcurrentDictionary<string, (int fails, DateTime until)> _wrongPins = new();
    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = null };

    public int Port { get; private set; }

    PhoneServer(int port, string? dbPath, int minPhone)
    {
        _minPhone = minPhone;
        _dbPath = dbPath;
        var b = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        b.Logging.ClearProviders();
        b.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Any, port));
        _app = b.Build();
        Map(_app);
    }

    /// <summary>Starts listening on all network cards. Throws IOException when the port is in use.</summary>
    public static async Task<PhoneServer> StartAsync(int port = DefaultPort, string? dbPath = null, int minPhoneProtocol = MinPhoneProtocol)
    {
        var s = new PhoneServer(port, dbPath, minPhoneProtocol);
        await s._app.StartAsync();
        s.Port = port;
        return s;
    }

    public async ValueTask DisposeAsync()
    {
        try { using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2)); await _app.StopAsync(cts.Token); } catch { }
        await _app.DisposeAsync();
    }

    /// <summary>This PC's Wi-Fi / LAN / hotspot IPv4 addresses, for typing into the phone app.</summary>
    public static List<string> LanAddresses()
    {
        var ips = new SortedSet<string>();
        try
        {
            using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            s.Connect("10.255.255.255", 1);       // no packet is sent; picks the LAN card
            if (s.LocalEndPoint is IPEndPoint ep) ips.Add(ep.Address.ToString());
        }
        catch { }
        try
        {
            foreach (var a in Dns.GetHostAddresses(Dns.GetHostName()))
                if (a.AddressFamily == AddressFamily.InterNetwork) ips.Add(a.ToString());
        }
        catch { }
        return ips.Where(ip => !ip.StartsWith("127.") && !ip.StartsWith("169.254.")).ToList();
    }

    // ---------------------------------------------------------------- routes

    void Map(WebApplication app)
    {
        app.MapGet("/", () => Results.Redirect("/m"));
        app.MapGet("/m", () => Page("mobile.html"));
        app.MapGet("/owner", () => Page("owner.html"));
        app.MapGet("/static/{file}", (string file) => Page(file));
        app.MapGet("/favicon.ico", () => Results.NoContent());
        app.MapGet("/api/version", () => Results.Json(new
        {
            version = Version, app = "VSV Bill (PC)", sync_protocol = SyncProtocol, min_phone_protocol = _minPhone,
        }, Json));

        app.MapGet("/api/owner/info", (HttpContext h) => Owner(h, false, con =>
        {
            var cfg = Db.Settings(con);
            return new
            {
                shop = cfg.GetValueOrDefault("shop_name"), version = Version,
                phone_billing = cfg.GetValueOrDefault("phone_billing", "1") == "1",
                upi = !string.IsNullOrWhiteSpace(cfg.GetValueOrDefault("upi_id")),
            };
        }));
        app.MapGet("/api/owner/dashboard", (HttpContext h) => Owner(h, false, Dashboard));
        app.MapGet("/api/owner/scan", (HttpContext h, string? code, long? item_id) => Owner(h, true, con =>
            item_id is { } id ? ScanJson(Scan.ForItem(con, ActiveItem(con, id)), null) : ScanJson(Scan.Code(con, code ?? ""), code)));
        app.MapGet("/api/owner/items", (HttpContext h, string? q) => Owner(h, true, con =>
            Scan.Search(con, q ?? "", 20).Select(i => new
            {
                id = i.Id, name = i.Name, brand = i.Brand, price = i.Price, stock = i.Stock, plu = i.Plu, sold_by_weight = i.SoldByWeight,
            }).ToList()));
        app.MapPost("/api/owner/sales", async (HttpContext h) =>
        {
            JsonNode? body;
            try { body = await JsonNode.ParseAsync(h.Request.Body); }
            catch (JsonException) { return Error("The bill could not be read", 400); }
            return Owner(h, true, con => SaveSale(con, body));
        });
        app.MapGet("/api/owner/sales/{id:long}", (HttpContext h, long id) => Owner(h, true, con => SaleJson(con, id)));

        // Offline phone billing: the phone keeps this copy to bill with no PC in reach, and sends its queue when back.
        app.MapGet("/api/sync/catalog", (HttpContext h) => OldPhone(h) ?? Owner(h, false, PhoneSync.Catalog));
        app.MapPost("/api/sync/push", async (HttpContext h) =>
        {
            if (OldPhone(h) is { } old) return old;
            JsonNode? body;
            try { body = await JsonNode.ParseAsync(h.Request.Body); }
            catch (JsonException) { return Error("The phone queue could not be read", 400); }
            return Owner(h, true, con => PhoneSync.Push(con, body));
        });
    }

    static IResult Page(string file)
    {
        var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("GroceryPOS.Core.phone." + file);
        if (s == null) return Results.NotFound();
        var type = Path.GetExtension(file) switch
        {
            ".html" => "text/html; charset=utf-8", ".css" => "text/css; charset=utf-8", ".js" => "text/javascript; charset=utf-8",
            _ => "application/octet-stream",
        };
        return new NoStoreStream(s, type);
    }

    /// <summary>A page sent with Cache-Control: no-store, so a PC update reaches the phone at once.</summary>
    sealed class NoStoreStream(Stream s, string type) : IResult
    {
        public async Task ExecuteAsync(HttpContext h)
        {
            h.Response.ContentType = type;
            h.Response.Headers.CacheControl = "no-store";
            await using (s) await s.CopyToAsync(h.Response.Body);
        }
    }

    static IResult Error(string message, int code) => Results.Json(new { error = message }, Json, statusCode: code);

    /// <summary>426 "Please update the app" when the phone app is too old for this PC; null = it may go on. Nothing is read or saved.</summary>
    IResult? OldPhone(HttpContext h)
    {
        var sent = h.Request.Headers["X-App-Protocol"].ToString();
        int phone = sent.Length == 0 ? 1 : int.TryParse(sent, out var n) ? n : 0;
        return phone >= _minPhone ? null
            : Error("Please update the app: this phone has an old VSV Bill app that does not match the shop PC. Update it from Play Store. Bills on the phone are kept.", 426);
    }

    /// <summary>Checks the PIN (5 wrong in a row = wait 30 seconds) and, for billing calls, that phone billing is on.</summary>
    IResult Owner(HttpContext h, bool billing, Func<SqliteConnection, object> work)
    {
        var who = h.Connection.RemoteIpAddress?.ToString() ?? "?";
        if (_wrongPins.TryGetValue(who, out var w) && w.until > DateTime.UtcNow)
            return Error("Too many wrong PINs - wait 30 seconds", 429);
        try
        {
            using var con = Db.Connect(_dbPath);
            var cfg = Db.Settings(con);
            if (h.Request.Headers["X-PIN"].ToString() != cfg.GetValueOrDefault("owner_pin", ""))
            {
                var fails = (w.fails + 1) % 5;
                _wrongPins[who] = (fails, fails == 0 ? DateTime.UtcNow.AddSeconds(30) : DateTime.MinValue);
                return Error("Wrong PIN", 401);
            }
            _wrongPins.TryRemove(who, out _);
            if (billing && cfg.GetValueOrDefault("phone_billing", "1") != "1")
                return Error("Phone billing is turned off in Settings on the shop PC", 403);
            return Results.Json(work(con), Json);
        }
        catch (PosException e) { return Error(e.Message, e.Code); }
        catch (SqliteException e) when (e.SqliteErrorCode == 5) { return Error("The shop PC is busy - try again", 503); }
    }

    static ItemInfo ActiveItem(SqliteConnection con, long id)
    {
        var item = Scan.Item(con, id);
        if (Convert.ToInt64(Db.Scalar(con, "SELECT active FROM items WHERE id=$i", ("$i", id)) ?? 0L) == 0)
            throw new PosException("Item not found", 404);
        return item;
    }

    // ---------------------------------------------------------------- scan / bill / dashboard

    /// <summary>{"status":"ok","line":{...}} for one price, else {"status":"choose","item":{...},"options":[...]} (same as the web app).</summary>
    public static object ScanJson(ScanResult s, string? code)
    {
        var it = s.Item;
        var name = it.Name + (s.PackQty > 1 ? $" (pack of {s.PackQty:0.###})" : "");
        var item = new JsonObject
        {
            ["item_id"] = it.Id, ["name"] = name, ["gst_rate"] = it.GstRate, ["hsn"] = it.Hsn, ["qty"] = s.Qty, ["pack_qty"] = s.PackQty,
            ["sold_by_weight"] = it.SoldByWeight, ["unit"] = it.Unit, ["net_qty"] = it.NetQty,
        };
        if (!s.NeedsChoice)
        {
            var o = s.Options[0];
            item["batch_id"] = o.BatchId; item["mrp"] = o.Mrp; item["price"] = o.Price;
            return new JsonObject { ["status"] = "ok", ["line"] = item };
        }
        var opts = new JsonArray();
        foreach (var o in s.Options)
            opts.Add(new JsonObject
            {
                ["batch_id"] = o.BatchId, ["batch_no"] = o.BatchNo, ["mrp"] = o.Mrp, ["price"] = o.Price, ["expiry"] = o.Expiry, ["stock"] = o.Stock,
            });
        return new JsonObject { ["status"] = "choose", ["item"] = item, ["options"] = opts };
    }

    /// <summary>A bill from the phone. The MRP is read again from the batch here, never taken from the phone.</summary>
    public static object SaveSale(SqliteConnection con, JsonNode? body)
    {
        var lines = body?["lines"] as JsonArray;
        if (lines == null || lines.Count == 0) throw new PosException("Bill is empty");
        var mode = ((string?)body!["payment_mode"] ?? "CASH").Trim().ToUpperInvariant();
        if (mode is not ("CASH" or "UPI" or "CARD")) throw new PosException("Payment must be Cash, UPI or Card");

        var bill = new BillDraft { DiscRs = Num(body["discount"]) };
        foreach (var n in lines)
        {
            if (n == null) continue;
            long itemId = (long)Num(n["item_id"]);
            double pack = Num(n["pack_qty"]) is > 0 and var p ? p : 1;
            var item = Scan.Item(con, itemId);
            if (n["batch_id"] is null) throw new PosException($"{item.Name}: scan it again");
            long batchId = (long)Num(n["batch_id"]);
            var b = Db.Rows(con, "SELECT item_id, mrp FROM batches WHERE id=$b", ("$b", batchId)).FirstOrDefault();
            if (b == null || Convert.ToInt64(b["item_id"]) != itemId) throw new PosException($"{item.Name}: scan it again");
            bill.Lines.Add(new BillLine
            {
                ItemId = itemId, Name = item.Name + (pack > 1 ? $" (pack of {pack:0.###})" : ""), BatchId = batchId,
                Qty = Math.Round(Num(n["qty"]), 3), PackQty = pack, Mrp = Money.R2(Convert.ToDouble(b["mrp"]) * pack),
                Price = Money.R2(Num(n["price"])), GstRate = item.GstRate, Hsn = item.Hsn, SoldByWeight = item.SoldByWeight, UnitText = item.UnitText,
            });
        }
        var pay = new Payment();
        var total = bill.Payable;
        switch (mode)
        {
            case "UPI": pay.Upi = total; break;
            case "CARD": pay.Card = total; break;
            default: pay.Cash = total; pay.Tendered = total; break;
        }
        var (id, billNo, t) = Sales.Save(con, bill, pay, label: "Phone");
        Sales.Log(con, id, "PHONE");
        return new { sale_id = id, bill_no = billNo, total = t };
    }

    static double Num(JsonNode? n)
    {
        if (n == null) return 0;
        try
        {
            return n.GetValueKind() switch
            {
                JsonValueKind.Number => n.GetValue<double>(),
                JsonValueKind.String => double.TryParse((string?)n, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0,
                _ => 0,
            };
        }
        catch { return 0; }
    }

    public static object SaleJson(SqliteConnection con, long id)
    {
        var s = Sales.Load(con, id);
        var cfg = Db.Settings(con);
        var upiId = cfg.GetValueOrDefault("upi_id", "").Trim();
        var shop = cfg.GetValueOrDefault("shop_name", "");
        return new
        {
            id = s.Id, bill_no = s.BillNo, ts = s.Ts, total = s.Total, discount = s.Discount, payment_mode = s.Mode, cancelled = s.Cancelled,
            savings = s.Savings, shop,
            lines = s.Lines.Select(l => new { name = l.Name, qty = l.Qty, mrp = l.Mrp, price = l.Price, line_total = l.Amount }).ToList(),
            upi_qr = upiId.Length > 0 && !s.Cancelled ? UpiQrSvg(upiId, shop, s.Total, s.BillNo) : "",
        };
    }

    public static string UpiLink(string upiId, string payee, double amount, string note) =>
        $"upi://pay?pa={Uri.EscapeDataString(upiId)}&pn={Uri.EscapeDataString(payee)}&am={amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}&cu=INR&tn={Uri.EscapeDataString(note)}";

    static string UpiQrSvg(string upiId, string shop, double amount, string billNo)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(UpiLink(upiId, shop, amount, billNo), QRCodeGenerator.ECCLevel.M);
        var svg = new SvgQRCode(data).GetGraphic(6, "#000000", "#ffffff", true, SvgQRCode.SizingMode.ViewBoxAttribute);
        var at = svg.IndexOf("<svg", StringComparison.Ordinal);
        return at > 0 ? svg[at..] : svg;
    }

    /// <summary>The owner's Today view: same fields as the web app's /api/owner/dashboard.</summary>
    public static object Dashboard(SqliteConnection con)
    {
        var cfg = Db.Settings(con);
        var today = DateTime.Today.ToString("yyyy-MM-dd");
        int days = int.TryParse(cfg.GetValueOrDefault("expiry_alert_days", "30"), out var d) ? d : 30;

        var head = Db.Rows(con, "SELECT COUNT(*) bills, COALESCE(SUM(total),0) total, COALESCE(SUM(discount),0) discount FROM sales WHERE date(ts)=$d AND cancelled=0", ("$d", today))[0];
        // split bills count in each mode; a web-app bill (no payment rows) counts in its own mode
        var byMode = new Dictionary<string, double>();
        foreach (var r in Db.Rows(con, """
                 SELECT p.mode, SUM(p.amount) amt FROM sale_payments p JOIN sales s ON s.id=p.sale_id
                 WHERE date(s.ts)=$d AND s.cancelled=0 GROUP BY p.mode
                 UNION ALL
                 SELECT s.payment_mode, SUM(s.total) FROM sales s
                 WHERE date(s.ts)=$d AND s.cancelled=0 AND NOT EXISTS (SELECT 1 FROM sale_payments p WHERE p.sale_id=s.id) GROUP BY s.payment_mode
                 """, ("$d", today)))
        {
            var m = (string)r["mode"]!;
            byMode[m] = Money.R2(byMode.GetValueOrDefault(m) + Convert.ToDouble(r["amt"]));
        }
        var profit = Convert.ToDouble(Db.Scalar(con, """
            SELECT COALESCE(SUM(sl.line_total - sl.stock_qty * COALESCE(b.cost_price,0)),0)
            FROM sale_lines sl JOIN sales s ON s.id=sl.sale_id LEFT JOIN batches b ON b.id=sl.batch_id
            WHERE date(s.ts)=$d AND s.cancelled=0
            """, ("$d", today)) ?? 0.0);
        double discount = Convert.ToDouble(head["discount"]);

        var week = new List<object>();
        for (int i = 6; i >= 0; i--)
        {
            var day = DateTime.Today.AddDays(-i).ToString("yyyy-MM-dd");
            week.Add(new { date = day, total = Money.R2(Convert.ToDouble(Db.Scalar(con, "SELECT COALESCE(SUM(total),0) FROM sales WHERE date(ts)=$d AND cancelled=0", ("$d", day)) ?? 0.0)) });
        }

        return new
        {
            today = new
            {
                date = today, bills = Convert.ToInt64(head["bills"]), total = Money.R2(Convert.ToDouble(head["total"])), discount = Money.R2(discount),
                by_mode = byMode, gross_profit = Money.R2(profit - discount),
            },
            week,
            top_items = Db.Rows(con, """
                SELECT sl.item_id, sl.name, SUM(sl.qty) qty, ROUND(SUM(sl.line_total),2) amount
                FROM sale_lines sl JOIN sales s ON s.id=sl.sale_id
                WHERE date(s.ts)=$d AND s.cancelled=0 GROUP BY sl.item_id ORDER BY amount DESC LIMIT 10
                """, ("$d", today)),
            low_stock = Db.Rows(con, """
                SELECT i.id, i.name, i.reorder_level,
                       COALESCE((SELECT SUM(qty) FROM batches b WHERE b.item_id=i.id AND b.active=1),0) stock
                FROM items i WHERE i.active=1 AND i.reorder_level > 0
                AND COALESCE((SELECT SUM(qty) FROM batches b WHERE b.item_id=i.id AND b.active=1),0) <= i.reorder_level
                ORDER BY stock
                """),
            expiring = Db.Rows(con, """
                SELECT b.id batch_id, i.name, b.batch_no, b.mrp, b.qty, b.expiry,
                       CAST(julianday(b.expiry) - julianday(date('now','localtime')) AS INTEGER) days_left
                FROM batches b JOIN items i ON i.id=b.item_id
                WHERE b.active=1 AND b.qty > 0 AND b.expiry IS NOT NULL AND b.expiry <= $lim
                ORDER BY b.expiry
                """, ("$lim", DateTime.Today.AddDays(days).ToString("yyyy-MM-dd"))),
            recent = Db.Rows(con, "SELECT id, bill_no, ts, total, payment_mode, customer, cancelled FROM sales ORDER BY id DESC LIMIT 15"),
            shop = cfg.GetValueOrDefault("shop_name"),
        };
    }
}
