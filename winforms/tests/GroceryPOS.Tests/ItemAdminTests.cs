using GroceryPOS.Core;

namespace GroceryPOS.Tests;

public class ItemAdminTests
{
    [Fact]
    public void List_finds_by_words_or_code_and_shows_billing_price_and_low_stock()
    {
        using var t = new TempDb();
        var tea = t.Item("Red Label Tea 250g"); t.Batch(tea, 91, 91, 2, "2026-11-01"); t.Batch(tea, 95, 95, 10, "2026-12-01"); t.Code("036000291452", tea);
        var salt = t.Item("Tata Salt 1kg"); t.Batch(salt, 28, 26, 3);
        Db.Run(t.Con, "UPDATE items SET reorder_level=5 WHERE id=$i", ("$i", salt));
        var r = Assert.Single(Items.List(t.Con, "label tea"));
        Assert.Equal((12.0, 91.0, 2), (r.Stock, r.Price, r.PriceCount));        // FIFO: old Rs 91 batch sells first
        Assert.Equal(tea, Assert.Single(Items.List(t.Con, "0360002")).Id);       // barcode prefix keeps leading zero
        Assert.Equal(salt, Assert.Single(Items.List(t.Con, null, lowOnly: true)).Id);
    }

    [Fact]
    public void Update_checks_plu_and_hides_inactive_items()
    {
        using var t = new TempDb();
        var onion = t.Item("Onion", plu: "42", byWeight: true);
        var tomato = t.Item("Tomato");
        var n = new Items.NewItem("Tomato (loose)", null, 1, "kg", "0702", 0, "42", true, null, ReorderLevel: 5);
        Assert.Throws<PosException>(() => Items.Update(t.Con, tomato, n, true));
        Items.Update(t.Con, tomato, n with { Plu = "43" }, true);
        var d = Items.Get(t.Con, tomato);
        Assert.Equal(("Tomato (loose)", "43", true, 5.0, 0.0), (d.Name, d.Plu, d.SoldByWeight, d.ReorderLevel, d.GstRate));
        Items.Update(t.Con, onion, Items.Get(t.Con, onion) is var o ? new Items.NewItem(o.Name, o.Brand, o.NetQty, o.Unit, o.Hsn, o.GstRate, o.Plu, o.SoldByWeight, null) : null!, false);
        Assert.DoesNotContain(Items.List(t.Con, null), i => i.Id == onion);
        Assert.Contains(Items.List(t.Con, null, includeInactive: true), i => i.Id == onion);
        Assert.Throws<PosException>(() => Items.Update(t.Con, tomato, n with { GstRate = 7 }, true));
    }

    [Fact]
    public void Barcodes_keep_check_digit_and_owner_rules()
    {
        using var t = new TempDb();
        var a = t.Item("A"); var b = t.Item("B");
        Items.AddBarcode(t.Con, a, "8901058851427");
        Items.AddBarcode(t.Con, a, "8901058851427", 6);                          // same item: pack size changes
        Assert.Equal(6, Items.Get(t.Con, a).Barcodes.Single().PackQty);
        Assert.Throws<PosException>(() => Items.AddBarcode(t.Con, b, "8901058851427"));
        Assert.Throws<PosException>(() => Items.AddBarcode(t.Con, b, "8901058851428"));
        Items.RemoveBarcode(t.Con, a, "8901058851427");
        Assert.Empty(Items.Get(t.Con, a).Barcodes);
    }

    [Fact]
    public void Batch_correction_never_above_mrp_and_is_logged()
    {
        using var t = new TempDb();
        var it = t.Item("Oil"); var bt = t.Batch(it, 150, 145, 10);
        Assert.Throws<PosException>(() => Items.UpdateBatch(t.Con, bt, 150, 151, 10, null, true, null));
        Assert.Equal(0, Items.UpdateBatch(t.Con, bt, 150, 145, 10, null, true, null));
        Assert.Equal(2, Items.UpdateBatch(t.Con, bt, 150, 140, 8, null, true, "2 leaked"));
        Assert.Equal(8, t.Stock(bt));
        var c = Items.Changes(t.Con, it);
        Assert.Equal(2, c.Count);
        Assert.Contains(c, x => x.Field == "qty" && x.Old == "10" && x.New == "8" && x.Note == "2 leaked");
        Assert.Throws<PosException>(() => Items.UpdateBatch(t.Con, bt, 150, 140, 8, "31-02-2027", true, null));
    }

    [Fact]
    public void Settings_are_checked_and_empty_pin_keeps_the_old_one()
    {
        using var t = new TempDb();
        Assert.Throws<PosException>(() => ShopSettings.Save(t.Con, new Dictionary<string, string> { ["upi_id"] = "shop upi" }));
        Assert.Throws<PosException>(() => ShopSettings.Save(t.Con, new Dictionary<string, string> { ["owner_pin"] = "12" }));
        Assert.Throws<PosException>(() => ShopSettings.Save(t.Con, new Dictionary<string, string> { ["receipt_width_mm"] = "70" }));
        var n = ShopSettings.Save(t.Con, new Dictionary<string, string>
        {
            ["shop_name"] = "Sri Murugan Stores", ["upi_id"] = "murugan@okaxis", ["owner_pin"] = "", ["shop_gstin"] = "33abcde1234f1z5", ["nonsense"] = "x",
        });
        Assert.Equal(3, n);
        var s = Db.Settings(t.Con);
        Assert.Equal(("Sri Murugan Stores", "1234", "33ABCDE1234F1Z5"), (s["shop_name"], s["owner_pin"], s["shop_gstin"]));
        Assert.False(s.ContainsKey("nonsense"));
    }

    [Fact]
    public void Backup_copies_the_whole_database()
    {
        using var t = new TempDb();
        t.Item("Rice");
        var file = Path.Combine(Path.GetTempPath(), $"pos-backup-{Guid.NewGuid():N}.db");
        try
        {
            ShopSettings.BackupTo(t.Con, file);
            using var c = Db.Connect(file);
            Assert.Equal(1L, (long)Db.Scalar(c, "SELECT COUNT(*) FROM items")!);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); File.Delete(file); }
    }
}

public class FirstPriceTests
{
    [Fact]
    public void An_item_with_no_price_gets_one_at_the_counter_once()
    {
        using var t = new TempDb();
        var it = t.Item("Seeraga Podi 50g");
        Db.Run(t.Con, "INSERT INTO barcodes VALUES ('8906002082216', $i, 1)", ("$i", it));
        Assert.Equal(409, Assert.Throws<PosException>(() => Scan.Code(t.Con, "8906002082216")).Code);
        Assert.Throws<PosException>(() => Items.FirstPrice(t.Con, it, 40, 45));          // above MRP
        Items.FirstPrice(t.Con, it, 40, 38);
        var res = Scan.Code(t.Con, "8906002082216");
        Assert.Equal((40.0, 38.0, 0.0), (res.Options[0].Mrp, res.Options[0].Price, res.Options[0].Stock));
        Assert.Equal(409, Assert.Throws<PosException>(() => Items.FirstPrice(t.Con, it, 50, 50)).Code);   // has a price now
        Assert.Equal(1L, (long)Db.Scalar(t.Con, "SELECT COUNT(*) FROM batch_changes")!);
    }
}

public class ItemVoiceTests
{
    [Fact]
    public void Phrases_drop_sizes_and_share_between_packs()
    {
        Assert.Equal("tata salt iodised", ItemVoice.Clean("Tata Salt 1kg (Iodised)"));
        Assert.Equal("seeraga podi", ItemVoice.Clean("seeraga podi 50 g"));
        using var t = new TempDb();
        var a = t.Item("Tata Salt 1kg"); var b = t.Item("Tata Salt 500g"); var c = t.Item("Sambar Powder 100g");
        Db.Run(t.Con, "UPDATE items SET brand='Aachi' WHERE id=$i", ("$i", c));
        var p = ItemVoice.Phrases(t.Con);
        Assert.Equal([a, b], p["tata salt"]);
        Assert.Equal([a, b], p["tata"]);
        Assert.False(p.ContainsKey("salt") && p["salt"].Count != 2);
        Assert.Equal([c], p["aachi sambar powder"]);
        Assert.Equal([c], p["sambar powder"]);
    }
}

public class CounterItemTests
{
    [Fact]
    public void A_new_product_at_the_counter_gets_its_barcode_prices_and_cost_in_one_go()
    {
        using var t = new TempDb();
        Assert.Throws<PosException>(() => Items.CreateAtCounter(t.Con, "Aachi Masala", "8906021120418", 55, 60, 45));   // above MRP
        Assert.Throws<PosException>(() => Items.CreateAtCounter(t.Con, "Aachi Masala", "8906021120418", 55, 52, 70));   // cost above MRP
        Assert.Equal(0L, (long)Db.Scalar(t.Con, "SELECT COUNT(*) FROM items")!);                                         // nothing half-made
        Items.CreateAtCounter(t.Con, "Aachi Masala", "8906021120418", 55, 52, 45);
        var res = Scan.Code(t.Con, "8906021120418");
        Assert.Equal(("Aachi Masala", 55.0, 52.0), (res.Item.Name, res.Options[0].Mrp, res.Options[0].Price));
        Assert.Equal(45.0, Convert.ToDouble(Db.Scalar(t.Con, "SELECT cost_price FROM batches")));
    }
}
