using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GroceryPOS.Core;

namespace GroceryPOS.Tests;

/// <summary>The phone app's service: same pages and PIN API as the old web app, bills saved through Sales.Save.</summary>
public sealed class PhoneTests : IAsyncLifetime
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "pos-phone-" + Guid.NewGuid().ToString("N"));
    string _db = "";
    PhoneServer? _server;
    HttpClient _http = new();
    long _tea, _salt, _teaOld, _teaNew, _saltBatch;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        _db = Path.Combine(_dir, "pos.db");
        using (var con = Db.Connect(_db))
        {
            Db.Init(con);
            Db.Run(con, "UPDATE settings SET value='4321' WHERE key='owner_pin'");
            Db.Run(con, "UPDATE settings SET value='shop@upi' WHERE key='upi_id'");
            _tea = Db.Insert(con, "INSERT INTO items(name, gst_rate) VALUES ('Red Label Tea 250g', 5)");
            _teaOld = Db.Insert(con, "INSERT INTO batches(item_id, mrp, sell_price, qty, received_on) VALUES ($i, 91, 91, 3, '2026-11-01')", ("$i", _tea));
            _teaNew = Db.Insert(con, "INSERT INTO batches(item_id, mrp, sell_price, qty, received_on) VALUES ($i, 95, 95, 10, '2026-12-01')", ("$i", _tea));
            _salt = Db.Insert(con, "INSERT INTO items(name, gst_rate) VALUES ('Tata Salt 1kg', 0)");
            _saltBatch = Db.Insert(con, "INSERT INTO batches(item_id, mrp, sell_price, qty, received_on) VALUES ($i, 28, 26, 50, '2026-12-01')", ("$i", _salt));
            Db.Run(con, "INSERT INTO barcodes VALUES ('8901058851427', $i, 1)", ("$i", _salt));
        }
        int port = 18000 + Random.Shared.Next(2000);
        _server = await PhoneServer.StartAsync(port, _db);
        _http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
        _http.DefaultRequestHeaders.Add("X-PIN", "4321");
    }

    public async Task DisposeAsync()
    {
        _http.Dispose();
        if (_server != null) await _server.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch { }
    }

    async Task<JsonElement> Get(string path) => await _http.GetFromJsonAsync<JsonElement>(path);

    [Fact]
    public async Task Pages_and_version_answer_like_the_web_app()
    {
        Assert.Contains("version", await _http.GetStringAsync("/api/version"));     // the phone app's "is this the POS?" check
        Assert.Contains("VSV Bill", await _http.GetStringAsync("/m"));
        Assert.Contains("Owner view", await _http.GetStringAsync("/owner"));
        Assert.Contains("async function api", await _http.GetStringAsync("/static/common.js"));
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync("/static/nothing.js")).StatusCode);
    }

    [Fact]
    public async Task Wrong_pin_is_refused()
    {
        using var bad = new HttpClient { BaseAddress = _http.BaseAddress };
        bad.DefaultRequestHeaders.Add("X-PIN", "1111");
        Assert.Equal(HttpStatusCode.Unauthorized, (await bad.GetAsync("/api/owner/info")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await bad.GetAsync("/api/owner/dashboard")).StatusCode);
        Assert.True((await Get("/api/owner/info")).GetProperty("upi").GetBoolean());
    }

    [Fact]
    public async Task Two_mrps_show_the_picker_and_one_price_adds_at_once()
    {
        var tea = await Get($"/api/owner/scan?item_id={_tea}");
        Assert.Equal("choose", tea.GetProperty("status").GetString());
        Assert.Equal(2, tea.GetProperty("options").GetArrayLength());

        var salt = await Get("/api/owner/scan?code=8901058851427");
        Assert.Equal("ok", salt.GetProperty("status").GetString());
        Assert.Equal(26, salt.GetProperty("line").GetProperty("price").GetDouble());
        Assert.Equal(_saltBatch, salt.GetProperty("line").GetProperty("batch_id").GetInt64());

        var misread = await _http.GetAsync("/api/owner/scan?code=8901058851428");
        Assert.Equal(422, (int)misread.StatusCode);
        Assert.Single((await Get("/api/owner/items?q=tata")).EnumerateArray());
    }

    [Fact]
    public async Task Phone_bill_is_saved_with_stock_payment_and_upi_qr()
    {
        var r = await _http.PostAsJsonAsync("/api/owner/sales", new
        {
            lines = new object[]
            {
                new { item_id = _salt, batch_id = _saltBatch, qty = 2, pack_qty = 1, mrp = 28, price = 26 },
                new { item_id = _tea, batch_id = _teaOld, qty = 1, pack_qty = 1, mrp = 91, price = 91 },
            },
            discount = 3, payment_mode = "UPI",
        });
        Assert.True(r.IsSuccessStatusCode, await r.Content.ReadAsStringAsync());
        var saved = await r.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(140, saved.GetProperty("total").GetDouble());          // 52 + 91 - 3

        var d = await Get("/api/owner/sales/" + saved.GetProperty("sale_id").GetInt64());
        Assert.Equal("UPI", d.GetProperty("payment_mode").GetString());
        Assert.StartsWith("<svg", d.GetProperty("upi_qr").GetString());

        using var con = Db.Connect(_db);
        Assert.Equal(48.0, Convert.ToDouble(Db.Scalar(con, "SELECT qty FROM batches WHERE id=$b", ("$b", _saltBatch))));
        Assert.Equal("Phone", Db.Scalar(con, "SELECT customer FROM sales"));
        Assert.Equal(140.0, Convert.ToDouble(Db.Scalar(con, "SELECT amount FROM sale_payments WHERE mode='UPI'")));

        var dash = await Get("/api/owner/dashboard");
        Assert.Equal(140, dash.GetProperty("today").GetProperty("by_mode").GetProperty("UPI").GetDouble());
        Assert.Equal(1, dash.GetProperty("today").GetProperty("bills").GetInt64());
    }

    [Fact]
    public async Task Price_above_the_batch_mrp_is_refused_whatever_the_phone_sends()
    {
        // the phone claims MRP 120; the batch says 91
        var r = await _http.PostAsJsonAsync("/api/owner/sales", new
        {
            lines = new[] { new { item_id = _tea, batch_id = _teaOld, qty = 1, pack_qty = 1, mrp = 120, price = 100 } },
            discount = 0, payment_mode = "CASH",
        });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("above MRP", await r.Content.ReadAsStringAsync());
        using var con = Db.Connect(_db);
        Assert.Equal(0L, Db.Scalar(con, "SELECT COUNT(*) FROM sales"));
    }

    [Fact]
    public async Task Billing_off_in_settings_blocks_phone_bills_but_not_today_view()
    {
        using (var con = Db.Connect(_db)) Db.Run(con, "UPDATE settings SET value='0' WHERE key='phone_billing'");
        Assert.Equal(HttpStatusCode.Forbidden, (await _http.GetAsync("/api/owner/scan?code=8901058851427")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync("/api/owner/dashboard")).StatusCode);
    }
}
