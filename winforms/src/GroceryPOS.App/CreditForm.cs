using GroceryPOS.Core;

namespace GroceryPOS.App;

/// <summary>
/// Credit bills (F11 in billing): vvmbill's customer accounts window.
/// Left: customers and what they owe. Right: the picked customer's credit bills and payments, with the running balance
/// (Enter or a click on a bill shows it). Bottom: take a payment - F1 cash (into the drawer) / F2 UPI (QR for the amount),
/// Less = written off (owner PIN). F4 = mobile number, F6 = copy a reminder for WhatsApp. Esc closes.
/// </summary>
sealed class CreditForm : Form
{
    readonly TextBox _search = Ui.Box(13, 220);
    readonly CheckBox _owing = new() { Text = "Only those who owe", Checked = true, AutoSize = true, Font = Ui.F(11) };
    readonly Label _total = Ui.Label("", 12, FontStyle.Bold, Ui.BrandDark);
    readonly DataGridView _list = new();
    readonly DataGridView _ledger = new();
    readonly Label _title = Ui.Label("", 14, FontStyle.Bold, Ui.BrandDark);
    readonly TextBox _amount = Ui.Box(16, 140);
    readonly TextBox _less = Ui.Box(14, 150);
    readonly TextBox _note = Ui.Box(12, 240);
    readonly RadioButton _cash = new() { Text = "F1  Cash", Checked = true, AutoSize = true, Font = Ui.F(12, FontStyle.Bold) };
    readonly RadioButton _upi = new() { Text = "F2  UPI", AutoSize = true, Font = Ui.F(12, FontStyle.Bold) };
    readonly PictureBox _qr = new() { Size = new Size(130, 130), SizeMode = PictureBoxSizeMode.Zoom, Visible = false };
    readonly Label _msg = Ui.Label("", 11, FontStyle.Bold, Ui.Muted);
    readonly Dictionary<string, string> _cfg;
    List<CustomerBalance> _rows = new();
    List<LedgerRow> _lines = new();

    public CreditForm()
    {
        Text = "Credit bills - who owes, and payments"; Size = new Size(1280, 760); MinimumSize = new Size(1100, 640);
        BackColor = Color.White; KeyPreview = true; Font = Ui.F(11);
        using (var con = Db.Connect()) _cfg = Db.Settings(con);

        // left: customers
        var left = new Panel { Dock = DockStyle.Left, Width = 560, Padding = new Padding(8) };
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 46, WrapContents = false };
        var find = Ui.Label("Find", 11, FontStyle.Bold, Ui.Muted); find.Margin = new Padding(0, 8, 4, 0);
        _owing.Margin = new Padding(12, 8, 0, 0);
        top.Controls.AddRange([find, _search, _owing]);
        _total.Dock = DockStyle.Bottom; _total.AutoSize = false; _total.Height = 32; _total.TextAlign = ContentAlignment.MiddleLeft;
        Grid(_list, ("Customer", 40, false), ("Mobile", 24, false), ("Owes Rs", 18, true), ("Last bill", 18, false));
        _list.Dock = DockStyle.Fill;
        left.Controls.Add(_list); left.Controls.Add(_total); left.Controls.Add(top);

        // right: account and payment
        var right = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8) };
        _title.Dock = DockStyle.Top; _title.AutoSize = false; _title.Height = 38;
        Grid(_ledger, ("Date", 25, false), ("What", 37, false), ("Credit", 11, true), ("Paid", 11, true), ("Less", 8, true), ("Balance", 12, true));
        _ledger.Dock = DockStyle.Fill;
        var pay = new Panel { Dock = DockStyle.Bottom, Height = 170, BackColor = Ui.Paper };
        int x = 14;
        void Field(string label, Control c)
        {
            var l = Ui.Label(label, 10, FontStyle.Bold, Ui.Muted); l.Location = new Point(x, 10);
            c.Location = new Point(x, 32); pay.Controls.AddRange([l, c]); x += c.Width + 16;
        }
        _amount.TextAlign = _less.TextAlign = HorizontalAlignment.Right;
        Field("Amount paid Rs", _amount);
        Field("Less (write off) Rs", _less);
        Field("Note", _note);
        _cash.Location = new Point(14, 80); _upi.Location = new Point(130, 80);
        var save = Ui.Button("SAVE PAYMENT  (Enter)", Ui.Good, 230, 44); save.Location = new Point(250, 74); save.Click += (_, _) => Save();
        var mobile = Ui.Button("F4  Mobile", Ui.BrandDark, 120, 34); mobile.Location = new Point(14, 126); mobile.Click += (_, _) => EditMobile();
        var remind = Ui.Button("F6  Copy reminder", Ui.BrandDark, 170, 34); remind.Location = new Point(144, 126); remind.Click += (_, _) => CopyReminder();
        _msg.Location = new Point(330, 132); _msg.MaximumSize = new Size(380, 0);
        _qr.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        pay.Controls.AddRange([_cash, _upi, save, mobile, remind, _msg, _qr]);
        pay.Resize += (_, _) => _qr.Location = new Point(pay.Width - 146, 20);
        right.Controls.Add(_ledger); right.Controls.Add(pay); right.Controls.Add(_title);
        Controls.Add(right); Controls.Add(left);

        _search.TextChanged += (_, _) => LoadList();
        _owing.CheckedChanged += (_, _) => LoadList();
        _list.SelectionChanged += (_, _) => ShowLedger();
        _ledger.CellDoubleClick += (_, e) => OpenBill(e.RowIndex);
        _ledger.CellMouseMove += (_, e) => _ledger.Cursor = e.RowIndex >= 0 && e.RowIndex < _lines.Count && _lines[e.RowIndex].SaleId != null ? Cursors.Hand : Cursors.Default;
        _amount.TextChanged += (_, _) => ShowQr();
        _upi.CheckedChanged += (_, _) => ShowQr();
        Shown += (_, _) => { LoadList(); _search.Focus(); };
    }

    static void Grid(DataGridView g, params (string h, int w, bool right)[] cols)
    {
        g.ReadOnly = true; g.AllowUserToAddRows = false; g.RowHeadersVisible = false; g.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        g.MultiSelect = false; g.Font = Ui.F(11); g.BackgroundColor = Color.White; g.BorderStyle = BorderStyle.None;
        g.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill; g.EnableHeadersVisualStyles = false; g.ColumnHeadersHeight = 30;
        g.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing; g.AllowUserToResizeRows = false; g.RowTemplate.Height = 28;
        g.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle { BackColor = Ui.BrandDark, ForeColor = Color.White, Font = Ui.F(10, FontStyle.Bold), SelectionBackColor = Ui.BrandDark };
        g.DefaultCellStyle.SelectionBackColor = Color.FromArgb(204, 236, 240); g.DefaultCellStyle.SelectionForeColor = Ui.Ink;
        foreach (var (h, w, r) in cols)
        {
            var c = new DataGridViewTextBoxColumn { HeaderText = h, FillWeight = w, SortMode = DataGridViewColumnSortMode.NotSortable };
            if (r) c.DefaultCellStyle.Alignment = c.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
            g.Columns.Add(c);
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        switch (key)
        {
            case Keys.Escape: Close(); return true;
            case Keys.F1: _cash.Checked = true; return true;
            case Keys.F2: _upi.Checked = true; return true;
            case Keys.F4: EditMobile(); return true;
            case Keys.F6: CopyReminder(); return true;
            case Keys.Down when _search.Focused && _list.Rows.Count > 0: _list.Focus(); return true;
            case Keys.Enter when _search.Focused || _list.Focused:
                if (Current != null) { _amount.Focus(); _amount.SelectAll(); }
                return true;
            case Keys.Enter when _ledger.Focused: OpenBill(_ledger.CurrentRow?.Index ?? -1); return true;
            case Keys.Enter when _amount.Focused || _less.Focused || _note.Focused: Save(); return true;
        }
        return base.ProcessCmdKey(ref msg, key);
    }

    CustomerBalance? Current => _list.CurrentRow is { } r && r.Index < _rows.Count ? _rows[r.Index] : null;

    static string Day(string? ts) => ts == null ? "" : DateTime.TryParse(ts.Replace('T', ' '), out var d) ? d.ToString("dd-MM-yyyy") : ts;
    static string When(string ts) => DateTime.TryParse(ts.Replace('T', ' '), out var d) ? d.ToString("dd-MM-yyyy hh:mm tt") : ts;

    void LoadList()
    {
        try
        {
            var keep = Current?.Id;
            using (var con = Db.Connect()) _rows = Credit.Balances(con, _search.Text, _owing.Checked);
            _list.Rows.Clear();
            foreach (var c in _rows)
            {
                int r = _list.Rows.Add(c.Name, c.Mobile ?? "", Ui.Rs(c.Owed), Day(c.LastBill));
                if (c.Owed < 0) _list.Rows[r].Cells[2].Style.ForeColor = Ui.Good;      // paid in advance
            }
            int at = keep is { } k ? _rows.FindIndex(c => c.Id == k) : -1;
            if (at >= 0) _list.CurrentCell = _list.Rows[at].Cells[0];
            var owe = _rows.Where(c => c.Owed > 0.004).ToList();
            _total.Text = $"{owe.Count} customer{(owe.Count == 1 ? " owes" : "s owe")}  Rs {Ui.Rs(owe.Sum(c => c.Owed))}";
            ShowLedger();
        }
        catch (Exception ex) { Ui.Error(this, ex.Message); }
    }

    void ShowLedger()
    {
        _ledger.Rows.Clear(); _lines = new();
        if (Current is not { } c) { _title.Text = _rows.Count > 0 ? "Pick a customer on the left" : _search.Text.Trim().Length > 0 ? $"No customer matches \"{_search.Text.Trim()}\"" : _owing.Checked ? "Nobody owes anything" : "No credit customers yet - give credit in the payment window (F3)"; ShowQr(); return; }
        _title.Text = $"{c.Name}  {c.Mobile}    " + (c.Owed >= 0 ? $"owes Rs {Ui.Rs(c.Owed)}" : $"paid in advance Rs {Ui.Rs(-c.Owed)}");
        try { using var con = Db.Connect(); _lines = Credit.Ledger(con, c.Id); }
        catch (Exception ex) { Ui.Error(this, ex.Message); }
        foreach (var l in _lines)
        {
            int r = _ledger.Rows.Add(When(l.Ts), l.What + (l.SaleId != null ? "   ›" : ""), l.Credit > 0 ? Ui.Rs(l.Credit) : "",
                                     l.Paid > 0 ? Ui.Rs(l.Paid) : "", l.Less > 0 ? Ui.Rs(l.Less) : "", Ui.Rs(l.Balance));
            if (l.SaleId != null) _ledger.Rows[r].Cells[1].Style.ForeColor = Ui.Brand;
            else _ledger.Rows[r].Cells[1].Style.ForeColor = Ui.Good;
        }
        if (_ledger.Rows.Count > 0) _ledger.FirstDisplayedScrollingRowIndex = _ledger.Rows.Count - 1;     // newest at the bottom, in view
        _ledger.ClearSelection();
        ShowQr();
    }

    void OpenBill(int row)
    {
        if (row < 0 || row >= _lines.Count || _lines[row].SaleId is not { } id) return;
        try
        {
            using var con = Db.Connect();
            var d = Sales.Load(con, id);
            using var v = new ReceiptView(ReceiptPrinter.Preview(_cfg, d, false), "Bill " + d.BillNo, null);
            v.ShowDialog(this);
        }
        catch (Exception ex) { Ui.Error(this, ex.Message); }
    }

    void ShowQr()
    {
        var upiId = _cfg.GetValueOrDefault("upi_id", "");
        bool show = _upi.Checked && upiId.Length > 0 && Current != null && Ui.Num(_amount.Text) is > 0;
        if (show)
        {
            var old = _qr.Image;
            _qr.Image = Qr.Picture(Qr.UpiLink(upiId, _cfg.GetValueOrDefault("shop_name", ""), Ui.Num(_amount.Text)!.Value,
                                              "Credit " + Current!.Name), 4);
            old?.Dispose();
        }
        _qr.Visible = show;
    }

    void Save()
    {
        if (Current is not { } c) { Bad("Pick the customer first."); _search.Focus(); return; }
        var amt = _amount.Text.Trim().Length == 0 ? 0 : Ui.Num(_amount.Text);
        var less = _less.Text.Trim().Length == 0 ? 0 : Ui.Num(_less.Text);
        if (amt is null or < 0 || less is null or < 0) { Bad("Type numbers only."); return; }
        if (amt + less <= 0) { Bad("Type the amount paid."); _amount.Focus(); return; }
        if (amt + less > c.Owed + 1) { Bad($"That is more than {c.Name} owes (Rs {Ui.Rs(c.Owed)})."); _amount.Focus(); _amount.SelectAll(); return; }
        var mode = _upi.Checked ? "UPI" : "CASH";
        var text = $"{c.Name} pays Rs {Ui.Rs(amt.Value)}" + (amt > 0 ? $" by {mode}" : "") + (less > 0 ? $"\nLess (written off): Rs {Ui.Rs(less.Value)}" : "") +
                   $"\n\nStill owes after this: Rs {Ui.Rs(c.Owed - amt.Value - less.Value)}" + (mode == "CASH" && amt > 0 ? "\nThe cash goes INTO the drawer." : "");
        if (!Quiet && MessageBox.Show(this, text, "Save payment", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        if (less > 0 && !Ui.OwnerPin(this, $"Write off Rs {Ui.Rs(less.Value)} for {c.Name}")) { _less.Focus(); _less.SelectAll(); return; }
        try
        {
            using (var con = Db.Connect()) Credit.Collect(con, c.Id, amt.Value, less.Value, mode, _note.Text);
            _msg.ForeColor = Ui.Good;
            _msg.Text = $"Saved: {c.Name} Rs {Ui.Rs(amt.Value)}{(amt > 0 ? " " + mode : "")}{(less > 0 ? $", less Rs {Ui.Rs(less.Value)}" : "")}";
            _amount.Text = _less.Text = _note.Text = ""; _cash.Checked = true;
            LoadList();
            _search.Text = ""; _search.Focus();     // the whole list again: next customer
        }
        catch (PosException ex) { Bad(ex.Message); }
        catch (Exception ex) { Ui.Error(this, "The payment was NOT saved.\n\n" + ex.Message); }
    }

    void EditMobile()
    {
        if (Current is not { } c) { Bad("Pick the customer first."); return; }
        var typed = Prompt.Ask(this, "Mobile number", $"Mobile number of {c.Name} (empty = none):", c.Mobile ?? "");
        if (typed == null) return;
        try { using var con = Db.Connect(); Credit.SetMobile(con, c.Id, typed); LoadList(); }
        catch (PosException ex) { Bad(ex.Message); }
    }

    void CopyReminder()
    {
        if (Current is not { Owed: > 0 } c) { Bad("Pick a customer who owes."); return; }
        var text = Credit.Reminder(_cfg.GetValueOrDefault("shop_name", "our shop"), c);
        try { Clipboard.SetText(text); _msg.ForeColor = Ui.Good; _msg.Text = "Reminder copied - paste it in WhatsApp."; }
        catch (Exception ex) { Bad("Could not copy: " + ex.Message); }
    }

    void Bad(string t) { System.Media.SystemSounds.Beep.Play(); _msg.ForeColor = Ui.Bad; _msg.Text = t; }

    // ------------------------------------------------------------------ for the screen check only

    internal static bool Quiet;
    internal void FindForTest(string text, bool all) { _owing.Checked = !all; _search.Text = text; }
    internal void PayForTest(string name, string amount, string less, bool upi)
    {
        _search.Text = name; Application.DoEvents();
        _amount.Text = amount; _less.Text = less; _upi.Checked = upi; _cash.Checked = !upi;
        Save();
    }
    internal string Snapshot() => $"{_title.Text} || rows={_rows.Count} lines={_lines.Count} last={(_lines.Count > 0 ? _lines[^1].What + " bal " + _lines[^1].Balance : "")} msg={_msg.Text} total={_total.Text}";
}
