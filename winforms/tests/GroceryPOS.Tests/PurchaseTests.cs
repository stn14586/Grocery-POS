using GroceryPOS.Core;

namespace GroceryPOS.Tests;

public class PurchaseTests
{
    static PurchaseLine L(long item, double mrp, double sp, double cost, double qty, string? exp = null, string? batch = null) =>
        new() { ItemId = item, Name = "x", Mrp = mrp, SellPrice = sp, Cost = cost, Qty = qty, Expiry = exp, BatchNo = batch };

    static double Count(TempDb t, string sql) => Convert.ToDouble(Db.Scalar(t.Con, sql));

    [Fact]
    public void New_batch_then_same_prices_top_it_up()
    {
        using var t = new TempDb();
        var it = t.Item("Oil 1L");
        var r = Purchases.Save(t.Con, "Ravi Agencies", "INV-1", "2026-12-16", [L(it, 150, 145, 120, 10, "2027-06-30")], "CREDIT");
        Assert.Equal(1200, r.Total);
        Purchases.Save(t.Con, "Ravi Agencies", "INV-2", "2026-12-17", [L(it, 150, 145, 122, 5, "2027-06-30")], "CASH");
        Assert.Equal(1, Count(t, "SELECT COUNT(*) FROM batches"));
        Assert.Equal(15, Count(t, "SELECT qty FROM batches"));
        Assert.Equal(122, Count(t, "SELECT cost_price FROM batches"));        // latest cost kept
        Assert.Equal(1, Count(t, "SELECT COUNT(*) FROM suppliers"));          // same supplier reused
        Purchases.Save(t.Con, null, null, "2026-12-17", [L(it, 155, 155, 125, 4)], "CASH");
        Assert.Equal(2, Count(t, "SELECT COUNT(*) FROM batches"));             // new MRP = new batch
    }

    [Fact]
    public void Selling_price_above_mrp_is_refused_and_nothing_saved()
    {
        using var t = new TempDb();
        var it = t.Item("Tea");
        Assert.Throws<PosException>(() => Purchases.Save(t.Con, "A", null, "2026-12-16", [L(it, 95, 96, 80, 5)], "CASH"));
        Assert.Equal(0, Count(t, "SELECT COUNT(*) FROM purchases"));
        Assert.Equal(0, Count(t, "SELECT COUNT(*) FROM batches"));
    }

    [Fact]
    public void Empty_selling_price_becomes_mrp_and_credit_needs_supplier()
    {
        using var t = new TempDb();
        var it = t.Item("Tea");
        Assert.Throws<PosException>(() => Purchases.Save(t.Con, "", null, "2026-12-16", [L(it, 95, 0, 80, 5)], "CREDIT"));
        var r = Purchases.Save(t.Con, "", null, "2026-12-16", [L(it, 95, 0, 80, 5)], "CASH");
        Assert.Equal(95, Count(t, "SELECT sell_price FROM batches"));
        var p = Assert.Single(Purchases.List(t.Con, "2026-12-01", "2026-12-31"));
        Assert.Equal("CASH", p.PayMode);
        Assert.Equal(400, p.Total);
        Assert.Equal(5, Purchases.Lines(t.Con, r.Id)[0].Qty);
    }

    [Fact]
    public void Last_prices_fill_a_new_line()
    {
        using var t = new TempDb();
        var it = t.Item("Tea");
        Purchases.Save(t.Con, "A", null, "2026-12-16", [L(it, 95, 92, 80, 5)], "CASH");
        var l = Purchases.LineFor(t.Con, Scan.Item(t.Con, it));
        Assert.Equal((95.0, 92.0, 80.0), (l.Mrp, l.SellPrice, l.Cost));
    }

    [Theory]
    [InlineData("03/27", "2027-03-31")]
    [InlineData("2-2028", "2028-02-29")]
    [InlineData("15-03-2027", "2027-03-15")]
    [InlineData("15.3.27", "2027-03-15")]
    [InlineData("2027-03-15", "2027-03-15")]
    [InlineData("", "")]
    public void Expiry_is_read_as_printed_on_the_pack(string typed, string expected) =>
        Assert.Equal(expected, Purchases.ParseExpiry(typed));

    [Theory]
    [InlineData("13/27")]
    [InlineData("31-02-2027")]
    [InlineData("soon")]
    public void Bad_expiry_is_null(string typed) => Assert.Null(Purchases.ParseExpiry(typed));

    [Fact]
    public void New_item_with_barcode_scans_in_billing()
    {
        using var t = new TempDb();
        var id = Items.Create(t.Con, new Items.NewItem("Biscuit 100g", "Parle", 100, "g", "1905", 18, null, false, "8901058851427"));
        Purchases.Save(t.Con, "A", null, "2026-12-16", [L(id, 10, 10, 8, 24)], "CASH");
        var s = Scan.Code(t.Con, "8901058851427");
        Assert.Equal(id, s.Item.Id);
        Assert.Throws<PosException>(() => Items.Create(t.Con, new Items.NewItem("Other", null, null, "g", null, 5, null, false, "8901058851427")));
        Assert.Throws<PosException>(() => Items.Create(t.Con, new Items.NewItem("Misread", null, null, "g", null, 5, null, false, "8901058851428")));
    }

    [Fact]
    public void Purchase_sack_qty_is_plain_kg() => Assert.Equal(50, Qty.Parse("50", true, gramsRule: false));
}
