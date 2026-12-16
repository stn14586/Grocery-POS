using GroceryPOS.Core;

namespace GroceryPOS.App;

/// <summary>
/// F2 Bills (vvmbill's BillsForm): one day's bills, the bill on the right.
/// Enter = reprint, F4 = edit (back on the bill screen), Del = cancel (owner PIN, stock goes back), Esc = close.
/// Billing goes on while this is open.
/// </summary>
sealed class BillsForm : Form
{
    readonly DateTimePicker _day = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "dd-MM-yyyy", Font = Ui.F(12), Width = 150 };
    readonly DataGridView _grid = new();
    readonly PictureBox _pic = new() { SizeMode = PictureBoxSizeMode.AutoSize };
    readonly Label _sum = Ui.Label("", 11, FontStyle.Bold, Ui.BrandDark);
    List<SaleSummary> _rows = new();

    /// <summary>Set when the window closes with F4: the bill to put back on the counter.</summary>
    public SaleDetail? Edit { get; private set; }

    public BillsForm()
    {
        Text = "Bills - reprint / edit / cancel"; Size = new Size(1180, 760); KeyPreview = true; BackColor = Ui.Paper; Font = Ui.F(11);

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 52, Padding = new Padding(10, 10, 0, 0), BackColor = Color.White };
        var prev = Ui.Button("◀", Ui.BrandDark, 40, 30); prev.Click += (_, _) => _day.Value = _day.Value.AddDays(-1);
        var next = Ui.Button("▶", Ui.BrandDark, 40, 30); next.Click += (_, _) => _day.Value = _day.Value.AddDays(1);
        _sum.Margin = new Padding(20, 6, 0, 0);
        top.Controls.AddRange([Ui.Label("Day", 12, FontStyle.Bold, Ui.Muted), prev, _day, next, _sum]);

        var keys = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 60, Padding = new Padding(8), BackColor = Color.White };
        var rp = Ui.Button("Enter  Reprint", Ui.Brand, 190, 42); rp.Click += (_, _) => DoReprint();
        var ed = Ui.Button("F4  Edit bill", Ui.Brand, 190, 42); ed.Click += (_, _) => DoEdit();
        var cn = Ui.Button("Del  Cancel bill", Ui.Bad, 190, 42); cn.Click += (_, _) => DoCancel();
        var cl = Ui.Button("Esc  Close", Ui.Muted, 150, 42); cl.Click += (_, _) => Close();
        keys.Controls.AddRange([rp, ed, cn, cl]);

        var g = _grid;
        g.Dock = DockStyle.Fill; g.ReadOnly = true; g.AllowUserToAddRows = false; g.AllowUserToResizeRows = false; g.RowHeadersVisible = false;
        g.SelectionMode = DataGridViewSelectionMode.FullRowSelect; g.MultiSelect = false; g.BackgroundColor = Color.White; g.BorderStyle = BorderStyle.None;
        g.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill; g.RowTemplate.Height = 30; g.Font = Ui.F(12);
        g.EnableHeadersVisualStyles = false;
        g.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle { BackColor = Ui.BrandDark, ForeColor = Color.White, Font = Ui.F(10, FontStyle.Bold), SelectionBackColor = Ui.BrandDark };
        foreach (var (h, w, alignRight) in new[] { ("Bill", 22, false), ("Time", 18, false), ("Items", 10, true), ("Rs", 18, true), ("Paid", 16, false), ("Customer", 26, false) })
        {
            var c = new DataGridViewTextBoxColumn { HeaderText = h, FillWeight = w, SortMode = DataGridViewColumnSortMode.NotSortable };
            if (alignRight) c.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            g.Columns.Add(c);
        }
        g.SelectionChanged += (_, _) => ShowBill();
        g.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) DoReprint(); };

        var right = new Panel { Dock = DockStyle.Right, Width = 640, AutoScroll = true, BackColor = Ui.Paper };
        _pic.Location = new Point(10, 10);
        right.Controls.Add(_pic);

        Controls.Add(g); Controls.Add(right); Controls.Add(keys); Controls.Add(top);
        _day.ValueChanged += (_, _) => LoadBills();
        Shown += (_, _) => { LoadBills(); g.Focus(); };
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        if (_day.Focused) return base.ProcessCmdKey(ref msg, key);
        switch (key)
        {
            case Keys.Enter: DoReprint(); return true;
            case Keys.F4: DoEdit(); return true;
            case Keys.Delete: DoCancel(); return true;
            case Keys.Escape: Close(); return true;
        }
        return base.ProcessCmdKey(ref msg, key);
    }

    SaleSummary? Current => _grid.CurrentRow is { Index: var i } && i >= 0 && i < _rows.Count ? _rows[i] : null;

    void LoadBills()
    {
        try
        {
            using var con = Db.Connect();
            _rows = Sales.List(con, _day.Value.ToString("yyyy-MM-dd"));
        }
        catch (Exception ex) { Ui.Error(this, ex.Message); _rows = new(); }
        _grid.Rows.Clear();
        foreach (var b in _rows)
        {
            var time = DateTime.TryParse(b.Ts, out var t) ? t.ToString("hh:mm tt") : b.Ts;
            int r = _grid.Rows.Add(b.BillNo, time, b.Items, Ui.Rs(b.Total), b.Cancelled ? "CANCELLED" : b.Mode, b.Customer ?? "");
            if (b.Cancelled) _grid.Rows[r].DefaultCellStyle.ForeColor = Ui.Bad;
        }
        var live = _rows.Where(b => !b.Cancelled).ToList();
        _sum.Text = $"{live.Count} bill{(live.Count == 1 ? "" : "s")}   Rs {Ui.Rs(live.Sum(b => b.Total))}" + (_rows.Count > live.Count ? $"   ({_rows.Count - live.Count} cancelled)" : "");
        ShowBill();
    }

    void ShowBill()
    {
        _pic.Image?.Dispose(); _pic.Image = null;
        if (Current is not { } b) return;
        try
        {
            using var con = Db.Connect();
            _pic.Image = ReceiptPrinter.Preview(Db.Settings(con), Sales.Load(con, b.Id), false);
        }
        catch (Exception ex) { Ui.Error(this, ex.Message); }
    }

    void DoReprint()
    {
        if (Current is not { } b) return;
        try
        {
            using var con = Db.Connect();
            var d = Sales.Load(con, b.Id);
            bool dup = Sales.LogPrint(con, b.Id);
            ReceiptPrinter.Print(Db.Settings(con), d, dup);
        }
        catch (Exception ex) { Ui.Error(this, $"Bill {b.BillNo} could not be printed:\n{ex.Message}"); }
    }

    void DoEdit()
    {
        if (Current is not { } b) return;
        if (b.Cancelled) { Ui.Error(this, "A cancelled bill cannot be edited."); return; }
        if (!Ui.OwnerPin(this, $"Edit bill {b.BillNo}?")) return;
        try { using var con = Db.Connect(); Edit = Sales.Load(con, b.Id); }
        catch (Exception ex) { Ui.Error(this, ex.Message); return; }
        Close();
    }

    void DoCancel()
    {
        if (Current is not { } b) return;
        if (b.Cancelled) { Ui.Error(this, "This bill is already cancelled."); return; }
        if (MessageBox.Show(this, $"Cancel bill {b.BillNo}  Rs {Ui.Rs(b.Total)}?\nIts stock goes back.", "Cancel bill",
                            MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        if (!Ui.OwnerPin(this, $"Cancel bill {b.BillNo}?")) return;
        var reason = Prompt.Ask(this, "Cancel bill", "Reason (not needed):") ?? "";
        try { using var con = Db.Connect(); Sales.Cancel(con, b.Id, reason); }
        catch (Exception ex) { Ui.Error(this, ex.Message); }
        int at = _grid.CurrentRow?.Index ?? 0;
        LoadBills();
        if (at < _grid.Rows.Count) _grid.CurrentCell = _grid.Rows[at].Cells[0];
    }
}
