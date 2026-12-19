using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GroceryPOS.Core;

namespace GroceryPOS.Tests;

/// <summary>Offline phone billing: the catalog the phone keeps, and the queue of bills and new items it sends back.</summary>
public sealed class PhoneSyncTests : IAsyncLifetime
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "pos-sync-" + Guid.NewGuid().ToString("N"));
    string _db = "";
    PhoneServer? _server;
    HttpClient _http = new();
    long _tea, _teaOld, _teaNew, _salt, _saltBatch, _rice;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        _db = Path.Combine(_dir, "pos.db");
        using (var con = Db.Connect(_db))
        {
            Db.Init(con);
            Db.Run(con, "UPDATE settings SET value='4321' WHERE key='owner_pin'");
            Db.Run(con, "UPDATE settings SET value='0' WHERE key='allow_negative_stock'");
            _tea = Db.Insert(con, "INSERT INTO items(name, gst_rate) VALUES ('Red Label Tea 250g', 5)");
            _teaOld = Db.Insert(con, "INSERT INTO batches(item_id, mrp, sell_price, qty, received_on) VALUES ($i, 91, 91, 3, '2026-11-01')", ("$i", _tea));
            _teaNew = Db.Insert(con, "INSERT INTO batches(item_id, mrp, sell_price, qty, received_on) VALUES ($i, 95, 95, 10, '2026-12-01')", ("$i", _tea));
            _salt = Db.Insert(con, "INSERT INTO items(name, gst_rate) VALUES ('Tata Salt 1kg', 0)");
            _saltBatch = Db.Insert(con, "INSERT INTO batches(item_id, mrp, sell_price, qty, received_on) VALUES ($i, 28, 26, 1, '2026-12-01')", ("$i", _salt));
            Db.Run(con, "INSERT INTO barcodes VALUES ('8901058851427', $i, 1)", ("$i", _salt));
            Db.Run(con, "INSERT INTO barcodes VALUES ('08901058851427', $i, 4)", ("$i", _salt));
            _rice = Db.Insert(con, "INSERT INTO items(name, plu, sold_by_weight) VALUES ('Ponni Rice', '101', 1)");
            Db.Insert(con, "INSERT INTO batches(item_id, mrp, sell_price, qty, received_on) VALUES ($i, 60, 55, 25, '2026-12-01')", ("$i", _rice));
            Db.Insert(con, "INSERT INTO items(name) VALUES ('No Price Yet')");
        }
        int port = 20000 + Random.Shared.Next(2000);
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

    async Task<JsonElement> Push(object body)
    {
        var r = await _http.PostAsJsonAsync("/api/sync/push", body);
        Assert.True(r.IsSuccessStatusCode, await r.Content.ReadAsStringAsync());
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    // yesterday: the PC takes a phone time from the last 60 days, so a fixed date here would fail later
    static readonly string BillTime = DateTime.Today.AddDays(-1).ToString("yyyy-MM-dd") + " 09:15:00";

    static object Bill(string uid, object[] lines, string mode = "CASH", double discount = 0) =>
        new { uid, @ref = "M-" + uid, ts = BillTime, discount, payment_mode = mode, lines };

    [Fact]
    public async Task Catalog_has_items_price_choices_barcodes_as_text_and_needs_the_pin()
    {
        var c = await _http.GetFromJsonAsync<JsonElement>("/api/sync/catalog");
        var tea = c.GetProperty("items").EnumerateArray().First(i => i.GetProperty("id").GetInt64() == _tea);
        Assert.Equal(2, tea.GetProperty("opts").GetArrayLength());                       // two MRPs: the phone shows the picker
        var codes = c.GetProperty("barcodes").EnumerateArray().Select(b => b[0].GetString()).ToList();
        Assert.Contains("08901058851427", codes);                                         // leading zero kept
        Assert.Contains(c.GetProperty("items").EnumerateArray(), i => i.GetProperty("name").GetString() == "No Price Yet" && i.GetProperty("opts").GetArrayLength() == 0);

        using var bad = new HttpClient { BaseAddress = _http.BaseAddress };
        bad.DefaultRequestHeaders.Add("X-PIN", "0000");
        Assert.Equal(HttpStatusCode.Unauthorized, (await bad.GetAsync("/api/sync/catalog")).StatusCode);
    }

    [Fact]
    public async Task Offline_bill_is_saved_once_with_its_phone_time_even_below_zero_stock()
    {
        var bill = Bill("b1", [
            new { item_id = _salt, batch_id = _saltBatch, qty = 3, pack_qty = 1, mrp = 28, price = 26 },   // only 1 in stock
            new { item_id = _tea, batch_id = _teaOld, qty = 1, pack_qty = 1, mrp = 91, price = 91 },
        ], "UPI", discount: 4);
        var r = await Push(new { bills = new[] { bill } });
        var b = r.GetProperty("bills")[0];
        Assert.True(b.GetProperty("ok").GetBoolean(), b.ToString());
        Assert.Equal(165, b.GetProperty("total").GetDouble());                            // 78 + 91 - 4

        var again = await Push(new { bills = new[] { bill } });                          // the reply was lost: sent again
        Assert.Equal(b.GetProperty("sale_id").GetInt64(), again.GetProperty("bills")[0].GetProperty("sale_id").GetInt64());

        using var con = Db.Connect(_db);
        Assert.Equal(1L, Db.Scalar(con, "SELECT COUNT(*) FROM sales"));
        Assert.Equal(BillTime, Db.Scalar(con, "SELECT ts FROM sales"));
        Assert.Equal(-2.0, Convert.ToDouble(Db.Scalar(con, "SELECT qty FROM batches WHERE id=$b", ("$b", _saltBatch))));
        Assert.Equal(165.0, Convert.ToDouble(Db.Scalar(con, "SELECT amount FROM sale_payments WHERE mode='UPI'")));
        Assert.Contains("offline M-b1", (string)Db.Scalar(con, "SELECT note FROM sale_log WHERE action='PHONE'")!);
    }

    [Fact]
    public async Task Mrp_not_on_the_pc_is_refused_and_a_changed_mrp_is_still_accepted()
    {
        var r = await Push(new
        {
            bills = new[] { Bill("bad", [new { item_id = _tea, batch_id = _teaOld, qty = 1, pack_qty = 1, mrp = 120, price = 100 }]) },
        });
        Assert.False(r.GetProperty("bills")[0].GetProperty("ok").GetBoolean());
        Assert.Contains("not an MRP", r.GetProperty("bills")[0].GetProperty("error").GetString());

        // the owner lowered the old batch's MRP on the PC after the phone billed it at 91
        using (var con = Db.Connect(_db)) Items.UpdateBatch(con, _teaOld, 90, 90, 3, null, true, "test");
        var ok = await Push(new { bills = new[] { Bill("old-mrp", [new { item_id = _tea, batch_id = _teaOld, qty = 1, pack_qty = 1, mrp = 91, price = 91 }]) } });
        Assert.True(ok.GetProperty("bills")[0].GetProperty("ok").GetBoolean(), ok.ToString());

        // the phone's batch is gone but the MRP matches the other batch: billed from that one
        var other = await Push(new { bills = new[] { Bill("b-other", [new { item_id = _tea, batch_id = 9999, qty = 1, pack_qty = 1, mrp = 95, price = 95 }]) } });
        Assert.True(other.GetProperty("bills")[0].GetProperty("ok").GetBoolean(), other.ToString());
        using var c2 = Db.Connect(_db);
        Assert.Equal(_teaNew, Convert.ToInt64(Db.Scalar(c2, "SELECT batch_id FROM sale_lines WHERE mrp=95")));
        Assert.Equal(0L, Db.Scalar(c2, "SELECT COUNT(*) FROM sales WHERE id IN (SELECT pc_id FROM phone_sync WHERE uid='bad')"));
    }

    [Fact]
    public async Task New_phone_item_is_made_with_its_price_and_a_bill_can_use_it()
    {
        var r = await Push(new
        {
            items = new object[]
            {
                new { uid = "i1", name = "Gold Winner Oil 1L", barcode = "8901088100021", mrp = 180, price = 172, cost = 160 },
                new { uid = "i2", name = "Bad Code", barcode = "8901088100022", mrp = 10, price = 10 },          // check digit wrong
                new { uid = "i3", name = "Above MRP", barcode = "", mrp = 10, price = 12 },
            },
            bills = new[] { Bill("b2", [new { item_uid = "i1", qty = 2, pack_qty = 1, mrp = 180, price = 172 }]) },
        });
        var items = r.GetProperty("items");
        Assert.True(items[0].GetProperty("ok").GetBoolean(), items[0].ToString());
        Assert.False(items[1].GetProperty("ok").GetBoolean());
        Assert.False(items[2].GetProperty("ok").GetBoolean());
        Assert.True(r.GetProperty("bills")[0].GetProperty("ok").GetBoolean(), r.ToString());
        Assert.Equal(344, r.GetProperty("bills")[0].GetProperty("total").GetDouble());

        using var con = Db.Connect(_db);
        var id = items[0].GetProperty("item_id").GetInt64();
        Assert.Equal(id, Convert.ToInt64(Db.Scalar(con, "SELECT item_id FROM barcodes WHERE barcode='8901088100021'")));
        Assert.Equal(-2.0, Convert.ToDouble(Db.Scalar(con, "SELECT qty FROM batches WHERE item_id=$i", ("$i", id))));

        // sent again: no second item
        await Push(new { items = new[] { new { uid = "i1", name = "Gold Winner Oil 1L", barcode = "8901088100021", mrp = 180, price = 172 } } });
        Assert.Equal(1L, Db.Scalar(con, "SELECT COUNT(*) FROM items WHERE name='Gold Winner Oil 1L'"));
    }

    [Fact]
    public async Task Phone_item_whose_barcode_was_added_on_the_pc_joins_that_item()
    {
        var r = await Push(new { items = new[] { new { uid = "dup", name = "Salt (phone)", barcode = "8901058851427", mrp = 28, price = 26 } } });
        var it = r.GetProperty("items")[0];
        Assert.True(it.GetProperty("ok").GetBoolean());
        Assert.Equal(_salt, it.GetProperty("item_id").GetInt64());
        Assert.Contains("already on the PC", it.GetProperty("note").GetString());
    }

    [Fact]
    public async Task Billing_off_refuses_the_push_but_not_the_catalog()
    {
        using (var con = Db.Connect(_db)) Db.Run(con, "UPDATE settings SET value='0' WHERE key='phone_billing'");
        Assert.Equal(HttpStatusCode.Forbidden, (await _http.PostAsJsonAsync("/api/sync/push", new { bills = Array.Empty<object>() })).StatusCode);
        var c = await _http.GetFromJsonAsync<JsonElement>("/api/sync/catalog");
        Assert.False(c.GetProperty("phone_billing").GetBoolean());
    }
}
