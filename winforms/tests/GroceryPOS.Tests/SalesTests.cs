using GroceryPOS.Core;
using Microsoft.Data.Sqlite;

namespace GroceryPOS.Tests;

/// <summary>A fresh pos.db in the temp folder with a few items, deleted afterwards.</summary>
public sealed class TempDb : IDisposable
{
    public readonly string Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"pos-test-{Guid.NewGuid():N}.db");
    public readonly SqliteConnection Con;

    public TempDb()
    {
        Con = Db.Connect(Path);
        Db.Init(Con);
    }

    public long Item(string name, double gst = 5, string? plu = null, bool byWeight = false)
        => Db.Insert(Con, "INSERT INTO items(name, gst_rate, plu, sold_by_weight) VALUES ($n,$g,$p,$w)",
                     ("$n", name), ("$g", gst), ("$p", plu), ("$w", byWeight ? 1 : 0));

    public long Batch(long item, double mrp, double price, double qty, string on = "2026-12-01")
        => Db.Insert(Con, "INSERT INTO batches(item_id, mrp, sell_price, qty, received_on) VALUES ($i,$m,$p,$q,$d)",
                     ("$i", item), ("$m", mrp), ("$p", price), ("$q", qty), ("$d", on));

    public void Code(string code, long item, double pack = 1)
        => Db.Run(Con, "INSERT INTO barcodes(barcode, item_id, pack_qty) VALUES ($c,$i,$p)", ("$c", code), ("$i", item), ("$p", pack));

    public double Stock(long batch) => Convert.ToDouble(Db.Scalar(Con, "SELECT qty FROM batches WHERE id=$b", ("$b", batch)));

    public void Dispose()
    {
        Con.Dispose();
        SqliteConnection.ClearAllPools();
        foreach (var f in Directory.GetFiles(System.IO.Path.GetTempPath(), System.IO.Path.GetFileName(Path) + "*")) File.Delete(f);
    }
}

public class ScanTests
{
    [Fact]
    public void Barcode_gives_one_price_and_keeps_leading_zeros()
    {
        using var t = new TempDb();
        var it = t.Item("Salt 1kg");
        t.Batch(it, 28, 26, 10);
        t.Code("0012345678905", it);
        var r = Scan.Code(t.Con, " 0012345678905\r\n");
        Assert.False(r.NeedsChoice);
        Assert.Equal(26, r.Options[0].Price);
        Assert.Equal(1, r.Qty);
    }

    [Fact]
    public void Two_mrps_in_stock_need_the_picker_and_same_prices_merge()
    {
        using var t = new TempDb();
        var it = t.Item("Tea 250g");
        t.Batch(it, 91, 91, 3, "2026-11-01");
        t.Batch(it, 91, 91, 2, "2026-11-15");   // same price: merged with the first
        t.Batch(it, 95, 95, 5, "2026-12-01");
        t.Code("8901058851427", it);
        var r = Scan.Code(t.Con, "8901058851427");
        Assert.True(r.NeedsChoice);
        Assert.Equal(2, r.Options.Count);
        Assert.Equal(5, r.Options[0].Stock);    // oldest first (FIFO)
    }

    [Fact]
    public void Multipack_barcode_multiplies_mrp_and_price()
    {
        using var t = new TempDb();
        var it = t.Item("Soap");
        t.Batch(it, 40, 38, 20);
        t.Code("96385074", it, pack: 4);
        var r = Scan.Code(t.Con, "96385074");
        Assert.Equal(160, r.Options[0].Mrp);
        Assert.Equal(152, r.Options[0].Price);
        Assert.Equal(4, r.PackQty);
    }

    [Fact]
    public void Scale_label_gives_kg_from_plu()
    {
        using var t = new TempDb();
        var it = t.Item("Onion", plu: "42", byWeight: true);
        t.Batch(it, 60, 50, 100);
        var body = "210004201250";
        var r = Scan.Code(t.Con, body + Barcode.EanCheckDigit(body));
        Assert.True(r.FromScale);
        Assert.Equal(1.25, r.Qty);
        Assert.Equal(it, r.Item.Id);
    }

    [Fact]
    public void Misread_unknown_and_no_price_are_told_apart()
    {
        using var t = new TempDb();
        Assert.Equal(422, Assert.Throws<PosException>(() => Scan.Code(t.Con, "8901058851428")).Code);
        Assert.Equal(404, Assert.Throws<PosException>(() => Scan.Code(t.Con, "8901058851427")).Code);
        var it = t.Item("New item");
        t.Code("8901058851427", it);
        Assert.Equal(409, Assert.Throws<PosException>(() => Scan.Code(t.Con, "8901058851427")).Code);
    }

    [Fact]
    public void Search_finds_by_words_and_plu()
    {
        using var t = new TempDb();
        t.Item("Toor Dal 1kg");
        t.Item("Onion", plu: "42");
        Assert.Single(Scan.Search(t.Con, "toor 1kg"));
        Assert.Equal("Onion", Scan.Search(t.Con, "42")[0].Name);
    }

    [Theory]
    [InlineData("250", true, 0.25)]
    [InlineData("250g", true, 0.25)]
    [InlineData("1.5", true, 1.5)]
    [InlineData("2", true, 2)]
    [InlineData("3", false, 3)]
    public void Qty_parses_pieces_and_weights(string text, bool byWeight, double expected) =>
        Assert.Equal(expected, Qty.Parse(text, byWeight));

    [Fact]
    public void Qty_refuses_half_pieces_and_spots_a_scan()
    {
        Assert.Null(Qty.Parse("1.5", false));
        Assert.Null(Qty.Parse("0", false));
        Assert.True(Qty.LooksLikeBarcode("8901058851427"));
        Assert.False(Qty.LooksLikeBarcode("12"));
    }
}

public class SaleTests
{
    static BillLine Line(long item, long batch, double qty, double mrp, double price, double pack = 1) =>
        new() { ItemId = item, BatchId = batch, Name = "x", Qty = qty, Mrp = mrp, Price = price, PackQty = pack, GstRate = 5 };

    [Fact]
    public void Totals_discount_and_round_off()
    {
        var b = new BillDraft { Lines = { Line(1, 1, 3, 35, 33.5), Line(2, 2, 1, 10, 9.75) } };
        Assert.Equal(110.25, b.Gross);
        b.DiscPct = 10;
        Assert.Equal(11.03, b.Discount);   // 11.025 rounds away from zero
        Assert.Equal(99, b.Payable);
        Assert.Equal(-0.22, b.RoundOff);
        Assert.Equal(15.78, b.Savings);    // (35-33.5)*3 + (10-9.75) + 11.03 discount
    }

    [Fact]
    public void Save_takes_stock_from_the_batch_and_records_split_payment()
    {
        using var t = new TempDb();
        var it = t.Item("Soap");
        var b = t.Batch(it, 40, 38, 20);
        var bill = new BillDraft { Lines = { Line(it, b, 2, 160, 152, pack: 4) } };   // two 4-packs
        var r = Sales.Save(t.Con, bill, new Payment { Cash = 104, Upi = 200, Tendered = 110 });
        Assert.Equal(12, t.Stock(b));
        Assert.Equal("B000001", r.BillNo);
        var d = Sales.Load(t.Con, r.Id);
        Assert.Equal("SPLIT", d.Mode);
        Assert.Equal(200, d.Paid("UPI"));
        Assert.Equal(6, d.Change);
        Assert.Equal(4, d.Lines[0].PackQty);
    }

    [Fact]
    public void Price_above_mrp_and_wrong_payment_are_refused_and_nothing_is_saved()
    {
        using var t = new TempDb();
        var it = t.Item("Tea");
        var b = t.Batch(it, 95, 95, 10);
        Assert.Throws<PosException>(() => Sales.Save(t.Con, new BillDraft { Lines = { Line(it, b, 1, 95, 96) } }, Payment.AllCash(96)));
        Assert.Throws<PosException>(() => Sales.Save(t.Con, new BillDraft { Lines = { Line(it, b, 1, 95, 95) } }, Payment.AllCash(90)));
        Assert.Equal(10, t.Stock(b));
        Assert.Equal(0L, (long)Db.Scalar(t.Con, "SELECT COUNT(*) FROM sales")!);
    }

    [Fact]
    public void Credit_needs_a_customer_and_shows_as_owed()
    {
        using var t = new TempDb();
        var it = t.Item("Rice");
        var b = t.Batch(it, 60, 60, 10);
        var bill = new BillDraft { Lines = { Line(it, b, 1, 60, 60) } };
        Assert.Throws<PosException>(() => Sales.Save(t.Con, bill, new Payment { Credit = 60 }));
        Sales.Save(t.Con, bill, new Payment { Credit = 60, CustomerName = "murugan", CustomerMobile = "9876543210" });
        var c = Assert.Single(Sales.FindCustomers(t.Con, "987"));
        Assert.Equal("MURUGAN", c.Name);
        Assert.Equal(60, c.Outstanding);
    }

    [Fact]
    public void Edit_keeps_the_bill_number_and_moves_stock_right()
    {
        using var t = new TempDb();
        var it = t.Item("Oil");
        var b = t.Batch(it, 150, 145, 10);
        var r = Sales.Save(t.Con, new BillDraft { Lines = { Line(it, b, 3, 150, 145) } }, Payment.AllCash(435));
        Assert.Equal(7, t.Stock(b));
        var draft = Sales.Load(t.Con, r.Id).ToDraft();
        draft.Lines[0].Qty = 1;
        var e = Sales.Save(t.Con, draft, Payment.AllCash(145), editId: r.Id);
        Assert.Equal(r.BillNo, e.BillNo);
        Assert.Equal(9, t.Stock(b));
        Assert.Equal(1L, (long)Db.Scalar(t.Con, "SELECT COUNT(*) FROM sales")!);
    }

    [Fact]
    public void Cancel_puts_stock_back_once()
    {
        using var t = new TempDb();
        var it = t.Item("Oil");
        var b = t.Batch(it, 150, 145, 10);
        var r = Sales.Save(t.Con, new BillDraft { Lines = { Line(it, b, 2, 150, 145) } }, Payment.AllCash(290));
        Sales.Cancel(t.Con, r.Id, "test");
        Assert.Equal(10, t.Stock(b));
        Assert.Throws<PosException>(() => Sales.Cancel(t.Con, r.Id));
        Assert.Equal(10, t.Stock(b));
        Assert.True(Sales.Load(t.Con, r.Id).Cancelled);
    }

    [Fact]
    public void No_negative_stock_when_the_setting_says_so()
    {
        using var t = new TempDb();
        Db.Run(t.Con, "UPDATE settings SET value='0' WHERE key='allow_negative_stock'");
        var it = t.Item("Oil");
        var b = t.Batch(it, 150, 145, 1);
        Assert.Throws<PosException>(() => Sales.Save(t.Con, new BillDraft { Lines = { Line(it, b, 2, 150, 145) } }, Payment.AllCash(290)));
    }

    [Fact]
    public void Second_print_is_a_duplicate()
    {
        using var t = new TempDb();
        var it = t.Item("Oil");
        var b = t.Batch(it, 150, 145, 5);
        var r = Sales.Save(t.Con, new BillDraft { Lines = { Line(it, b, 1, 150, 145) } }, Payment.AllCash(145));
        Assert.False(Sales.LogPrint(t.Con, r.Id));
        Assert.True(Sales.LogPrint(t.Con, r.Id));
    }
}
