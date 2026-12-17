using GroceryPOS.Core;

namespace GroceryPOS.App;

/// <summary>Past purchases (F2 in the purchase window): the last 30 days, the lines of the one picked. Esc closes.</summary>
sealed class PurchasesListForm : Form
{
    readonly DateTimePicker _from = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "dd-MM-yyyy", Font = Ui.F(12), Width = 140 };
    readonly DateTimePicker _to = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "dd-MM-yyyy", Font = Ui.F(12), Width = 140 };
    readonly DataGridView _list = Grid();
    readonly DataGridView _lines = Grid();
    readonly Label _sum = Ui.Label("", 11, FontStyle.Bold, Ui.BrandDark);
    List<PurchaseSummary> _rows = new();

    public PurchasesListForm()
    {
        Text = "Past purchases"; Size = new Size(1280, 720); KeyPreview = true; BackColor = Ui.Paper; Font = Ui.F(11);
        _from.Value = DateTime.Today.AddDays(-30); _to.Value = DateTime.Today;
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 50, Padding = new Padding(10, 10, 0, 0), BackColor = Color.White };
        _sum.Margin = new Padding(24, 6, 0, 0);
        top.Controls.AddRange([Ui.Label("From", 12, FontStyle.Bold, Ui.Muted), _from, Ui.Label("to", 12, FontStyle.Bold, Ui.Muted), _to, _sum]);

        foreach (var (h, w, r) in new[] { ("#", 7, true), ("Date", 15, false), ("Supplier", 30, false), ("Invoice", 15, false), ("Lines", 8, true), ("Rs", 15, true), ("Paid", 10, false) })
            AddCol(_list, h, w, r);
        foreach (var (h, w, r) in new[] { ("Item", 30, false), ("Qty", 9, true), ("MRP", 10, true), ("Sell", 10, true), ("Cost", 10, true), ("Value", 12, true), ("Expiry", 17, false) })
            AddCol(_lines, h, w, r);
        _list.Dock = DockStyle.Left; _list.Width = 620;
        _lines.Dock = DockStyle.Fill;
        Controls.Add(_lines); Controls.Add(_list); Controls.Add(top);
        _list.SelectionChanged += (_, _) => ShowLines();
        _from.ValueChanged += (_, _) => Load();
        _to.ValueChanged += (_, _) => Load();
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };
        Shown += (_, _) => { Load(); _list.Focus(); };
    }

    static DataGridView Grid() => new()
    {
        ReadOnly = true, AllowUserToAddRows = false, AllowUserToResizeRows = false, RowHeadersVisible = false, MultiSelect = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect, BackgroundColor = Color.White, BorderStyle = BorderStyle.None,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, Font = Ui.F(11), EnableHeadersVisualStyles = false,
        ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle { BackColor = Ui.BrandDark, ForeColor = Color.White, Font = Ui.F(10, FontStyle.Bold), SelectionBackColor = Ui.BrandDark },
    };

    static void AddCol(DataGridView g, string h, int w, bool right)
    {
        var c = new DataGridViewTextBoxColumn { HeaderText = h, FillWeight = w, SortMode = DataGridViewColumnSortMode.NotSortable };
        if (right) c.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        g.Columns.Add(c);
    }

    new void Load()
    {
        try { using var con = Db.Connect(); _rows = Purchases.List(con, _from.Value.ToString("yyyy-MM-dd"), _to.Value.ToString("yyyy-MM-dd")); }
        catch (Exception ex) { Ui.Error(this, ex.Message); _rows = new(); }
        _list.Rows.Clear();
        foreach (var p in _rows)
            _list.Rows.Add(p.Id, DateTime.Parse(p.Date).ToString("dd-MM-yyyy"), p.Supplier ?? "-", p.InvoiceNo ?? "", p.Lines, Ui.Rs(p.Total), p.PayMode ?? "(web)");
        _sum.Text = $"{_rows.Count} purchase{(_rows.Count == 1 ? "" : "s")}   Rs {Ui.Rs(_rows.Sum(p => p.Total))}" +
                    (_rows.Any(p => p.PayMode == "CREDIT") ? $"   on credit Rs {Ui.Rs(_rows.Where(p => p.PayMode == "CREDIT").Sum(p => p.Total))}" : "");
        ShowLines();
    }

    void ShowLines()
    {
        _lines.Rows.Clear();
        if (_list.CurrentRow is not { Index: var i } || i < 0 || i >= _rows.Count) return;
        try
        {
            using var con = Db.Connect();
            foreach (var l in Purchases.Lines(con, _rows[i].Id))
                _lines.Rows.Add(l.Name, Qty.Text(l.Qty, l.SoldByWeight), Ui.Rs(l.Mrp), Ui.Rs(l.SellPrice), l.Cost.ToString("0.00##"), Ui.Rs(l.Value),
                                l.Expiry is { } e ? DateTime.Parse(e).ToString("dd-MM-yyyy") : "");
        }
        catch (Exception ex) { Ui.Error(this, ex.Message); }
    }
}
