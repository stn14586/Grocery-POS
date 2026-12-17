using Microsoft.Data.Sqlite;

namespace GroceryPOS.Core;

public sealed record CustomerBalance(long Id, string Name, string? Mobile, double CreditBills, double Paid, double Less, double Owed, string? LastBill, string? LastPaid);

/// <summary>One line of a customer's account. SaleId: a credit bill (it can be opened); null for a payment. Balance = owed after this line.</summary>
public sealed record LedgerRow(string Ts, string What, double Credit, double Paid, double Less, double Balance, long? SaleId);

/// <summary>Credit customers: who owes what, their account, and money they pay back (vvmbill's CustomerService).</summary>
public static class Credit
{
    public static readonly string[] Modes = ["CASH", "UPI"];

    const string BalanceSql = """
        SELECT c.id, c.name, c.mobile,
               COALESCE(b.credit,0) credit, COALESCE(p.paid,0) paid, COALESCE(p.less,0) less, b.last_bill, p.last_paid
        FROM customers c
        LEFT JOIN (SELECT sp.customer_id, SUM(sp.amount) credit, MAX(s.ts) last_bill
                   FROM sale_payments sp JOIN sales s ON s.id=sp.sale_id
                   WHERE sp.mode='CREDIT' AND s.cancelled=0 GROUP BY sp.customer_id) b ON b.customer_id=c.id
        LEFT JOIN (SELECT customer_id, SUM(amount) paid, SUM(less) less, MAX(ts) last_paid
                   FROM customer_payments GROUP BY customer_id) p ON p.customer_id=c.id
        """;

    static CustomerBalance Read(Dictionary<string, object?> r)
    {
        double credit = Convert.ToDouble(r["credit"]), paid = Convert.ToDouble(r["paid"]), less = Convert.ToDouble(r["less"]);
        return new(Convert.ToInt64(r["id"]), (string)r["name"]!, r["mobile"] as string, Money.R2(credit), Money.R2(paid), Money.R2(less),
                   Money.R2(credit - paid - less), r["last_bill"] as string, r["last_paid"] as string);
    }

    /// <summary>Customers matching the text (name or mobile), those who owe first, most owed first.</summary>
    public static List<CustomerBalance> Balances(SqliteConnection con, string? search, bool onlyOwing)
    {
        var q = (search ?? "").Trim();
        var all = Db.Rows(con, BalanceSql + " WHERE ($q='' OR c.name LIKE $like OR COALESCE(c.mobile,'') LIKE $like)", ("$q", q), ("$like", "%" + q + "%"))
                    .Select(Read);
        if (onlyOwing) all = all.Where(c => Math.Abs(c.Owed) > 0.004);
        return all.OrderBy(c => Math.Abs(c.Owed) > 0.004 ? 0 : 1).ThenByDescending(c => c.Owed).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static CustomerBalance Balance(SqliteConnection con, long customerId) =>
        Db.Rows(con, BalanceSql + " WHERE c.id=$i", ("$i", customerId)).Select(Read).FirstOrDefault()
        ?? throw new PosException("No such customer", 404);

    /// <summary>Credit bills and payments, oldest first, each with what is owed after it.</summary>
    public static List<LedgerRow> Ledger(SqliteConnection con, long customerId)
    {
        var rows = Db.Rows(con, """
            SELECT s.ts, 'Credit bill ' || s.bill_no || CASE WHEN s.total > sp.amount THEN ' (of ' || printf('%.2f', s.total) || ')' ELSE '' END what,
                   sp.amount credit, 0 paid, 0 less, s.id sale_id, 0 k
            FROM sale_payments sp JOIN sales s ON s.id=sp.sale_id
            WHERE sp.customer_id=$c AND sp.mode='CREDIT' AND s.cancelled=0
            UNION ALL
            SELECT ts, CASE WHEN amount > 0 THEN 'Paid ' || mode ELSE 'Written off' END || COALESCE(' - ' || note, ''), 0, amount, less, NULL, 1
            FROM customer_payments WHERE customer_id=$c
            ORDER BY 1, 7
            """, ("$c", customerId));
        var list = new List<LedgerRow>();
        double bal = 0;
        foreach (var r in rows)
        {
            double cr = Convert.ToDouble(r["credit"]), pd = Convert.ToDouble(r["paid"]), ls = Convert.ToDouble(r["less"]);
            bal = Money.R2(bal + cr - pd - ls);
            list.Add(new LedgerRow((string)r["ts"]!, (string)r["what"]!, cr, pd, ls, bal, r["sale_id"] is { } sid ? Convert.ToInt64(sid) : null));
        }
        return list;
    }

    /// <summary>
    /// A customer pays back. CASH goes into the drawer, UPI does not. less = written off (the screen asks the owner PIN).
    /// Not more than they owe (Rs 1 slack for rounding).
    /// </summary>
    public static long Collect(SqliteConnection con, long customerId, double amount, double less, string mode, string? note)
    {
        amount = Money.R2(amount); less = Money.R2(less);
        if (amount < 0 || less < 0) throw new PosException("Amounts cannot be negative");
        if (amount + less <= 0) throw new PosException("Type the amount paid");
        if (!Modes.Contains(mode)) throw new PosException("Paid by must be CASH or UPI");
        if (amount == 0 && mode != "CASH") mode = "CASH";
        var owed = Balance(con, customerId).Owed;
        if (amount + less > owed + 1) throw new PosException($"That is more than this customer owes (Rs {owed:0.00})");
        return Db.Insert(con, "INSERT INTO customer_payments(customer_id, mode, amount, less, note) VALUES ($c,$m,$a,$l,$n)",
                         ("$c", customerId), ("$m", mode), ("$a", amount), ("$l", less), ("$n", string.IsNullOrWhiteSpace(note) ? null : note.Trim()));
    }

    /// <summary>Change the mobile number (empty = none). Name changes are not allowed: bills keep the name they were made with.</summary>
    public static void SetMobile(SqliteConnection con, long customerId, string? mobile)
    {
        mobile = string.IsNullOrWhiteSpace(mobile) ? null : new string(mobile.Where(char.IsAsciiDigit).ToArray());
        if (mobile is { Length: not 10 }) throw new PosException("Mobile number: 10 digits");
        Db.Run(con, "UPDATE customers SET mobile=$m WHERE id=$i", ("$m", mobile), ("$i", customerId));
    }

    /// <summary>Cash taken from credit customers on a day (yyyy-MM-dd): it is in the drawer.</summary>
    public static double CashCollected(SqliteConnection con, string day) =>
        Money.R2(Convert.ToDouble(Db.Scalar(con, "SELECT COALESCE(SUM(amount),0) FROM customer_payments WHERE mode='CASH' AND substr(ts,1,10)=$d", ("$d", day))));

    /// <summary>A WhatsApp-ready reminder of what is owed.</summary>
    public static string Reminder(string shop, CustomerBalance c) =>
        $"Dear {c.Name}, your pending amount at {shop} is Rs {c.Owed:0.00}. Kindly pay at your convenience. Thank you.";
}
