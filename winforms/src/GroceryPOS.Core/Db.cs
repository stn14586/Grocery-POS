using System.Reflection;
using Microsoft.Data.Sqlite;

namespace GroceryPOS.Core;

/// <summary>
/// The SAME SQLite file as the Python web app (%LOCALAPPDATA%\GroceryPOS\pos.db),
/// so bills, stock and batches carry over. schema.sql is copied from app/db.py.
/// </summary>
public static class Db
{
    public static readonly IReadOnlyDictionary<string, string> DefaultSettings = new Dictionary<string, string>
    {
        ["shop_name"] = "My Grocery Store",
        ["shop_address"] = "Main Road, Pudukkottai",
        ["shop_phone"] = "",
        ["shop_gstin"] = "",
        ["upi_id"] = "",
        ["receipt_width_mm"] = "80",
        ["receipt_footer"] = "Thank you! Visit again.",
        ["owner_pin"] = "1234",
        ["bill_prefix"] = "B",
        ["expiry_alert_days"] = "30",
        ["allow_negative_stock"] = "1",
        ["lan_owner_only"] = "1",
    };

    public static string DataDir()
    {
        var env = Environment.GetEnvironmentVariable("POS_DATA_DIR");
        var dir = !string.IsNullOrEmpty(env)
            ? env
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GroceryPOS");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string DbPath() => Path.Combine(DataDir(), "pos.db");

    public static SqliteConnection Connect(string? path = null)
    {
        var con = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path ?? DbPath(),
            DefaultTimeout = 10,
        }.ToString());
        con.Open();
        Exec(con, "PRAGMA foreign_keys = ON; PRAGMA journal_mode = WAL;");
        return con;
    }

    public static string Schema()
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("GroceryPOS.Core.schema.sql")!;
        return new StreamReader(s).ReadToEnd();
    }

    /// <summary>Creates missing tables and settings. Never drops or changes existing data.</summary>
    public static void Init(SqliteConnection con)
    {
        Exec(con, Schema());
        foreach (var (k, v) in DefaultSettings)
        {
            using var cmd = con.CreateCommand();
            cmd.CommandText = "INSERT OR IGNORE INTO settings(key, value) VALUES ($k, $v)";
            cmd.Parameters.AddWithValue("$k", k);
            cmd.Parameters.AddWithValue("$v", v);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Copy the DB to backups\pos-YYYY-MM-DD.db once a day; keep the last <paramref name="keep"/>.</summary>
    public static string? DailyBackup(int keep = 30)
    {
        var src = DbPath();
        if (!File.Exists(src)) return null;
        var dir = Path.Combine(DataDir(), "backups");
        Directory.CreateDirectory(dir);
        var dest = Path.Combine(dir, $"pos-{DateTime.Today:yyyy-MM-dd}.db");
        if (!File.Exists(dest))
        {
            using var from = Connect(src);
            using var to = new SqliteConnection($"Data Source={dest}");
            to.Open();
            from.BackupDatabase(to); // safe online backup, even with WAL
        }
        foreach (var old in Directory.GetFiles(dir, "pos-*.db").Order().SkipLast(keep))
            File.Delete(old);
        return dest;
    }

    public static int Exec(SqliteConnection con, string sql)
    {
        using var cmd = con.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteNonQuery();
    }
}
