using Microsoft.Data.Sqlite;

namespace GroceryPOS.Core;

/// <summary>
/// The phrases a biller can say for items (voice search, F6 in billing). The recogniser listens only for these,
/// which keeps it accurate in a noisy shop. Each item gives its name without sizes ("Tata Salt 1kg" -> "tata salt")
/// and, when it has a brand not in the name, brand + name. Several items can share a phrase (500g / 1kg packs).
/// </summary>
public static class ItemVoice
{
    public static Dictionary<string, List<long>> Phrases(SqliteConnection con)
    {
        var map = new Dictionary<string, List<long>>();
        void Add(string? text, long id)
        {
            var p = Clean(text);
            if (p.Length < 2) return;
            if (!map.TryGetValue(p, out var ids)) map[p] = ids = new List<long>();
            if (!ids.Contains(id)) ids.Add(id);
        }
        foreach (var r in Db.Rows(con, "SELECT id, name, brand FROM items WHERE active=1"))
        {
            long id = Convert.ToInt64(r["id"]);
            var name = (string)r["name"]!;
            var brand = r["brand"] as string;
            Add(name, id);
            foreach (var w in Clean(name).Split(' ')) if (w.Length >= 4 && !Common.Contains(w)) Add(w, id);     // one word of the name
            if (!string.IsNullOrWhiteSpace(brand) && !name.Contains(brand, StringComparison.OrdinalIgnoreCase)) Add(brand + " " + name, id);
        }
        return map;
    }

    /// <summary>Words too common to stand for an item on their own.</summary>
    static readonly HashSet<string> Common = ["loose", "pack", "packet", "small", "big", "large", "medium", "with", "free", "fresh", "pouch", "bottle", "refill", "combo"];

    static readonly HashSet<string> Units = ["g", "gm", "gms", "gram", "grams", "kg", "kgs", "ml", "l", "ltr", "litre", "liter", "pc", "pcs", "nos", "x"];

    /// <summary>"Tata Salt 1kg (Iodised)" -> "tata salt iodised": letters only, words with digits (sizes) dropped.</summary>
    public static string Clean(string? text)
    {
        var words = new List<string>();
        bool afterNumber = false;
        foreach (var raw in (text ?? "").ToLowerInvariant().Split([' ', '-', '/', '(', ')', ',', '&', '+', '_'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (raw.Any(char.IsDigit)) { afterNumber = true; continue; }
            bool unit = afterNumber && Units.Contains(raw.TrimEnd('.'));
            afterNumber = false;
            if (unit) continue;                                   // the "g" of "50 g"
            var w = new string(raw.Where(c => char.IsLetter(c) || c == '\'').ToArray()).Trim('\'');
            if (w.Length > 0) words.Add(w);
        }
        return string.Join(' ', words);
    }
}
