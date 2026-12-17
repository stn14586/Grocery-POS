using GroceryPOS.Core;

namespace GroceryPOS.App;

/// <summary>
/// Expenses (F3 in billing): vvmbill's expense window. For > Enter > Amount > Enter > Note > Enter saves.
/// "For" narrows as you type (any part of the name); a new name becomes a new head. F1 cash (out of the drawer) / F2 UPI.
/// The day's list has one line per head with its entries added up; F4 or a double-click changes an entry, Del deletes it
/// (free for 10 minutes, then the owner PIN; the old entry is kept in the log). The day picker shows earlier days.
/// At the bottom: the drawer for that day - cash sales + cash from credit customers - cash purchases - cash expenses.
/// </summary>
sealed class ExpenseForm : Form
{
    readonly ComboBox _head = new() { Font = Ui.F(14), Width = 380, DropDownStyle = ComboBoxStyle.DropDown, MaxDropDownItems = 14 };
    readonly TextBox _amount = Ui.Box(16, 150);
    readonly TextBox _note = Ui.Box(14, 380);
    readonly RadioButton _cash = new() { Text = "F1  Cash (from drawer)", Checked = true, AutoSize = true, Font = Ui.F(12, FontStyle.Bold) };
    readonly RadioButton _upi = new() { Text = "F2  UPI", AutoSize = true, Font = Ui.F(12, FontStyle.Bold) };
    readonly DateTimePicker _day = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "dd-MM-yyyy  ddd", Font = Ui.F(12), Width = 180 };
    readonly Label _dayNote = Ui.Label("", 10, FontStyle.Bold, Ui.Warn);
    readonly Button _save = Ui.Button("SAVE  (Enter)", Ui.Good, 170, 44);
    readonly Button _edit = Ui.Button("F4  Change", Ui.Brand, 140, 44);
    readonly Label _total = Ui.Label("", 12, FontStyle.Bold, Ui.BrandDark);
    readonly Label _msg = Ui.Label("", 11, FontStyle.Bold, Ui.Muted);
    readonly DataGridView _grid = new();
    readonly Label _drawer = Ui.Label("", 12, FontStyle.Bold, Ui.Ink);
    List<ExpenseHead> _heads = new();
    List<ExpenseRow> _rows = new();
    List<(string Head, List<ExpenseRow> Rows)> _groups = new();
    ExpenseRow? _editing;
    bool _filtering, _dayLoading;

    public ExpenseForm()
    {
        Text = "Expenses"; Size = new Size(1240, 780); MinimumSize = new Size(1100, 640); BackColor = Color.White; KeyPreview = true; Font = Ui.F(11);

        var top = new Panel { Dock = DockStyle.Top, Height = 214 };
        int y = 14;
        void Cap(string text, int yy) { var l = Ui.Label(text, 12, FontStyle.Bold, Ui.Muted); l.Location = new Point(18, yy + 6); top.Controls.Add(l); }
        Cap("For", y); _head.Location = new Point(130, y); top.Controls.Add(_head);
        var dayLbl = Ui.Label("Day", 12, FontStyle.Bold, Ui.Muted); dayLbl.Location = new Point(540, y + 6);
        _day.Location = new Point(586, y + 2); _day.MaxDate = DateTime.Today.AddDays(1); _day.Value = DateTime.Today;
        _day.ValueChanged += (_, _) => { if (!_dayLoading) { CancelEdit(); LoadList(); } };
        var prev = Ui.Button("◀", Ui.Muted, 40, 32); prev.Location = new Point(774, y + 1); prev.Click += (_, _) => _day.Value = _day.Value.AddDays(-1);
        var next = Ui.Button("▶", Ui.Muted, 40, 32); next.Location = new Point(818, y + 1);
        next.Click += (_, _) => { if (_day.Value.Date < DateTime.Today) _day.Value = _day.Value.AddDays(1); };
        var today = Ui.Button("Today", Ui.Brand, 80, 32); today.Location = new Point(862, y + 1); today.Click += (_, _) => _day.Value = DateTime.Today;
        _dayNote.Location = new Point(952, y + 9);
        top.Controls.AddRange([dayLbl, _day, prev, next, today, _dayNote]); y += 50;

        Cap("Amount Rs", y); _amount.Location = new Point(130, y); _amount.TextAlign = HorizontalAlignment.Right;
        _cash.Location = new Point(300, y + 8); _upi.Location = new Point(530, y + 8);
        top.Controls.AddRange([_amount, _cash, _upi]); y += 52;

        Cap("Note", y); _note.Location = new Point(130, y);
        _save.Location = new Point(530, y - 6); _save.Click += (_, _) => Save();
        _edit.Location = new Point(710, y - 6); _edit.Click += (_, _) => EditSelected();
        var del = Ui.Button("Del  Delete", Ui.Bad, 140, 44); del.Location = new Point(860, y - 6); del.Click += (_, _) => DeleteSelected();
        top.Controls.AddRange([_note, _save, _edit, del]); y += 54;
        _total.Location = new Point(18, y); _msg.Location = new Point(560, y + 2); _msg.MaximumSize = new Size(640, 0);
        top.Controls.AddRange([_total, _msg]);

        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 76, BackColor = Ui.Paper };
        _drawer.Location = new Point(18, 10); _drawer.MaximumSize = new Size(1180, 0);
        bottom.Controls.Add(_drawer);

        _grid.ReadOnly = true; _grid.AllowUserToAddRows = false; _grid.RowHeadersVisible = false; _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.MultiSelect = false; _grid.Font = Ui.F(11); _grid.BackgroundColor = Color.White; _grid.BorderStyle = BorderStyle.None;
        _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill; _grid.EnableHeadersVisualStyles = false; _grid.ColumnHeadersHeight = 30;
        _grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing; _grid.AllowUserToResizeRows = false;
        _grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle { BackColor = Ui.BrandDark, ForeColor = Color.White, Font = Ui.F(10, FontStyle.Bold), SelectionBackColor = Ui.BrandDark };
        _grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(204, 236, 240); _grid.DefaultCellStyle.SelectionForeColor = Ui.Ink;
        foreach (var (h, w) in new[] { ("For", 16), ("Entries", 44), ("Cash", 10), ("UPI", 10), ("Total Rs", 11), ("Last", 9) })
            _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = h, FillWeight = w, SortMode = DataGridViewColumnSortMode.NotSortable });
        for (int c = 2; c <= 4; c++) _grid.Columns[c].DefaultCellStyle.Alignment = _grid.Columns[c].HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
        _grid.Columns[4].DefaultCellStyle.Font = Ui.F(11, FontStyle.Bold);
        _grid.Columns[1].DefaultCellStyle.WrapMode = DataGridViewTriState.True; _grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
        _grid.Dock = DockStyle.Fill;
        _grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) EditSelected(); };

        Controls.Add(_grid); Controls.Add(bottom); Controls.Add(top);

        _head.TextUpdate += (_, _) => FilterHeads();
        _head.DropDown += (_, _) => { if (!_filtering && _head.Text.Trim() == "") FillHeads(_heads); };
        _head.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            if (PickedHead() == null && _head.Text.Trim().Length > 0 && _head.Items.Count > 0) { _head.DroppedDown = false; _head.SelectedIndex = 0; }
            _amount.Focus(); _amount.SelectAll();
        };
        _amount.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; _note.Focus(); } };
        _note.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Save(); } };
        Shown += (_, _) => { LoadAll(); _head.Focus(); };
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        switch (key)
        {
            case Keys.Escape when _editing != null: CancelEdit(); _msg.Text = "Change cancelled."; return true;
            case Keys.Escape when _head.DroppedDown: _head.DroppedDown = false; return true;
            case Keys.Escape: Close(); return true;
            case Keys.F1: _cash.Checked = true; return true;
            case Keys.F2: _upi.Checked = true; return true;
            case Keys.F4: EditSelected(); return true;
            case Keys.Delete when _grid.Focused: DeleteSelected(); return true;
        }
        return base.ProcessCmdKey(ref msg, key);
    }

    void LoadAll()
    {
        try { using var con = Db.Connect(); _heads = Expenses.Heads(con); }
        catch (Exception ex) { Ui.Error(this, ex.Message); }
        FillHeads(_heads);
        LoadList();
    }

    string Day => _day.Value.ToString("yyyy-MM-dd");

    void LoadList(long? selectId = null)
    {
        bool isToday = _day.Value.Date == DateTime.Today;
        var keep = _grid.CurrentRow is { Index: >= 0 } cr && cr.Index < _groups.Count ? _groups[cr.Index].Head : null;
        DrawerDay d;
        try
        {
            using var con = Db.Connect();
            _rows = Expenses.ForDay(con, Day);
            d = Expenses.Drawer(con, Day);
        }
        catch (Exception ex) { Ui.Error(this, ex.Message); return; }
        if (selectId != null) keep = _rows.FirstOrDefault(r => r.Id == selectId)?.Head;
        _groups = _rows.GroupBy(r => r.Head).Select(g => (g.Key, g.ToList())).OrderByDescending(g => g.Item2.Sum(r => r.Amount)).ToList();
        _grid.Rows.Clear();
        foreach (var (head, rows) in _groups)
            _grid.Rows.Add(head, Entries(rows), Sum(rows, "CASH"), Sum(rows, "UPI"), Ui.Rs(rows.Sum(r => r.Amount)), rows[^1].At.ToString("hh:mm tt"));
        _grid.ClearSelection();
        int at = keep == null ? -1 : _groups.FindIndex(g => g.Head == keep);
        if (at >= 0) { _grid.CurrentCell = _grid.Rows[at].Cells[0]; _grid.Rows[at].Selected = true; }

        _dayNote.Text = isToday ? "" : "An earlier day - new expenses still go to today";
        double cash = _rows.Where(r => r.Mode == "CASH").Sum(r => r.Amount), upi = _rows.Where(r => r.Mode == "UPI").Sum(r => r.Amount);
        _total.Text = $"{(isToday ? "Today" : _day.Value.ToString("dd-MM-yyyy"))}:  {_rows.Count} entr{(_rows.Count == 1 ? "y" : "ies")},  Rs {Ui.Rs(cash + upi)}" +
                      $"   (cash {Ui.Rs(cash)}{(upi > 0 ? $", UPI {Ui.Rs(upi)}" : "")})";
        _drawer.Text = $"DRAWER {(isToday ? "TODAY" : _day.Value.ToString("dd-MM-yyyy"))}:  cash sales {Ui.Rs(d.CashSales)}  +  from credit customers {Ui.Rs(d.CashCollected)}" +
                       $"  -  cash purchases {Ui.Rs(d.CashPurchases)}  -  cash expenses {Ui.Rs(d.CashExpenses)}  =  Rs {Ui.Rs(d.Expected)}\n" +
                       "plus the cash the drawer started the day with.";
        _drawer.ForeColor = d.Expected < 0 ? Ui.Bad : Ui.BrandDark;
    }

    static string Sum(IEnumerable<ExpenseRow> rows, string mode) { var s = rows.Where(r => r.Mode == mode).Sum(r => r.Amount); return s == 0 ? "" : Ui.Rs(s); }

    /// <summary>Each entry with its note, in time order: "milk 40 + snacks 60 (UPI)".</summary>
    static string Entries(List<ExpenseRow> rows) =>
        string.Join(" + ", rows.Select(r => (r.Note is { Length: > 0 } n ? n + " " : "") + r.Amount.ToString("0.##") + (r.Mode == "UPI" ? " (UPI)" : "")));

    ExpenseHead? PickedHead() => _heads.FirstOrDefault(h => h.Name.Equals(_head.Text.Trim(), StringComparison.OrdinalIgnoreCase));

    void FillHeads(IEnumerable<ExpenseHead> list)
    {
        _filtering = true;
        _head.BeginUpdate(); _head.Items.Clear(); foreach (var h in list) _head.Items.Add(h.Name); _head.EndUpdate();
        _filtering = false;
    }

    void FilterHeads()
    {
        if (_filtering) return;
        var t = _head.Text; int caret = _head.SelectionStart;
        var key = t.Trim();
        var matches = key == "" ? _heads
            : _heads.Where(h => h.Name.Contains(key, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(h => h.Name.StartsWith(key, StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(h => h.Name).ToList();
        FillHeads(matches);
        _filtering = true;
        _head.DroppedDown = matches.Count > 0;
        _head.Text = t; _head.SelectionStart = Math.Min(caret, t.Length); _head.SelectionLength = 0;
        Cursor.Current = Cursors.Default;
        _filtering = false;
    }

    void Save()
    {
        var name = _head.Text.Trim();
        if (name.Length == 0) { Bad("Type or pick what it is for."); _head.Focus(); return; }
        if (Ui.Num(_amount.Text) is not { } amt || amt <= 0) { Bad("Type the amount."); _amount.Focus(); _amount.SelectAll(); return; }
        if (PickedHead() == null && !Ask($"\"{name}\" is new. Add it to the list of expenses?")) { _head.Focus(); return; }
        var mode = _upi.Checked ? "UPI" : "CASH";
        try
        {
            using var con = Db.Connect();
            var headId = Expenses.HeadFor(con, name);
            long id;
            if (_editing is { } e)
            {
                bool pin = Expenses.NeedsPin(e);
                if (pin && !Ui.OwnerPin(this, $"Change the {e.At:dd-MM hh:mm tt} expense ({e.Head} Rs {Ui.Rs(e.Amount)})")) return;
                Expenses.Edit(con, e.Id, headId, amt, mode, _note.Text, pin);
                id = e.Id;
                Good($"Changed: {name}  Rs {Ui.Rs(amt)}  (the old entry is kept in the log)");
            }
            else
            {
                id = Expenses.Add(con, headId, amt, mode, _note.Text);
                Good($"Saved: {name}  Rs {Ui.Rs(amt)} {mode}" + (mode == "CASH" ? " - out of the drawer" : ""));
                _dayLoading = true; _day.Value = DateTime.Today; _dayLoading = false;      // a new entry is today's
            }
            _heads = Expenses.Heads(con);
            ClearEntry();
            LoadList(id);
            _head.Focus();
        }
        catch (PosException ex) { Bad(ex.Message); }
    }

    /// <summary>The entry behind the picked line: the only one, or the one picked from that head's entries.</summary>
    ExpenseRow? SelectedEntry(string doing)
    {
        if (_grid.CurrentRow is not { Index: >= 0 } row || row.Index >= _groups.Count || _grid.SelectedRows.Count == 0) return null;
        var (head, rows) = _groups[row.Index];
        if (rows.Count == 1) return rows[0];
        var pick = Picker.Choose(this, doing, $"Which {head} entry?",
                                 rows.Select(r => $"{r.At:hh:mm tt}   Rs {Ui.Rs(r.Amount)} {(r.Mode == "UPI" ? "UPI " : "")}  {r.Note}").ToList());
        return pick is { } p ? rows[p] : null;
    }

    void EditSelected()
    {
        if (_editing != null) { CancelEdit(); _msg.Text = "Change cancelled."; return; }
        if (SelectedEntry("Change") is not { } r) { Bad("Pick a line in the list first."); _grid.Focus(); return; }
        _editing = r;
        FillHeads(_heads); _head.Text = r.Head;
        _amount.Text = r.Amount.ToString("0.##"); _note.Text = r.Note ?? "";
        _cash.Checked = r.Mode == "CASH"; _upi.Checked = r.Mode == "UPI";
        _save.Text = "SAVE CHANGE"; _save.BackColor = Ui.Warn; _edit.Text = "Esc  Cancel";
        _msg.ForeColor = Ui.Warn;
        _msg.Text = $"Changing the {r.At:dd-MM hh:mm tt} entry." + (Expenses.NeedsPin(r) ? " Older than 10 minutes: the owner PIN is asked." : "") + " Esc cancels.";
        _amount.Focus(); _amount.SelectAll();
    }

    void CancelEdit() { if (_editing != null) ClearEntry(); }

    void ClearEntry()
    {
        _editing = null;
        _save.Text = "SAVE  (Enter)"; _save.BackColor = Ui.Good; _edit.Text = "F4  Change";
        _amount.Text = ""; _note.Text = ""; FillHeads(_heads); _head.Text = ""; _cash.Checked = true;
    }

    void DeleteSelected()
    {
        if (SelectedEntry("Delete") is not { } r) { Bad("Pick a line in the list first."); _grid.Focus(); return; }
        if (!Ask($"Delete this expense?\n{r.At:dd-MM  hh:mm tt}   {r.Head}   Rs {Ui.Rs(r.Amount)}")) return;
        bool pin = Expenses.NeedsPin(r);
        if (pin && !Ui.OwnerPin(this, $"Delete the {r.At:dd-MM hh:mm tt} expense ({r.Head} Rs {Ui.Rs(r.Amount)})")) return;
        try
        {
            using (var con = Db.Connect()) Expenses.Delete(con, r.Id, pin);
            CancelEdit();
            Good("Deleted (kept in the log).");
            LoadList();
        }
        catch (PosException ex) { Bad(ex.Message); }
    }

    bool Ask(string q) => Quiet || MessageBox.Show(this, q, "Expenses", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
    void Bad(string t) { System.Media.SystemSounds.Beep.Play(); _msg.ForeColor = Ui.Bad; _msg.Text = t; }
    void Good(string t) { _msg.ForeColor = Ui.Good; _msg.Text = t; }

    // ------------------------------------------------------------------ for the screen check only

    internal static bool Quiet;
    internal void AddForTest(string head, string amount, string note, bool upi)
    {
        _head.Text = head; _amount.Text = amount; _note.Text = note; _upi.Checked = upi; _cash.Checked = !upi;
        Save();
    }
    internal void PickLineForTest(string head)
    {
        int at = _groups.FindIndex(g => g.Head == head);
        if (at >= 0) { _grid.CurrentCell = _grid.Rows[at].Cells[0]; _grid.Rows[at].Selected = true; }
    }
    internal void EditForTest(string amount) { EditSelected(); _amount.Text = amount; Save(); }
    internal void DeleteForTest() => DeleteSelected();
    internal void ReloadForTest() => LoadList();
    internal string Snapshot() => $"{_total.Text} || groups={string.Join(" | ", _groups.Select(g => g.Head + ": " + Entries(g.Rows)))} || msg={_msg.Text} || {_drawer.Text.Replace("\n", " ")}";
}
