using GroceryPOS.Core;
using Microsoft.Data.Sqlite;

namespace GroceryPOS.Tests;

public class BarcodeTests
{
    [Theory]
    [InlineData("8901058851427")] // EAN-13
    [InlineData("96385074")]      // EAN-8
    [InlineData("036000291452")]  // UPC-A
    public void Valid_codes_pass(string code) => Assert.True(Barcode.IsValidGtin(code));

    [Fact]
    public void Wrong_check_digit_is_a_misread()
    {
        Assert.False(Barcode.IsValidGtin("8901058851428"));
        Assert.True(Barcode.IsMisread("8901058851428"));
    }

    [Fact]
    public void Leading_zeros_are_kept()
    {
        Assert.Equal("0012345678905", Barcode.Normalise(" 0012345678905\r\n"));
    }

    [Fact]
    public void Scale_label_gives_plu_and_grams()
    {
        var body = "210004201250"; // prefix 21, PLU 00042, 1250 g
        var code = body + Barcode.EanCheckDigit(body);
        var s = Barcode.ParseScale(code);
        Assert.NotNull(s);
        Assert.Equal("42", s!.Plu);
        Assert.Equal(1250, s.Grams);
        Assert.Equal(1.25, s.Kg);
    }

    [Fact]
    public void Normal_ean_is_not_a_scale_label() => Assert.Null(Barcode.ParseScale("8901058851427"));
}

public class MoneyTests
{
    [Fact]
    public void Price_above_mrp_is_refused()
    {
        Assert.Throws<PosException>(() => Money.CheckNotAboveMrp(95.01, 95));
        Money.CheckNotAboveMrp(95, 95);   // equal is fine
        Money.CheckNotAboveMrp(90, 95);   // below is fine
    }

    [Fact]
    public void Gst_split_is_inclusive()
    {
        var (taxable, tax) = Money.GstSplit(105, 5);
        Assert.Equal(100, Money.R2(taxable));
        Assert.Equal(5, Money.R2(tax));
    }
}

public class DbTests
{
    [Fact]
    public void Schema_creates_the_web_app_tables_and_keeps_data()
    {
        var path = Path.Combine(Path.GetTempPath(), $"pos-test-{Guid.NewGuid():N}.db");
        try
        {
            using (var con = Db.Connect(path))
            {
                Db.Init(con);
                Db.Exec(con, "INSERT INTO items(name) VALUES ('Sugar 1kg')");
                Db.Init(con); // running again must not wipe anything
                using var cmd = con.CreateCommand();
                cmd.CommandText = "SELECT COUNT(*) FROM items";
                Assert.Equal(1L, (long)cmd.ExecuteScalar()!);
                cmd.CommandText = "SELECT value FROM settings WHERE key='bill_prefix'";
                Assert.Equal("B", (string)cmd.ExecuteScalar()!);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (var f in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*")) File.Delete(f);
        }
    }
}
