using System.Net;
using System.Text;
using System.Text.Json;
using GroceryPOS.Core;

namespace GroceryPOS.Tests;

/// <summary>
/// vsvbill (PC) against vsvapp (phone) versions. If a change here breaks the "0.4.0" tests, phones in use would stop working:
/// keep the old messages working, or raise PhoneServer.MinPhoneProtocol so those phones are told to update.
/// </summary>
public sealed class PhoneVersionTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "pos-ver-" + Guid.NewGuid().ToString("N"));
    readonly string _db;
    readonly long _salt, _batch;

    public PhoneVersionTests()
    {
        Directory.CreateDirectory(_dir);
        _db = Path.Combine(_dir, "pos.db");
        using var con = Db.Connect(_db);
        Db.Init(con);
        _salt = Db.Insert(con, "INSERT INTO items(name) VALUES ('Tata Salt 1kg')");
        _batch = Db.Insert(con, "INSERT INTO batches(item_id, mrp, sell_price, qty, received_on) VALUES ($i, 28, 26, 10, '2026-12-01')", ("$i", _salt));
        Db.Run(con, "INSERT INTO barcodes VALUES ('8901058851427', $i, 1)", ("$i", _salt));
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch { }
    }

    async Task With(int minPhone, string? protocol, Func<HttpClient, Task> work)
    {
        int port = 23000 + Random.Shared.Next(2000);
        await using var server = await PhoneServer.StartAsync(port, _db, minPhone);
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
        http.DefaultRequestHeaders.Add("X-PIN", "1234");
        if (protocol != null) http.DefaultRequestHeaders.Add("X-App-Protocol", protocol);
        await work(http);
    }

    /// <summary>A bill exactly as phone app 0.4.0 writes it.</summary>
    StringContent Bill() => new($$"""
        {"items":[],"bills":[{"lines":[{"item_id":{{_salt}},"item_uid":null,"batch_id":{{_batch}},"name":"Tata Salt 1kg","qty":2,"pack_qty":1,"mrp":28,"price":26}],
        "discount":0,"payment_mode":"CASH","total":52,"uid":"v-1","ref":"M0001","ts":"{{DateTime.Today.AddDays(-1):yyyy-MM-dd}} 10:00:00"}]}
        """, Encoding.UTF8, "application/json");

    long Count() { using var con = Db.Connect(_db); return Convert.ToInt64(Db.Scalar(con, "SELECT COUNT(*) FROM sales")); }

    [Theory]
    [InlineData(null)]      // 0.4.0 sends no number
    [InlineData("1")]
    public async Task Outdated_phone_is_told_to_update_and_nothing_is_saved(string? protocol) => await With(2, protocol, async http =>
    {
        foreach (var r in new[] { await http.PostAsync("/api/sync/push", Bill()), await http.GetAsync("/api/sync/catalog") })
        {
            Assert.Equal(426, (int)r.StatusCode);
            var e = JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("error").GetString();
            Assert.StartsWith("Please update the app", e);
        }
        Assert.Equal(0, Count());
    });

    [Fact]
    public async Task Bill_refused_for_an_old_app_is_saved_once_after_the_app_is_updated()
    {
        await With(2, null, async http => Assert.Equal(426, (int)(await http.PostAsync("/api/sync/push", Bill())).StatusCode));
        await With(2, "2", async http => Assert.Equal(HttpStatusCode.OK, (await http.PostAsync("/api/sync/push", Bill())).StatusCode));
        Assert.Equal(1, Count());
    }

    [Fact]
    public async Task A_number_that_cannot_be_read_is_refused() => await With(1, "abc", async http =>
        Assert.Equal(426, (int)(await http.GetAsync("/api/sync/catalog")).StatusCode));

    [Fact]
    public async Task Pc_tells_the_phone_its_numbers() => await With(PhoneServer.MinPhoneProtocol, null, async http =>
    {
        var v = JsonDocument.Parse(await http.GetStringAsync("/api/version")).RootElement;
        Assert.Equal(PhoneServer.SyncProtocol, v.GetProperty("sync_protocol").GetInt32());
        Assert.Equal(PhoneServer.MinPhoneProtocol, v.GetProperty("min_phone_protocol").GetInt32());
        Assert.InRange(PhoneServer.MinPhoneProtocol, 1, PhoneServer.SyncProtocol);
    });

    [Fact]
    public async Task Phone_app_0_4_0_still_works_with_this_pc()
    {
        if (PhoneServer.MinPhoneProtocol > 1) return;       // given up on purpose: those phones are told to update
        await With(PhoneServer.MinPhoneProtocol, null, async http =>
        {
            var c = JsonDocument.Parse(await http.GetStringAsync("/api/sync/catalog")).RootElement;
            foreach (var k in new[] { "shop", "upi_id", "phone_billing", "items", "barcodes" }) Assert.True(c.TryGetProperty(k, out _), k);
            foreach (var k in new[] { "id", "name", "brand", "plu", "sbw", "opts" }) Assert.True(c.GetProperty("items")[0].TryGetProperty(k, out _), k);
            foreach (var k in new[] { "b", "no", "mrp", "price", "exp", "stock" }) Assert.True(c.GetProperty("items")[0].GetProperty("opts")[0].TryGetProperty(k, out _), k);
            Assert.Equal("8901058851427", c.GetProperty("barcodes")[0][0].GetString());

            var r = await http.PostAsync("/api/sync/push", Bill());
            var b = JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("bills")[0];
            Assert.True(b.GetProperty("ok").GetBoolean(), b.ToString());
            foreach (var k in new[] { "uid", "bill_no", "total" }) Assert.True(b.TryGetProperty(k, out _), k);
        });
        Assert.Equal(1, Count());
    }
}
