using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace GroceryPOS.Core;

public sealed record ExpenseHead(long Id, string Name);

public sealed record ExpenseRow(long Id, string Ts, long HeadId, string Head, double Amount, string Mode, string? Note)
{
    public DateTime At => DateTime.TryParse(Ts.Replace('T', ' '), CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : DateTime.MinValue;
}

/// <summary>The drawer for a day: cash that came in and went out (opening cash is not known here).</summary>
public sealed record DrawerDay(double CashSales, double CashCollected, double CashPurchases, double CashExpenses)
{
    public double Expected => Money.R2(CashSales + CashCollected - CashPurchases - CashExpenses);
}

/// <summary>Shop expenses (vvmbill's ExpenseService, without user logins: the owner PIN takes the place of rights).</summary>
public static class Expenses
{
    public static readonly string[] Modes = ["CASH", "UPI"];
    /// <summary>An entry can be changed or deleted freely this long after it was saved; later needs the owner PIN.</summary>
    public static readonly TimeSpan FreeChange = TimeSpan.FromMinutes(10);

    static readonly string[] StartHeads =
        ["Tea & snacks", "Staff salary", "Daily wages", "Electricity", "Rent", "Transport / auto", "Loading / unloading",
         "Carry bags / packing", "Cleaning", "Repairs", "Phone / internet", "Stationery", "Other"];

    /// <summary>Active heads by name. The first time, a starting list is put in.</summary>
    public static List<ExpenseHead> Heads(SqliteConnection con)
    {
        if (Convert.ToInt64(Db.Scalar(con, "SELECT COUNT(*) FROM expense_heads")) == 0)
            foreach (var h in StartHeads) Db.Run(con, "INSERT OR IGNORE INTO expense_heads(name) VALUES ($n)", ("$n", h));
        return Db.Rows(con, "SELECT id, name FROM expense_heads WHERE active=1 ORDER BY name COLLATE NOCASE")
                 .Select(r => new ExpenseHead(Convert.ToInt64(r["id"]), (string)r["name"]!)).ToList();
    }

    /// <summary>The head with this name (any case), made if it is new (and brought back if it was hidden).</summary>
    public static long HeadFor(SqliteConnection con, string name)
    {
        name = string.Join(' ', (name ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (name.Length == 0) throw new PosException("Type what the expense is for");
        if (name.Length > 40) throw new PosException("Keep the name short (40 letters)");
        if (Db.Scalar(con, "SELECT id FROM expense_heads WHERE name=$n COLLATE NOCASE", ("$n", name)) is { } id)
        {
            Db.Run(con, "UPDATE expense_heads SET active=1 WHERE id=$i", ("$i", id));
            return Convert.ToInt64(id);
        }
        return Db.Insert(con, "INSERT INTO expense_heads(name) VALUES ($n)", ("$n", name));
    }

    static void Check(double amount, string mode)
    {
        if (amount <= 0) throw new PosException("Amount must be more than 0");
        if (amount > 1_000_000) throw new PosException("That amount is too big - check it");
        if (!Modes.Contains(mode)) throw new PosException("Paid by must be CASH or UPI");
    }

    public static long Add(SqliteConnection con, long headId, double amount, string mode, string? note, DateTime? at = null)
    {
        Check(amount, mode);
        if (Db.Scalar(con, "SELECT id FROM expense_heads WHERE id=$i", ("$i", headId)) == null) throw new PosException("Pick what it is for");
        var ts = (at ?? DateTime.Now).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        return Db.Insert(con, "INSERT INTO expenses(ts, head_id, amount, mode, note) VALUES ($t,$h,$a,$m,$n)",
                         ("$t", ts), ("$h", headId), ("$a", Money.R2(amount)), ("$m", mode), ("$n", string.IsNullOrWhiteSpace(note) ? null : note.Trim()));
    }

    public static ExpenseRow Get(SqliteConnection con, long id) =>
        Db.Rows(con, Sql + " WHERE e.id=$i AND e.deleted=0", ("$i", id)).Select(Read).FirstOrDefault() ?? throw new PosException("Expense not found", 404);

    /// <summary>True when the entry is older than the free-change time (the screen then asks the owner PIN).</summary>
    public static bool NeedsPin(ExpenseRow e, DateTime? now = null) => (now ?? DateTime.Now) - e.At > FreeChange;

    /// <summary>Changes an entry; the old one goes into expense_log. pinOk: the owner PIN was given (needed after 10 minutes).</summary>
    public static void Edit(SqliteConnection con, long id, long headId, double amount, string mode, string? note, bool pinOk, DateTime? now = null)
    {
        Check(amount, mode);
        var e = Get(con, id);
        if (NeedsPin(e, now) && !pinOk) throw new PosException("Older than 10 minutes - the owner PIN is needed", 403);
        Db.Exec(con, "BEGIN IMMEDIATE");
        try
        {
            Log(con, e, "EDIT");
            Db.Run(con, "UPDATE expenses SET head_id=$h, amount=$a, mode=$m, note=$n WHERE id=$i",
                   ("$h", headId), ("$a", Money.R2(amount)), ("$m", mode), ("$n", string.IsNullOrWhiteSpace(note) ? null : note.Trim()), ("$i", id));
            Db.Exec(con, "COMMIT");
        }
        catch { Db.Exec(con, "ROLLBACK"); throw; }
    }

    public static void Delete(SqliteConnection con, long id, bool pinOk, DateTime? now = null)
    {
        var e = Get(con, id);
        if (NeedsPin(e, now) && !pinOk) throw new PosException("Older than 10 minutes - the owner PIN is needed", 403);
        Db.Exec(con, "BEGIN IMMEDIATE");
        try
        {
            Log(con, e, "DELETE");
            Db.Run(con, "UPDATE expenses SET deleted=1 WHERE id=$i", ("$i", id));
            Db.Exec(con, "COMMIT");
        }
        catch { Db.Exec(con, "ROLLBACK"); throw; }
    }

    static void Log(SqliteConnection con, ExpenseRow e, string action) =>
        Db.Run(con, "INSERT INTO expense_log(expense_id, action, before) VALUES ($i,$a,$b)",
               ("$i", e.Id), ("$a", action), ("$b", JsonSerializer.Serialize(new { e.Ts, e.Head, e.Amount, e.Mode, e.Note })));

    const string Sql = "SELECT e.id, e.ts, e.head_id, h.name head, e.amount, e.mode, e.note FROM expenses e JOIN expense_heads h ON h.id=e.head_id";

    static ExpenseRow Read(Dictionary<string, object?> r) =>
        new(Convert.ToInt64(r["id"]), (string)r["ts"]!, Convert.ToInt64(r["head_id"]), (string)r["head"]!, Convert.ToDouble(r["amount"]), (string)r["mode"]!, r["note"] as string);

    /// <summary>A day's expenses (yyyy-MM-dd), oldest first.</summary>
    public static List<ExpenseRow> ForDay(SqliteConnection con, string day) =>
        Db.Rows(con, Sql + " WHERE e.deleted=0 AND substr(e.ts,1,10)=$d ORDER BY e.ts, e.id", ("$d", day)).Select(Read).ToList();

    /// <summary>
    /// Cash in and out of the drawer on a day: the cash part of bills (not cancelled; a web-made bill with no payment rows
    /// counts its total when it was CASH), cash from credit customers, cash purchases (by the day they were entered) and cash expenses.
    /// </summary>
    public static DrawerDay Drawer(SqliteConnection con, string day)
    {
        double D(string sql) => Money.R2(Convert.ToDouble(Db.Scalar(con, sql, ("$d", day))));
        return new DrawerDay(
            D("""
              SELECT COALESCE((SELECT SUM(p.amount) FROM sale_payments p JOIN sales s ON s.id=p.sale_id
                               WHERE p.mode='CASH' AND s.cancelled=0 AND substr(s.ts,1,10)=$d),0)
                   + COALESCE((SELECT SUM(s.total) FROM sales s WHERE s.cancelled=0 AND s.payment_mode='CASH' AND substr(s.ts,1,10)=$d
                               AND NOT EXISTS (SELECT 1 FROM sale_payments p WHERE p.sale_id=s.id)),0)
              """),
            D("SELECT COALESCE(SUM(amount),0) FROM customer_payments WHERE mode='CASH' AND substr(ts,1,10)=$d"),
            D("SELECT COALESCE(SUM(p.total),0) FROM purchases p JOIN purchase_info i ON i.purchase_id=p.id WHERE i.pay_mode='CASH' AND substr(p.created_at,1,10)=$d"),
            D("SELECT COALESCE(SUM(amount),0) FROM expenses WHERE deleted=0 AND mode='CASH' AND substr(ts,1,10)=$d"));
    }
}
