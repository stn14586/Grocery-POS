using GroceryPOS.Core;

namespace GroceryPOS.Tests;

public class ExpenseTests
{
    static string Today => DateTime.Now.ToString("yyyy-MM-dd");

    [Fact]
    public void Starting_heads_and_new_heads_by_name()
    {
        using var t = new TempDb();
        Assert.Contains(Expenses.Heads(t.Con), h => h.Name == "Tea & snacks");
        var id = Expenses.HeadFor(t.Con, "  Milk   for tea ");
        Assert.Equal(id, Expenses.HeadFor(t.Con, "milk for TEA"));            // same head, any case and spacing
        Assert.Contains(Expenses.Heads(t.Con), h => h.Name == "Milk for tea");
        Assert.Throws<PosException>(() => Expenses.HeadFor(t.Con, "  "));
    }

    [Fact]
    public void Add_checks_amount_and_mode_and_lists_the_day()
    {
        using var t = new TempDb();
        var tea = Expenses.HeadFor(t.Con, "Tea & snacks");
        Assert.Throws<PosException>(() => Expenses.Add(t.Con, tea, 0, "CASH", null));
        Assert.Throws<PosException>(() => Expenses.Add(t.Con, tea, 10, "CARD", null));
        Expenses.Add(t.Con, tea, 60, "CASH", "morning");
        Expenses.Add(t.Con, tea, 40, "UPI", null);
        Expenses.Add(t.Con, tea, 99, "CASH", null, DateTime.Now.AddDays(-1));
        var day = Expenses.ForDay(t.Con, Today);
        Assert.Equal((2, 100.0), (day.Count, day.Sum(e => e.Amount)));
        Assert.Equal("morning", day[0].Note);
    }

    [Fact]
    public void Edit_and_delete_free_for_ten_minutes_then_need_the_pin_and_are_logged()
    {
        using var t = new TempDb();
        var tea = Expenses.HeadFor(t.Con, "Tea & snacks");
        var rent = Expenses.HeadFor(t.Con, "Rent");
        var id = Expenses.Add(t.Con, tea, 60, "CASH", null);
        Expenses.Edit(t.Con, id, rent, 6000, "UPI", "December", pinOk: false);
        var e = Expenses.Get(t.Con, id);
        Assert.Equal(("Rent", 6000.0, "UPI"), (e.Head, e.Amount, e.Mode));
        var later = DateTime.Now.AddMinutes(11);
        var ex = Assert.Throws<PosException>(() => Expenses.Delete(t.Con, id, pinOk: false, now: later));
        Assert.Equal(403, ex.Code);
        Expenses.Delete(t.Con, id, pinOk: true, now: later);
        Assert.Empty(Expenses.ForDay(t.Con, Today));
        Assert.Equal(2L, (long)Db.Scalar(t.Con, "SELECT COUNT(*) FROM expense_log")!);
        Assert.Contains("\"Amount\":60", (string)Db.Scalar(t.Con, "SELECT before FROM expense_log WHERE action='EDIT'")!);
    }

    [Fact]
    public void Drawer_adds_cash_in_and_takes_cash_out()
    {
        using var t = new TempDb();
        var it = t.Item("Rice"); var b = t.Batch(it, 100, 100, 50);
        BillDraft Bill() => new() { Lines = { new BillLine { ItemId = it, BatchId = b, Name = "Rice", Qty = 1, Mrp = 100, Price = 100, PackQty = 1, GstRate = 5 } } };
        Sales.Save(t.Con, Bill(), Payment.AllCash(100));                                                   // cash 100
        Sales.Save(t.Con, Bill(), new Payment { Cash = 40, Tendered = 50, Upi = 60 });                     // cash part 40
        var cancelled = Sales.Save(t.Con, Bill(), Payment.AllCash(100));
        Sales.Cancel(t.Con, cancelled.Id);
        Sales.Save(t.Con, Bill(), new Payment { Credit = 100, CustomerName = "Murugan" });
        Db.Run(t.Con, "INSERT INTO sales(bill_no, item_count, gross, discount, round_off, total, payment_mode) VALUES ('W1',1,30,0,0,30,'CASH')");   // web-made bill
        var cust = Credit.Balances(t.Con, "", true).Single().Id;
        Credit.Collect(t.Con, cust, 70, 0, "CASH", null);
        Purchases.Save(t.Con, "A", null, Today, [new PurchaseLine { ItemId = it, Name = "Rice", Mrp = 100, SellPrice = 100, Cost = 80, Qty = 1 }], "CASH");
        Purchases.Save(t.Con, "A", null, Today, [new PurchaseLine { ItemId = it, Name = "Rice", Mrp = 100, SellPrice = 100, Cost = 80, Qty = 5 }], "CREDIT");
        Expenses.Add(t.Con, Expenses.HeadFor(t.Con, "Tea"), 25, "CASH", null);
        Expenses.Add(t.Con, Expenses.HeadFor(t.Con, "Tea"), 15, "UPI", null);
        var d = Expenses.Drawer(t.Con, Today);
        Assert.Equal((170.0, 70.0, 80.0, 25.0), (d.CashSales, d.CashCollected, d.CashPurchases, d.CashExpenses));
        Assert.Equal(135, d.Expected);
    }
}
