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
        ["phone_billing"] = "1",        // 1 = the VSV Bill phone app may make bills (its Today view works either way)
        ["printer_name"] = "",          // WinForms app: empty = Windows default printer
        ["print_on_save"] = "1",        // WinForms app: 1 = print the bill when it is saved (0 = only F7, like vvmbill)
        ["online_lookup"] = "1",        // WinForms app: 1 = a new barcode is looked up on Open Food Facts (only the number is sent)
        ["google_speech_key"] = "",     // WinForms app: the shop's own Google Cloud API key; set = F6 voice uses Google (Tamil + English)
    };

    /// <summary>All settings as a dictionary (missing keys fall back to the defaults).</summary>
    public static Dictionary<string, string> Settings(SqliteConnection con)
    {
        var d = new Dictionary<string, string>(DefaultSettings);
        using var cmd = con.CreateCommand();
        cmd.CommandText = "SELECT key, value FROM settings";
        using var r = cmd.ExecuteReader();
        while (r.Read()) d[r.GetString(0)] = r.IsDBNull(1) ? "" : r.GetString(1);
        return d;
    }

    /// <summary>A command with $name parameters: Db.Cmd(con, "... $id", ("$id", 5)).</summary>
    public static SqliteCommand Cmd(SqliteConnection con, string sql, params (string name, object? value)[] args)
    {
        var cmd = con.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        return cmd;
    }

    public static object? Scalar(SqliteConnection con, string sql, params (string, object?)[] args)
    {
        using var cmd = Cmd(con, sql, args);
        var v = cmd.ExecuteScalar();
        return v is DBNull ? null : v;
    }

    public static int Run(SqliteConnection con, string sql, params (string, object?)[] args)
    {
        using var cmd = Cmd(con, sql, args);
        return cmd.ExecuteNonQuery();
    }

    public static long Insert(SqliteConnection con, string sql, params (string, object?)[] args)
    {
        using var cmd = Cmd(con, sql + "; SELECT last_insert_rowid();", args);
        return (long)cmd.ExecuteScalar()!;
    }

    /// <summary>Rows as dictionaries (column name, any case).</summary>
    public static List<Dictionary<string, object?>> Rows(SqliteConnection con, string sql, params (string, object?)[] args)
    {
        using var cmd = Cmd(con, sql, args);
        using var r = cmd.ExecuteReader();
        var list = new List<Dictionary<string, object?>>();
        while (r.Read())
        {
            var d = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < r.FieldCount; i++) d[r.GetName(i)] = r.IsDBNull(i) ? null : r.GetValue(i);
            list.Add(d);
        }
        return list;
    }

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
