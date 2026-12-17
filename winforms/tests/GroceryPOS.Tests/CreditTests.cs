using GroceryPOS.Core;

namespace GroceryPOS.Tests;

public class CreditTests
{
    static (long Id, string No) CreditBill(TempDb t, long item, long batch, double amount, string who, double cash = 0)
    {
        var bill = new BillDraft { Lines = { new BillLine { ItemId = item, BatchId = batch, Name = "x", Qty = 1, Mrp = amount, Price = amount, PackQty = 1, GstRate = 5 } } };
        var r = Sales.Save(t.Con, bill, new Payment { Cash = cash, Tendered = cash, Credit = amount - cash, CustomerName = who });
        return (r.Id, r.BillNo);
    }

    [Fact]
    public void Owed_is_credit_bills_less_payments_and_cancelled_bills_drop_out()
    {
        using var t = new TempDb();
        var it = t.Item("Rice"); var b = t.Batch(it, 500, 500, 100);
        var b1 = CreditBill(t, it, b, 300, "Murugan");
        CreditBill(t, it, b, 200, "Murugan", cash: 50);           // split: only 150 on credit
        CreditBill(t, it, b, 100, "Selvi");
        var m = Credit.Balances(t.Con, "murug", true).Single();
        Assert.Equal((450.0, 450.0), (m.CreditBills, m.Owed));

        Credit.Collect(t.Con, m.Id, 200, 0, "CASH", "part");
        Credit.Collect(t.Con, m.Id, 0, 10, "UPI", null);             // write-off only
        m = Credit.Balance(t.Con, m.Id);
        Assert.Equal((200.0, 10.0, 240.0), (m.Paid, m.Less, m.Owed));
        Assert.Equal(240, Sales.FindCustomers(t.Con, "murugan")[0].Outstanding);

        Sales.Cancel(t.Con, b1.Id, "wrong");
        Assert.Equal(-60, Credit.Balance(t.Con, m.Id).Owed);         // paid more than the bills left: advance
        Assert.Equal(200, Credit.CashCollected(t.Con, DateTime.Now.ToString("yyyy-MM-dd")));
    }

    [Fact]
    public void Ledger_runs_the_balance_oldest_first()
    {
        using var t = new TempDb();
        var it = t.Item("Rice"); var b = t.Batch(it, 500, 500, 100);
        var bill = CreditBill(t, it, b, 300, "Murugan");
        var id = Credit.Balances(t.Con, "", true).Single().Id;
        Credit.Collect(t.Con, id, 100, 0, "UPI", "gpay");
        var l = Credit.Ledger(t.Con, id);
        Assert.Equal(2, l.Count);
        Assert.Equal((bill.Id, 300.0), (l[0].SaleId!.Value, l[0].Balance));
        Assert.StartsWith("Credit bill " + bill.No, l[0].What);
        Assert.Equal(("Paid UPI - gpay", 200.0), (l[1].What, l[1].Balance));
    }

    [Fact]
    public void Cannot_take_more_than_owed_or_nothing()
    {
        using var t = new TempDb();
        var it = t.Item("Rice"); var b = t.Batch(it, 500, 500, 100);
        CreditBill(t, it, b, 300, "Murugan");
        var id = Credit.Balances(t.Con, "", true).Single().Id;
        Assert.Throws<PosException>(() => Credit.Collect(t.Con, id, 302, 0, "CASH", null));
        Assert.Throws<PosException>(() => Credit.Collect(t.Con, id, 0, 0, "CASH", null));
        Assert.Throws<PosException>(() => Credit.Collect(t.Con, id, 10, 0, "CARD", null));
        Credit.Collect(t.Con, id, 300.5, 0, "CASH", null);           // rupee slack for rounding
        Assert.DoesNotContain(Credit.Balances(t.Con, "", true), c => c.Owed > 0);
    }

    [Fact]
    public void Mobile_is_ten_digits()
    {
        using var t = new TempDb();
        var it = t.Item("Rice"); var b = t.Batch(it, 500, 500, 100);
        CreditBill(t, it, b, 300, "Murugan");
        var id = Credit.Balances(t.Con, "", false).Single().Id;
        Assert.Throws<PosException>(() => Credit.SetMobile(t.Con, id, "12345"));
        Credit.SetMobile(t.Con, id, "98765 43210");
        Assert.Equal("9876543210", Credit.Balance(t.Con, id).Mobile);
    }
}
