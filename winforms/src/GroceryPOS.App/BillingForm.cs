using GroceryPOS.Core;

namespace GroceryPOS.App;

/// <summary>
/// The counter billing window, modelled on vvmbill's BillingForm. Everything is typed straight into the grid:
///   new row: scan / type CODE > Enter > QTY (1, selected) > Enter > next new row.  Enter on an empty new row (or Space) = pay.
///   Code can be a barcode, a PLU, a scale label (2x: weight on the label, added at once), "3*code" (qty 3),
///   or letters: the item finder opens under the cell (↓ to choose, Enter to pick).
///   Two MRPs in stock = the MRP picker. Never above MRP. Loose items: "250" = 250 g, "1.5" = 1.5 kg.
///   ↑/↓ to any line, type a new code or qty (→ rate, with the owner PIN), Enter = save it and back to the new row.
///   Del removes the line. F1 next of 3 bills, F2 bills, F7 print last, F9 discount, Esc clears.
/// </summary>
sealed class BillingForm : Form
{
    const int CNo = 0, CCode = 1, CItem = 2, CQty = 3, CUnit = 4, CMrp = 5, CRate = 6, CAmt = 7, CStock = 8;

    /// <summary>One bill on the counter. 3 can be open at once (F1 moves to the next).</summary>
    sealed class Slot
    {
        public BillDraft Bill = new();
        public BillLine? Pending;          // item picked on the new row, waiting for its qty
        public SaleDetail? Editing;        // set while editing a saved bill
        public bool RateOk;                // owner PIN given for rate changes on this bill
        public bool IsEmpty => Bill.Lines.Count == 0 && Pending == null && Editing == null;
    }
    readonly Slot[] _slots = [new(), new(), new()];
    int _slot;
    Slot S => _slots[_slot];
    BillDraft Bill => S.Bill;
    bool _rendering;

    Dictionary<string, string> _cfg = new();
    long? _lastId;                                         // the last bill saved here: F7 prints it
    (string billNo, double net, double change, int slot)? _justSaved;
    readonly Label[] _tabs = new Label[3];

    readonly Label _shopName = Ui.Label("", 15, FontStyle.Bold, Color.White);
    readonly Label _clock = Ui.Label("", 11, FontStyle.Bold, Color.White);
    readonly Label _mode = Ui.Label("", 11, FontStyle.Bold, Color.Yellow);
    readonly Label _hint = Ui.Label("", 12, FontStyle.Regular, Ui.Ink);
    readonly Label _status = Ui.Label("", 12, FontStyle.Regular, Ui.Ink);
    readonly ListBox _finder = new() { Font = new Font("Consolas", 13f), Visible = false, Width = 640, Height = 300, IntegralHeight = false, BorderStyle = BorderStyle.FixedSingle };
    readonly EntryGrid _grid = new();
    readonly Label _count = Ui.Label("", 12, FontStyle.Regular, Ui.Muted);
    readonly Label _gross = Ui.Label("", 16);
    readonly Label _disc = Ui.Label("", 16);
    readonly Label _round = Ui.Label("", 16);
    readonly Label _saved = Ui.Label("", 12, FontStyle.Bold, Ui.Good);
    readonly Label _net = Ui.Label("", 40, FontStyle.Bold, Ui.BrandDark);
    readonly Label _netCaption = Ui.Label("BILL AMOUNT", 12, FontStyle.Bold, Ui.Muted);
    readonly DataGridView _lastBills = new();
    List<SaleSummary> _lastRows = new();
    readonly System.Windows.Forms.Timer _tick = new() { Interval = 1000 };
    readonly HashSet<Control> _hooked = new();

    public BillingForm()
    {
        Text = "Grocery POS - Billing"; WindowState = FormWindowState.Maximized; MinimumSize = new Size(1200, 700);
        BackColor = Ui.Paper; Font = Ui.F(11); KeyPreview = true;
        LoadSettings();
        BuildLayout();
        _tick.Tick += (_, _) => _clock.Text = DateTime.Now.ToString("dd-MM-yyyy  hh:mm:ss tt");
        _tick.Start();
        Shown += (_, _) => { RefreshLastBills(); GoNewRow(); };
        FormClosed += (_, _) => { _voice?.Dispose(); _mic?.Dispose(); };
        RefreshAll();
    }

    void LoadSettings()
    {
        try { using var con = Db.Connect(); _cfg = Db.Settings(con); }
        catch (Exception ex) { Ui.Error(this, "Could not read settings:\n" + ex.Message); }
        _shopName.Text = _cfg.GetValueOrDefault("shop_name", "Grocery POS");
    }

    // ------------------------------------------------------------------ layout

    void BuildLayout()
    {
        var header = new Panel { Dock = DockStyle.Top, Height = 54, BackColor = Ui.Brand };
        _shopName.Location = new Point(16, 14);
        header.Controls.Add(_shopName);
        var headRight = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false, Padding = new Padding(0, 15, 16, 0), BackColor = Color.Transparent };
        _mode.Margin = new Padding(0, 0, 24, 0);
        headRight.Controls.AddRange([_mode, _clock]);
        header.Controls.Add(headRight);

        // right-hand totals and keys
        var right = new Panel { Dock = DockStyle.Right, Width = 380, BackColor = Color.White };
        right.Paint += (_, e) => e.Graphics.DrawLine(new Pen(Ui.Line), 0, 0, 0, right.Height);
        int y = 16;
        void Row(string label, Label value)
        {
            var l = Ui.Label(label, 14, FontStyle.Regular, Ui.Muted); l.Location = new Point(20, y + 4);
            value.AutoSize = false; value.Size = new Size(200, 32); value.TextAlign = ContentAlignment.MiddleRight; value.Location = new Point(160, y);
            right.Controls.AddRange([l, value]);
            y += 34;
        }
        _count.Location = new Point(20, y); _count.AutoSize = false; _count.Size = new Size(340, 28); right.Controls.Add(_count); y += 30;
        Row("Gross", _gross);
        Row("Discount", _disc);
        Row("Round off", _round);
        _netCaption.Location = new Point(20, y + 8); right.Controls.Add(_netCaption);
        y += 32;
        _net.AutoSize = false; _net.Size = new Size(340, 68); _net.TextAlign = ContentAlignment.MiddleRight; _net.Location = new Point(20, y);
        right.Controls.Add(_net); y += 70;
        _saved.AutoSize = false; _saved.Size = new Size(340, 24); _saved.TextAlign = ContentAlignment.MiddleRight; _saved.Location = new Point(20, y);
        right.Controls.Add(_saved); y += 32;

        void KeyRow(params (string text, Color c, Action a)[] row)
        {
            int w = (340 - 8 * (row.Length - 1)) / row.Length, h = 38;
            for (int i = 0; i < row.Length; i++)
            {
                var (text, c, a) = row[i];
                var b = Ui.Button(text, c, w, h);
                if (row.Length > 2) b.Font = Ui.F(10, FontStyle.Bold);
                b.Location = new Point(20 + i * (w + 8), y);
                b.Click += (_, _) => { if (_grid.IsCurrentCellInEditMode) _grid.CancelEdit(); a(); };
                right.Controls.Add(b);
            }
            y += h + 8;
        }
        KeyRow(("Space  SAVE / PAY", Ui.Good, Pay));
        KeyRow(("F2  Bills: reprint / edit / cancel", Ui.BrandDark, ShowBills));
        KeyRow(("F7  Print last", Ui.BrandDark, PrintLast), ("F9  Discount", Ui.BrandDark, AskDiscount));
        KeyRow(("F10 Purchase", Ui.BrandDark, ShowPurchase), ("F11 Credit", Ui.BrandDark, ShowCredit), ("F5 Items", Ui.BrandDark, ShowItems));
        KeyRow(("F3 Expenses", Ui.BrandDark, ShowExpenses), ("F12 Settings", Ui.Muted, ShowSettings), ("Keys", Ui.Muted, ShowKeys));

        // the last bills under the keys (click = view)
        var head = Ui.Label("LAST BILLS  (click to open)", 10, FontStyle.Bold, Color.White);
        head.AutoSize = false; head.Size = new Size(340, 26); head.Location = new Point(20, y + 4); head.BackColor = Ui.BrandDark;
        head.TextAlign = ContentAlignment.MiddleLeft; head.Padding = new Padding(6, 0, 0, 0);
        right.Controls.Add(head);
        var g = _lastBills;
        g.Location = new Point(20, y + 30); g.Size = new Size(340, 6 * 25 + 4); g.ReadOnly = true; g.AllowUserToAddRows = false; g.AllowUserToResizeRows = false;
        g.RowHeadersVisible = false; g.ColumnHeadersVisible = false; g.BorderStyle = BorderStyle.FixedSingle; g.BackgroundColor = Color.White; g.Font = Ui.F(11);
        g.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal; g.GridColor = Ui.Line; g.TabStop = false;
        g.SelectionMode = DataGridViewSelectionMode.FullRowSelect; g.MultiSelect = false; g.RowTemplate.Height = 25;
        g.DefaultCellStyle.SelectionBackColor = Color.White; g.DefaultCellStyle.SelectionForeColor = Ui.Ink;
        g.AlternatingRowsDefaultCellStyle.BackColor = Ui.Paper; g.AlternatingRowsDefaultCellStyle.SelectionBackColor = Ui.Paper;
        g.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        foreach (var (h, w, r) in new[] { ("Bill", 28, false), ("Time", 24, false), ("Rs", 24, true), ("Paid", 24, false) })
        {
            var c = new DataGridViewTextBoxColumn { HeaderText = h, FillWeight = w, SortMode = DataGridViewColumnSortMode.NotSortable };
            if (r) c.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            g.Columns.Add(c);
        }
        g.CellClick += (_, e) => { if (e.RowIndex >= 0 && e.RowIndex < _lastRows.Count) ViewBill(_lastRows[e.RowIndex].Id); };
        right.Controls.Add(g);

        // the 3 bill tabs above the grid
        var tabBar = new Panel { Dock = DockStyle.Top, Height = 46, BackColor = Ui.Paper };
        for (int i = 0; i < _tabs.Length; i++)
        {
            int slot = i;
            var t = _tabs[i] = Ui.Label("", 12, FontStyle.Bold, Ui.Ink);
            t.AutoSize = false; t.Size = new Size(230, 38); t.Location = new Point(8 + i * 236, 8);
            t.TextAlign = ContentAlignment.MiddleCenter; t.Cursor = Cursors.Hand;
            t.Click += (_, _) => SwitchTo(slot);
            tabBar.Controls.Add(t);
        }

        // the grid
        _grid.Dock = DockStyle.Fill; _grid.AllowUserToAddRows = false; _grid.AllowUserToDeleteRows = false;
        _grid.AllowUserToResizeRows = false; _grid.RowHeadersVisible = false; _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.MultiSelect = false; _grid.BackgroundColor = Ui.Paper; _grid.BorderStyle = BorderStyle.None;
        _grid.EditMode = DataGridViewEditMode.EditOnKeystroke;
        _grid.Font = Ui.F(14); _grid.RowTemplate.Height = 38; _grid.ColumnHeadersHeight = 38;
        _grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        _grid.EnableHeadersVisualStyles = false;
        _grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle { BackColor = Ui.BrandDark, ForeColor = Color.White, Font = Ui.F(11, FontStyle.Bold), SelectionBackColor = Ui.BrandDark };
        _grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(204, 236, 240);
        _grid.DefaultCellStyle.SelectionForeColor = Ui.Ink;
        _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        void Col(string name, int weight, bool rightAlign, bool readOnly)
        {
            var c = new DataGridViewTextBoxColumn { HeaderText = name, FillWeight = weight, SortMode = DataGridViewColumnSortMode.NotSortable, ReadOnly = readOnly };
            if (rightAlign) c.DefaultCellStyle.Alignment = c.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
            _grid.Columns.Add(c);
        }
        Col("#", 4, false, true); Col("Code", 19, false, false); Col("Item", 34, false, true); Col("Qty", 10, true, false);
        Col("Unit", 11, false, true); Col("MRP", 11, true, true); Col("Rate", 11, true, false); Col("Amount", 13, true, true); Col("Stock", 9, true, true);
        _grid.Columns[CCode].DefaultCellStyle.Font = Ui.F(12, FontStyle.Bold);
        _grid.Columns[CStock].DefaultCellStyle.Font = Ui.F(11);
        _grid.Columns[CMrp].DefaultCellStyle.ForeColor = Ui.Muted;

        var status = new Panel { Dock = DockStyle.Bottom, Height = 40, BackColor = Color.White };
        _hint.AutoSize = false; _hint.Dock = DockStyle.Fill; _hint.Padding = new Padding(16, 0, 16, 0); _hint.TextAlign = ContentAlignment.MiddleRight; _hint.AutoEllipsis = true;
        _status.AutoSize = true; _status.Dock = DockStyle.Left; _status.Padding = new Padding(16, 10, 0, 0);
        status.Controls.Add(_hint); status.Controls.Add(_status);

        var middle = new Panel { Dock = DockStyle.Fill };
        middle.Controls.Add(_grid);
        middle.Controls.Add(tabBar);

        Controls.Add(middle);
        Controls.Add(right);
        Controls.Add(status);
        Controls.Add(header);
        Controls.Add(_finder);
        _finder.BringToFront();

        _grid.EnterPressed += OnEnter;
        _grid.SidePressed += MoveSideways;
        _grid.CellEndEdit += (_, e) => { if (!_rendering) RestoreRow(e.RowIndex); };
        // the box with the cursor in strong amber, so it stands out from the light-blue line
        _grid.CellFormatting += (_, e) =>
        {
            if (_grid.CurrentCell is { } cc && e.RowIndex == cc.RowIndex && e.ColumnIndex == cc.ColumnIndex && e.CellStyle is { } st)
            {
                st.BackColor = st.SelectionBackColor = Color.FromArgb(255, 196, 60);
                st.SelectionForeColor = Ui.Ink;
            }
        };
        _grid.CurrentCellChanged += (_, _) => _grid.Invalidate();
        _grid.DeletePressed += () => BeginInvoke(DeleteCurrent);
        _grid.MouseDown += (_, e) => { if (_grid.HitTest(e.X, e.Y).Type == DataGridViewHitTestType.None) BeginInvoke(GoNewRow); };
        _grid.EscapePressed += OnEscape;
        _grid.EditingControlShowing += HookEditor;
        _grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) BeginEditAt(e.RowIndex, e.ColumnIndex == CRate ? CRate : CQty); };
        _finder.KeyDown += FinderKeyDown;
        _finder.DoubleClick += (_, _) => PickFromFinder();
    }

    // ------------------------------------------------------------------ keys

    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        // Space = save/pay, only when nothing is being typed (a space inside a search stays a space)
        if (key == Keys.Space && !_finder.Visible && (!_grid.IsCurrentCellInEditMode || (_grid.EditingControl?.Text.Length ?? 0) == 0)
            && _grid.CurrentCell is { } sc && (IsNewRow(sc.RowIndex) || !_grid.IsCurrentCellInEditMode) && S.Pending == null && Bill.Lines.Count > 0)
        { Pay(); return true; }
        // Left / Right in a box that was just opened (all its text selected, or empty): jump to the next box
        if (key is Keys.Left or Keys.Right && !_finder.Visible && _grid.IsCurrentCellInEditMode && _grid.EditingControl is TextBox etb
            && etb.SelectionLength == etb.Text.Length)
        { MoveSideways(key == Keys.Left ? -1 : +1); return true; }
        if (key == Keys.Down && _finder.Visible && !_finder.Focused && _finder.Items.Count > 0 && _grid.IsCurrentCellInEditMode)
        { FinderEnter(); return true; }
        switch (key)
        {
            case Keys.F1: NextSlot(); return true;
            case Keys.F2: ShowBills(); return true;
            case Keys.F3: ShowExpenses(); return true;
            case Keys.F7: PrintLast(); return true;
            case Keys.F9: AskDiscount(); return true;
            case Keys.F10: ShowPurchase(); return true;
            case Keys.F11: ShowCredit(); return true;
            case Keys.F5: ShowItems(); return true;
            case Keys.F12: ShowSettings(); return true;
            case Keys.F6: StartVoice(); return true;
        }
        return base.ProcessCmdKey(ref msg, key);
    }

    int NewRowIndex => Bill.Lines.Count;
    bool IsNewRow(int r) => r == NewRowIndex;

    void OnEnter()
    {
        if (_finder.Visible)
        {
            if (_finder.SelectedItem == null && _finder.Items.Count > 0) _finder.SelectedIndex = 0;
            PickFromFinder(); return;
        }
        var cell = _grid.CurrentCell;
        if (cell == null) { GoNewRow(); return; }
        int r = cell.RowIndex, c = cell.ColumnIndex;
        bool wasEditing = _grid.IsCurrentCellInEditMode;
        string text = ((wasEditing ? _grid.EditingControl?.Text : cell.Value?.ToString()) ?? "").Trim();
        _grid.EndEdit();

        if (c == CCode && (wasEditing || IsNewRow(r))) CodeEntered(r, text);
        else if (c == CQty && wasEditing) QtyEntered(r, text);
        else if (c == CQty && IsNewRow(r) && S.Pending != null) BeginEditAt(r, CQty, FirstQty(S.Pending));
        else if (c == CRate && wasEditing && !IsNewRow(r)) RateEntered(r, text);
        else GoNewRow();
    }

    /// <summary>Esc: closes the item list, or drops what is half typed; otherwise clears the bill (Enter = Yes).</summary>
    void OnEscape()
    {
        if (_finder.Visible) { _finder.Visible = false; return; }
        bool typing = _grid.IsCurrentCellInEditMode && (_grid.EditingControl?.Text.Trim().Length ?? 0) > 0
                      && !(_grid.CurrentCell is { } c && !IsNewRow(c.RowIndex) && _grid.EditingControl!.Text.Trim() == (c.Value?.ToString() ?? ""));
        _grid.CancelEdit();
        if (typing || S.Pending != null) { S.Pending = null; Hint(""); RefreshAll(); GoNewRow(); return; }
        NewBill(ask: true);
    }

    void NextSlot() => SwitchTo((_slot + 1) % _slots.Length);

    void SwitchTo(int slot)
    {
        if (_grid.IsCurrentCellInEditMode) _grid.CancelEdit();
        _finder.Visible = false;
        if (slot != _slot) { _slot = slot; Hint(""); RefreshAll(); }
        GoNewRow();
    }

    // ------------------------------------------------------------------ code > item > qty

    /// <summary>"3*code" or "3xcode" = qty 3 of that code.</summary>
    static (double? mult, string code) SplitMultiplier(string text)
    {
        var m = System.Text.RegularExpressions.Regex.Match(text, @"^(\d+(?:\.\d+)?)\s*[*xX]\s*(.+)$");
        return m.Success && Ui.Num(m.Groups[1].Value) is { } q and > 0 ? (q, m.Groups[2].Value.Trim()) : (null, text);
    }

    void CodeEntered(int r, string text)
    {
        if (text.Length == 0)
        {
            if (IsNewRow(r))
            {
                if (S.Pending != null) { BeginEditAt(r, CQty, FirstQty(S.Pending)); return; }
                if (Bill.Lines.Count > 0) { Pay(); return; }
            }
            RefreshAll(); GoNewRow(); return;
        }
        var (mult, code) = SplitMultiplier(text);
        if (!code.All(char.IsAsciiDigit))
        {
            ShowFinder(code, r);
            if (_finder.Items.Count == 1) { _finder.SelectedIndex = 0; PickFromFinder(mult); }
            else if (_finder.Items.Count > 1) { _finder.Tag = mult; _finder.SelectedIndex = 0; _finder.Focus(); }
            else { Bad($"No item matches \"{code}\""); BeginEditAt(r, CCode, text); }
            return;
        }
        ScanResult res;
        try
        {
            bool made = false;
            while (true)
            {
                using var con = Db.Connect();
                try { res = Scan.Code(con, code); break; }
                catch (PosException ex) when (ex.Code == 404 && !made && (IsProductCode(code) || Qty.LooksLikeBarcode(code) && !(code.Length == 13 && code[0] == '2')))     // not a scale label
                {
                    // a product the shop does not have yet: make it here (New item box, with the online name lookup)
                    con.Close();
                    if (!NewItemAtCounter(code)) { BeginEditAt(r, CCode, ""); return; }
                    made = true;
                }
                catch (PosException ex) when (ex.Code == 409)
                {
                    var item = Scan.Find(con, code).Item;
                    con.Close();
                    if (!PriceAtCounter(item)) { BeginEditAt(r, CCode, made ? "" : text); return; }
                    using var con2 = Db.Connect();
                    res = Scan.Code(con2, code);
                    break;
                }
            }
        }
        catch (PosException ex)
        {
            Bad(ex.Code switch
            {
                404 => ex.Message + " - add it in Purchase (F10, then F4 new item), or type its name",
                409 => ex.Message,
                _ => ex.Message,
            });
            BeginEditAt(r, CCode, ex.Code == 422 ? "" : text);      // a misread: empty box for the next scan
            return;
        }
        catch (Exception ex) { Ui.Error(this, ex.Message); GoNewRow(); return; }
        Use(r, res, code, mult);
    }

    /// <summary>The scanned / picked item goes on row r: MRP picker when needed, then qty (a scale label is added at once).</summary>
    void Use(int r, ScanResult res, string code, double? mult)
    {
        _finder.Visible = false;
        var opt = BatchPicker.Choose(this, res);
        if (opt == null) { GoNewRow(); return; }
        if (mult != null && res.Item.SoldByWeight) mult = null;          // "3*" means packs, not kg
        var line = BillLine.From(res, opt, res.Qty * (mult ?? 1));
        line.Code = code;
        if (res.FromScale)
        {
            if (IsNewRow(r)) AddLine(line); else ReplaceLine(r, line);
            RefreshAll(); GoNewRow();
            Hint($"{line.Name}   {line.Qty:0.000} kg  x  Rs {Ui.Rs(line.Price)}  =  Rs {Ui.Rs(line.Amount)}");
            return;
        }
        // the same pack at the same price is already on the bill: count it on that line (no second row), cursor in its Qty
        // with the new total, so typing replaces the total and Enter goes on. Loose items never join.
        if (IsNewRow(r) && !line.SoldByWeight && Bill.Lines.FindIndex(l => l.SameAs(line)) is var at and >= 0)
        {
            var same = Bill.Lines[at];
            same.Qty += line.Qty;
            RefreshAll();
            BeginEditAt(at, CQty, Qty.Text(same.Qty, false));
            Hint($"{same.Name} scanned again: now {Qty.Text(same.Qty, false)}  (type to change, Enter = next item)");
            return;
        }
        if (IsNewRow(r))
        {
            S.Pending = line;
            RefreshAll();
            BeginEditAt(r, CQty, FirstQty(line));
        }
        else
        {
            var old = Bill.Lines[r];
            if (!line.SoldByWeight && !old.SoldByWeight) line.Qty = mult ?? old.Qty;
            ReplaceLine(r, line);
            RefreshAll();
            BeginEditAt(r, CQty, Qty.Text(line.Qty, line.SoldByWeight));
        }
        HintForLine(line);
    }

    /// <summary>What the Qty box starts with: 1 for packs (selected, typing replaces it), empty for loose items (weigh first).</summary>
    static string FirstQty(BillLine l) => l.SoldByWeight ? "" : Qty.Text(l.Qty, false);

    void QtyEntered(int r, string text)
    {
        var line = IsNewRow(r) ? S.Pending : r < Bill.Lines.Count ? Bill.Lines[r] : null;
        if (line == null) { BeginEditAt(r, CCode); return; }

        // the scanner fired while the cursor was in Qty: the waiting item is taken as 1 pack (or 1 kg if loose) and the
        // scanned item goes on the next row. A line already on the bill keeps its qty.
        if (Qty.LooksLikeBarcode(text))
        {
            bool looseTaken = IsNewRow(r) && line.SoldByWeight;
            if (IsNewRow(r))
            {
                if (line.SoldByWeight) line.Qty = 1;            // packs keep what is there: 1, or N from N*code
                AddLine(line); S.Pending = null;
            }
            RefreshAll();
            CodeEntered(NewRowIndex, text);
            if (looseTaken) Hint($"{line.Name} taken as 1 kg (↑ to change)", Ui.Warn);
            return;
        }
        if (text.Length == 0)
        {
            if (line.SoldByWeight) { Bad("Type the weight: 250 = 250 g, 1.5 = 1.5 kg"); BeginEditAt(r, CQty, ""); return; }
            text = "1";
        }
        var q = Qty.Parse(text, line.SoldByWeight);
        if (q == null)
        {
            Bad(line.SoldByWeight ? "Type the weight: 250 = 250 g, 1.5 = 1.5 kg" : "Type the number of packs (a whole number).");
            BeginEditAt(r, CQty, text); return;
        }
        if ((line.SoldByWeight ? q > 25 : q > 100) &&
            MessageBox.Show(this, $"{q:0.###} {(line.SoldByWeight ? "kg" : "pcs")} of {line.Name}?\nThat is a lot - is it right?", "Check quantity",
                            MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
        { BeginEditAt(r, CQty, text); return; }

        line.Qty = q.Value;
        if (IsNewRow(r)) { AddLine(line); S.Pending = null; }
        RefreshAll();
        GoNewRow();
    }

    /// <summary>The same pack scanned again adds to its line (never for loose items).</summary>
    void AddLine(BillLine line)
    {
        if (Bill.Lines.FirstOrDefault(l => l.SameAs(line)) is { } same)
        {
            same.Qty += line.Qty;
            Hint($"{same.Name}: now {Qty.Text(same.Qty, false)}");
        }
        else Bill.Lines.Add(line);
    }

    void ReplaceLine(int r, BillLine line)
    {
        Bill.Lines[r] = line;
        // the new item may now match another line: join them
        var other = Bill.Lines.FindIndex(l => l != line && l.SameAs(line));
        if (other >= 0) { Bill.Lines[other].Qty += line.Qty; Bill.Lines.RemoveAt(r); }
    }

    void RateEntered(int r, string text)
    {
        var l = Bill.Lines[r];
        if (Ui.Num(text) is not { } rate || rate <= 0) { Bad("That is not a valid rate."); BeginEditAt(r, CRate, text); return; }
        if (Math.Abs(rate - l.Price) < 0.0001) { GoNewRow(); return; }
        if (rate > l.Mrp + 1e-9) { Bad($"Rs {Ui.Rs(rate)} is above the MRP Rs {Ui.Rs(l.Mrp)} - not allowed."); BeginEditAt(r, CRate, Ui.Rs(l.Price)); return; }
        if (!S.RateOk)
        {
            if (!Ui.OwnerPin(this, $"Change the rate of {l.Name} to Rs {Ui.Rs(rate)}?")) { RefreshAll(); GoNewRow(); return; }
            S.RateOk = true;
        }
        l.Price = Money.R2(rate);
        RefreshAll();
        GoNewRow();
    }

    // ------------------------------------------------------------------ item finder (letters in Code)

    void HookEditor(object? s, DataGridViewEditingControlShowingEventArgs e)
    {
        if (e.Control is not TextBox tb || !_hooked.Add(tb)) return;
        tb.TextChanged += (_, _) =>
        {
            if (_rendering || _grid.CurrentCell == null) return;
            int r = _grid.CurrentCell.RowIndex, c = _grid.CurrentCell.ColumnIndex;
            if (c == CCode)
            {
                var (_, code) = SplitMultiplier(tb.Text.Trim());
                if (code.Length > 0 && !code.All(char.IsAsciiDigit)) ShowFinder(code, r); else _finder.Visible = false;
            }
            else if (c == CQty && (IsNewRow(r) ? S.Pending : r < Bill.Lines.Count ? Bill.Lines[r] : null) is { } line)
            {
                // the amount for the qty typed so far, in grey, on the row
                var t = tb.Text.Trim();
                var q = Qty.LooksLikeBarcode(t) ? null : Qty.Parse(t, line.SoldByWeight);
                var row = _grid.Rows[r];
                row.Cells[CAmt].Value = q != null ? Ui.Rs(Money.R2(q.Value * line.Price)) : "";
                row.Cells[CAmt].Style.ForeColor = Ui.Muted;
                if (q != null) Hint($"{line.Name}:   {Qty.Text(q.Value, line.SoldByWeight)} {(line.SoldByWeight ? "kg" : "pcs")}  x  Rs {Ui.Rs(line.Price)}  =  Rs {Ui.Rs(Money.R2(q.Value * line.Price))}");
            }
        };
        tb.KeyDown += (_, k) =>
        {
            if (k.KeyCode == Keys.Delete && tb.Text.Length == 0) { k.SuppressKeyPress = true; k.Handled = true; BeginInvoke(DeleteCurrent); return; }
            if (k.KeyCode == Keys.Down && _finder.Visible && _finder.Items.Count > 0) { k.SuppressKeyPress = true; k.Handled = true; FinderEnter(); }
        };
    }

    void FinderEnter()
    {
        _finder.SelectedIndex = Math.Min(1, _finder.Items.Count - 1);
        _finder.Focus();
    }

    void ShowFinder(string text, int r)
    {
        List<ItemInfo> hits;
        try { using var con = Db.Connect(); hits = Scan.Search(con, text); }
        catch (Exception ex) { Bad(ex.Message); return; }
        _finder.BeginUpdate(); _finder.Items.Clear();
        foreach (var h in hits) _finder.Items.Add(h);
        _finder.EndUpdate();
        var rect = _grid.GetCellDisplayRectangle(CCode, r, false);
        var below = PointToClient(_grid.PointToScreen(new Point(rect.Left, rect.Bottom + 2)));
        var above = PointToClient(_grid.PointToScreen(new Point(rect.Left, rect.Top - 2 - _finder.Height)));
        _finder.Location = below.Y + _finder.Height < ClientSize.Height - 40 ? below : above;
        _finder.Visible = true; _finder.BringToFront();
        if (_finder.Items.Count > 0) _finder.SelectedIndex = 0;
        Hint(hits.Count == 0 ? "No item matches - check the spelling" : $"{hits.Count} match{(hits.Count == 1 ? "" : "es")}  -  ↓ to choose, Enter to take");
    }

    void FinderKeyDown(object? s, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; PickFromFinder(); }
        else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; _finder.Visible = false; if (_grid.CurrentCell is { } c) BeginEditAt(c.RowIndex, CCode); }
        else if (e.KeyCode == Keys.Up && _finder.SelectedIndex <= 0) { e.SuppressKeyPress = true; _grid.Focus(); _grid.BeginEdit(false); }
    }

    void PickFromFinder(double? mult = null)
    {
        if (_finder.SelectedItem is not ItemInfo item || _grid.CurrentCell == null) return;
        mult ??= _finder.Tag as double?;
        _finder.Tag = null;
        int r = _grid.CurrentCell.RowIndex;
        _grid.CancelEdit();
        _finder.Visible = false;
        _grid.Focus();
        ScanResult res;
        try
        {
            try { using var con = Db.Connect(); res = Scan.ForItem(con, item); }
            catch (PosException ex) when (ex.Code == 409)
            {
                if (!PriceAtCounter(item)) { BeginEditAt(r, CCode); return; }
                using var con = Db.Connect(); res = Scan.ForItem(con, item);
            }
        }
        catch (PosException ex) { Bad(ex.Message); BeginEditAt(r, CCode); return; }
        Use(r, res, item.Plu ?? "", mult);
    }

    /// <summary>An unknown barcode at the counter: the New item box (name filled from the online lookup when listed). False = cancelled.</summary>
    /// <summary>1 to 6 digits: a shop product code (PLU), not a barcode.</summary>
    static bool IsProductCode(string code) => code.Length is >= 1 and <= 6 && code.All(char.IsAsciiDigit);

    bool NewItemAtCounter(string code)
    {
        if (_grid.IsCurrentCellInEditMode) _grid.CancelEdit();
        Hint($"New product {(IsProductCode(code) ? "code " : "")}{code}: name, MRP, selling price, purchase price (Enter to the next, F6 = speak the name)", Ui.Warn);
        using var f = IsProductCode(code) ? new QuickItemForm(null, null, code) : new QuickItemForm(code);
        if (f.ShowDialog(this) == DialogResult.OK && f.ItemId != null) { Hint(""); return true; }
        Hint($"{code}: not added (no new item made)", Ui.Warn);
        return false;
    }

    /// <summary>
    /// An item with no price yet (made in Items / Purchase, no purchase saved): MRP, selling price and purchase price
    /// asked here in the short box, so billing goes on. Stock starts at 0; the next Purchase brings the real stock.
    /// </summary>
    bool PriceAtCounter(ItemInfo item)
    {
        if (_grid.IsCurrentCellInEditMode) _grid.CancelEdit();
        using var f = new QuickItemForm(null, item);
        if (f.ShowDialog(this) == DialogResult.OK) return true;
        Hint($"{item.Name}: no price given - not added", Ui.Warn);
        return false;
    }

    // ------------------------------------------------------------------ voice search (F6)

    VoiceSearch? _voice;

    /// <summary>F6: listen once for an item name. A waiting item (cursor in its Qty) is taken first, as with a scan.</summary>
    void StartVoice()
    {
        if (_voice?.Listening == true) { _voice.Stop(); return; }
        if (_mic?.Recording == true) { _mic.Stop(); return; }
        _finder.Visible = false;
        if (_grid.CurrentCell is { } cc && IsNewRow(cc.RowIndex) && S.Pending != null)
        {
            var typed = (_grid.IsCurrentCellInEditMode ? _grid.EditingControl?.Text : "")?.Trim() ?? "";
            _grid.CancelEdit();
            QtyEntered(cc.RowIndex, typed);
            if (S.Pending != null) return;                   // a loose item still needs its weight
        }
        else if (_grid.IsCurrentCellInEditMode) _grid.CancelEdit();
        try
        {
            if (GoogleKey() is { Length: > 0 } key) { _ = GoogleListenAsync(key); return; }
            if (_voice == null)
            {
                Hint("Getting voice search ready ...", Ui.Muted); Refresh();
                _voice = new VoiceSearch();
                _voice.Heard += (p, c, why) => BeginInvoke(() => OnHeard(p, c, why));
            }
            _voice.Listen();
            Hint("LISTENING - say the item name   (F6 again = stop)", Ui.Brand);
        }
        catch (Exception ex) { Bad("Voice search: " + ex.Message); GoNewRow(); }
    }

    MicRecorder? _mic;
    string GoogleKey() { try { using var con = Db.Connect(); return Db.Settings(con).GetValueOrDefault("google_speech_key", "").Trim(); } catch { return ""; } }

    /// <summary>F6 with a Google key: record the name, Google turns it into Tamil or English text, then it is searched as if typed.</summary>
    async Task GoogleListenAsync(string key)
    {
        try
        {
            _mic?.Dispose();
            _mic = new MicRecorder();
            var rec = _mic.RecordAsync();
            Hint("LISTENING (Google, Tamil / English) - say the item name   (F6 again = stop)", Ui.Brand);
            var pcm = await rec;
            await GoogleRecogniseAsync(pcm, key);
        }
        catch (Exception ex) { if (!IsDisposed) { Bad("Voice search: " + ex.Message); GoNewRow(); } }
    }

    async Task GoogleRecogniseAsync(byte[] pcm, string key)
    {
        if (pcm.Length == 0) { OnHeard(null, 0, "Heard nothing - press F6 and say the item name"); return; }
        Hint("Recognising ...", Ui.Muted);
        List<string> names;
        using (var con = Db.Connect()) names = Db.Rows(con, "SELECT name FROM items WHERE active=1 ORDER BY id DESC LIMIT 500").Select(r => (string)r["name"]!).ToList();
        var heard = await GoogleSpeech.RecognizeAsync(pcm, key, names);
        if (IsDisposed) return;
        OnHeard(heard.Text, 1f, heard.Message);
    }

    internal Task GoogleFromPcmForTest(byte[] pcm, string key) => GoogleRecogniseAsync(pcm, key);
    void OnHeard(string? phrase, float confidence, string why)
    {
        if (IsDisposed) return;
        if (phrase == null) { Bad(why); GoNewRow(); return; }
        if (S.Pending != null) { Bad("Finish the qty of the waiting item first."); GoNewRow(); return; }
        int r = NewRowIndex;
        BeginEditAt(r, CCode, phrase);
        if (confidence >= VoiceSearch.MinConfidence && why != "guess") { CodeEntered(r, phrase); return; }
        // not sure: show what it thinks it heard in the list, nothing is taken until Enter
        ShowFinder(phrase, r);
        if (_finder.Items.Count == 0) { Bad($"Not sure - heard \"{phrase}\". Press F6 and say it again, or type it."); BeginEditAt(r, CCode, ""); return; }
        _finder.SelectedIndex = 0; _finder.Focus();
        Hint($"Did you say \"{phrase}\"?   Enter = yes,  ↓ another,  Esc = no", Ui.Warn);
    }

    internal void VoiceForTest(string phrase, float confidence = 0.9f) { OnHeard(phrase, confidence, ""); Application.DoEvents(); }
    internal VoiceSearch VoiceEngineForTest() => _voice ??= new VoiceSearch();

    // ------------------------------------------------------------------ moving around

    /// <summary>After a box is closed without Enter (arrow away, click): the row shows its real values again.</summary>
    void RestoreRow(int r)
    {
        if (r < 0 || r >= _grid.Rows.Count) return;
        var l = r < Bill.Lines.Count ? Bill.Lines[r] : IsNewRow(r) ? S.Pending : null;
        var row = _grid.Rows[r];
        row.Cells[CAmt].Style.ForeColor = Color.Empty;
        row.Cells[CCode].Value = l?.Code ?? "";
        row.Cells[CQty].Value = l == null || IsNewRow(r) ? "" : Qty.Text(l.Qty, l.SoldByWeight);
        row.Cells[CRate].Value = l == null ? "" : Ui.Rs(l.Price);
        row.Cells[CAmt].Value = l == null || IsNewRow(r) ? "" : Ui.Rs(l.Amount);
    }

    /// <summary>Left / Right: Code ↔ Qty ↔ Rate on the same line, opened ready to type; Enter saves the change.</summary>
    void MoveSideways(int dir)
    {
        if (_finder.Visible || _grid.CurrentCell is not { } c) return;
        int r = c.RowIndex;
        if (IsNewRow(r) && S.Pending == null && _grid.IsCurrentCellInEditMode && (_grid.EditingControl?.Text.Trim().Length ?? 0) > 0) return;
        var cols = new List<int> { CCode };
        if (!IsNewRow(r) || S.Pending != null) cols.Add(CQty);
        if (!IsNewRow(r)) cols.Add(CRate);
        int at = cols.IndexOf(c.ColumnIndex);
        int to = at < 0 ? (dir > 0 ? 0 : cols.Count - 1) : Math.Clamp(at + dir, 0, cols.Count - 1);
        if (at == to) return;
        _grid.CancelEdit();
        RestoreRow(r);
        BeginEditAt(r, cols[to], IsNewRow(r) && cols[to] == CQty && S.Pending != null ? FirstQty(S.Pending) : null);
    }

    void GoNewRow()
    {
        if (_grid.Rows.Count == 0) return;
        BeginEditAt(NewRowIndex, S.Pending != null ? CQty : CCode, S.Pending != null ? FirstQty(S.Pending) : null);
    }

    void BeginEditAt(int r, int c, string? initial = null)
    {
        if (r < 0 || r >= _grid.Rows.Count) return;
        if (_grid.IsCurrentCellInEditMode) _grid.EndEdit();
        if (!_finder.Focused && Form.ActiveForm == this) _grid.Focus();
        _grid.CurrentCell = _grid.Rows[r].Cells[c];
        if (initial != null) _grid.CurrentCell.Value = initial;
        int top = Math.Max(0, r - Math.Max(1, _grid.DisplayedRowCount(false) - 2));
        if (_grid.FirstDisplayedScrollingRowIndex < top || _grid.FirstDisplayedScrollingRowIndex > r) _grid.FirstDisplayedScrollingRowIndex = top;
        if (_grid.CurrentCell.ReadOnly) return;
        _grid.BeginEdit(true);
        _grid.EditingControl?.Focus();
        // often still inside the Enter key that brought us here: once it is done, make sure the box really has the cursor
        if (IsHandleCreated)
            BeginInvoke(() =>
            {
                if (Form.ActiveForm != this) return;
                if (_finder.Visible || _grid.CurrentCell is not { } cell || cell.RowIndex != r || cell.ColumnIndex != c) return;
                if (!_grid.IsCurrentCellInEditMode) _grid.BeginEdit(true);
                if (_grid.EditingControl is { Focused: false } ec) ec.Focus();
            });
    }

    void DeleteCurrent()
    {
        if (_grid.CurrentCell is not { } cell) return;
        int r = cell.RowIndex;
        if (IsNewRow(r))
        {
            if (S.Pending != null) { S.Pending = null; RefreshAll(); GoNewRow(); return; }
            if (Bill.Lines.Count == 0) { GoNewRow(); return; }
            r = Bill.Lines.Count - 1;                    // Del on the empty row = remove the line just above it
        }
        var line = Bill.Lines[r];
        Bill.Lines.RemoveAt(r);                          // no question - the hint line says what went
        Hint($"Removed line {r + 1}: {line.Name}  {Qty.Text(line.Qty, line.SoldByWeight)} {(line.SoldByWeight ? "kg" : "pcs")}", Ui.Warn);
        RefreshAll();
        GoNewRow();
    }

    // ------------------------------------------------------------------ actions

    void AskDiscount()
    {
        if (Bill.Lines.Count == 0) return;
        _grid.CancelEdit();
        using var f = new DiscountForm(Bill);
        if (f.ShowDialog(this) == DialogResult.OK)
        {
            Bill.DiscPct = f.Pct; Bill.DiscRs = f.Rs;
            RefreshAll();
            BeginInvoke(Pay);       // Enter on the discount box goes straight on to payment
            return;
        }
        RefreshAll();
        GoNewRow();
    }

    void Pay()
    {
        if (_grid.IsCurrentCellInEditMode) _grid.CancelEdit();
        _finder.Visible = false;
        if (S.Pending != null) { Bad($"Finish {S.Pending.Name}: type the quantity and press Enter (or Esc to drop it)."); GoNewRow(); return; }
        if (Bill.Lines.Count == 0) { System.Media.SystemSounds.Beep.Play(); GoNewRow(); return; }
        LoadSettings();
        var before = S.Editing is { } ed ? new Payment { CustomerId = ed.CustomerId, CustomerName = ed.Customer, CustomerMobile = ed.CustomerMobile } : null;
        using var pay = new PaymentForm(Bill, _cfg, S.Editing?.BillNo, before);
        if (pay.ShowDialog(this) != DialogResult.OK) { GoNewRow(); return; }
        try
        {
            using var con = Db.Connect();
            var editing = S.Editing;
            var r = Sales.Save(con, Bill, pay.Result, editing?.Id);
            _lastId = r.Id;
            var change = pay.Result.Change;
            _justSaved = (r.BillNo, r.Total, change, _slot);
            _status.ForeColor = Ui.Good;
            _status.Text = $"{(editing != null ? "Updated" : "Saved")} bill {r.BillNo}   Rs {Ui.Rs(r.Total)}   {pay.Result.Mode}" +
                           (change > 0 ? $"      GIVE CHANGE  Rs {Ui.Rs(change)}" : "") + "      F7 = print again";
            NewBill(ask: false);
            RefreshLastBills();
            if (_cfg.GetValueOrDefault("print_on_save", "1") == "1") PrintBill(r.Id);
        }
        catch (PosException ex) { Ui.Error(this, ex.Message); GoNewRow(); }
        catch (Exception ex) { Ui.Error(this, "The bill was NOT saved.\n\n" + ex.Message); GoNewRow(); }
    }

    void PrintLast()
    {
        if (_grid.IsCurrentCellInEditMode) _grid.CancelEdit();
        try
        {
            if (_lastId == null) { using var con = Db.Connect(); _lastId = Sales.LastSaleId(con); }
            if (_lastId is not { } id) { Bad("No bill saved yet."); GoNewRow(); return; }
            PrintBill(id);
        }
        catch (Exception ex) { Ui.Error(this, ex.Message); }
        GoNewRow();
    }

    void PrintBill(long id)
    {
        string billNo = "";
        try
        {
            using var con = Db.Connect();
            var d = Sales.Load(con, id);
            billNo = d.BillNo;
            bool dup = Sales.LogPrint(con, id);
            ReceiptPrinter.Print(_cfg, d, dup);
            _status.ForeColor = Ui.Good;
            _status.Text = $"Printed bill {d.BillNo}{(dup ? "  (DUPLICATE COPY)" : "")}   Rs {Ui.Rs(d.Total)}" +
                           (_justSaved is { change: > 0 } js && js.billNo == d.BillNo ? $"      GIVE CHANGE  Rs {Ui.Rs(js.change)}" : "");
        }
        catch (Exception ex) { Ui.Error(this, $"Bill {billNo} could not be printed:\n{ex.Message}\n\nCheck the printer and press F7 (or F2 for an older bill)."); }
    }

    void ViewBill(long id)
    {
        _lastBills.ClearSelection();
        try
        {
            using var con = Db.Connect();
            var d = Sales.Load(con, id);
            using var v = new ReceiptView(ReceiptPrinter.Preview(_cfg, d, false), "Bill " + d.BillNo, () => PrintBill(id));
            v.ShowDialog(this);
        }
        catch (Exception ex) { Ui.Error(this, ex.Message); }
        GoNewRow();
    }

    void NewBill(bool ask)
    {
        if (_grid.IsCurrentCellInEditMode) _grid.CancelEdit();
        if (ask && (Bill.Lines.Count > 0 || S.Editing != null) &&
            MessageBox.Show(this, S.Editing != null ? $"Stop editing bill {S.Editing.BillNo}? Changes are NOT saved." : $"Clear BILL {_slot + 1}? Nothing is saved.\n(Enter = Yes)",
                            "Clear bill", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1) != DialogResult.Yes) { GoNewRow(); return; }
        _slots[_slot] = new Slot();
        RefreshAll();
        GoNewRow();
    }

    void ShowBills()
    {
        if (_grid.IsCurrentCellInEditMode) _grid.CancelEdit();
        // a side window: billing goes on while it is open; F4 Edit closes it and puts the bill here
        Ui.ShowFree("bills", new BillsForm(), x =>
        {
            RefreshLastBills();
            if (((BillsForm)x).Edit is not { } e) return;
            if (!S.IsEmpty && MessageBox.Show(this, $"BILL {_slot + 1} on screen will be cleared. Continue?", "Edit bill", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            _slots[_slot] = new Slot { Bill = e.ToDraft(), Editing = e, RateOk = true };    // the owner PIN was given to edit
            foreach (var l in Bill.Lines) l.Code = "";
            Activate();
            RefreshAll();
            GoNewRow();
            Hint($"Editing bill {e.BillNo}: change the lines, then Space to save it again (Esc = stop editing).", Ui.Warn);
        });
    }

    /// <summary>F10: purchase entry in its own window; billing goes on (the Stock column reads live stock).</summary>
    void ShowPurchase()
    {
        if (_grid.IsCurrentCellInEditMode) _grid.CancelEdit();
        Ui.ShowFree("purchase", new PurchaseForm(), _ => { RefreshAll(); });
    }

    /// <summary>F11: credit customers, their bills and payments, in a window of its own.</summary>
    void ShowCredit()
    {
        if (_grid.IsCurrentCellInEditMode) _grid.CancelEdit();
        Ui.ShowFree("credit", new CreditForm());
    }

    /// <summary>F5: items, barcodes, prices and stock corrections, in a window of its own.</summary>
    void ShowItems()
    {
        if (_grid.IsCurrentCellInEditMode) _grid.CancelEdit();
        Ui.ShowFree("items", new ItemsForm(), _ => RefreshAll());
    }

    /// <summary>F12: shop details, printer, stock rules, owner PIN (the PIN opens it).</summary>
    void ShowSettings()
    {
        if (_grid.IsCurrentCellInEditMode) _grid.CancelEdit();
        if (!Ui.OwnerPin(this, "Open Settings")) { GoNewRow(); return; }
        using (var f = new SettingsForm { StartPosition = FormStartPosition.CenterParent }) f.ShowDialog(this);
        LoadSettings(); RefreshAll(); GoNewRow();
    }

    /// <summary>F3: expenses and the day's drawer, in a window of its own.</summary>
    void ShowExpenses()
    {
        if (_grid.IsCurrentCellInEditMode) _grid.CancelEdit();
        Ui.ShowFree("expenses", new ExpenseForm());
    }

    void ShowKeys()
    {
        MessageBox.Show(this, """
            Code, Enter       barcode, PLU or scale label; letters = search by name
            3*code            3 of that item
            Qty, Enter        1 is filled in; loose items: 250 = 250 g, 1.5 = 1.5 kg
            scan while in Qty the waiting item is taken as 1 pack (loose: 1 kg) and the scan goes on the next row
            ↑ ↓ to a line     type a new code or qty; → to Rate (owner PIN, never above MRP)
            Del               remove the line (on the empty row: the line above)
            Space / Enter on the empty row   PAY and save
            F1                next of 3 bills (hold one customer, serve another)
            F2                bills: reprint, F4 edit, Del cancel
            F7                print the last bill again
            F9                discount (% and/or Rs)
            F5                items & stock: details, barcodes, price / stock corrections
            F10 / F11         purchase (goods received) / credit bills and payments
            F3                expenses (F1 cash / F2 UPI) and the day's drawer
            F6                speak the item name (headset mic): its matches come up as if typed
            F12               settings (owner PIN)
            Esc               close the list / drop what is typed / clear the bill
            Payment: ↑↓ or F1 cash, F2 UPI, F5 card, F3 credit, F4 customer, Enter = save
            """, "Keys");
        GoNewRow();
    }

    // ------------------------------------------------------------------ showing the bill

    void Hint(string text, Color? color = null) { _hint.Text = text; _hint.ForeColor = color ?? Ui.Ink; }
    void Bad(string text) { System.Media.SystemSounds.Beep.Play(); Hint(text, Ui.Bad); }
    void HintForLine(BillLine l) =>
        Hint($"{l.Name}   MRP {Ui.Rs(l.Mrp)}   Rs {Ui.Rs(l.Price)}{(l.SoldByWeight ? " / kg  -  type the weight" : "")}");

    void Render()
    {
        _rendering = true;
        try
        {
            if (_grid.IsCurrentCellInEditMode) _grid.CancelEdit();
            var stock = StockOf(Bill.Lines.Select(l => l.ItemId).Concat(S.Pending is { } p ? [p.ItemId] : []).Distinct());
            _grid.Rows.Clear();
            int n = 0;
            foreach (var l in Bill.Lines)
            {
                n++;
                int r = _grid.Rows.Add(n, l.Code, l.Name, Qty.Text(l.Qty, l.SoldByWeight), l.UnitText, Ui.Rs(l.Mrp), Ui.Rs(l.Price), Ui.Rs(l.Amount), "");
                if (l.Price < l.Mrp) _grid.Rows[r].Cells[CRate].Style.ForeColor = Ui.Good;      // below MRP: the customer saves
                ShowStock(_grid.Rows[r], l, stock);
            }
            // the new row, always last
            var pl = S.Pending;
            int nr = _grid.Rows.Add("+", pl?.Code ?? "", pl?.Name ?? "", "", pl?.UnitText ?? "", pl == null ? "" : Ui.Rs(pl.Mrp), pl == null ? "" : Ui.Rs(pl.Price), "", "");
            var row = _grid.Rows[nr];
            row.DefaultCellStyle.BackColor = Color.FromArgb(255, 250, 225);
            row.DefaultCellStyle.SelectionBackColor = Color.FromArgb(255, 238, 170);
            row.Cells[CRate].ReadOnly = true;
            row.Cells[CNo].Style.ForeColor = Ui.Muted;
            if (pl != null) ShowStock(row, pl, stock);
        }
        finally { _rendering = false; }
    }

    /// <summary>Stock column: the item's book stock now (red when none, orange when this bill takes more than there is).</summary>
    void ShowStock(DataGridViewRow row, BillLine l, Dictionary<long, double> stock)
    {
        if (!stock.TryGetValue(l.ItemId, out var have)) return;
        var cell = row.Cells[CStock];
        cell.Value = have.ToString("0.###");
        var onBill = Bill.Lines.Where(x => x.ItemId == l.ItemId).Sum(x => x.StockQty);
        cell.Style.ForeColor = have <= 0 ? Ui.Bad : onBill > have + 1e-9 ? Ui.Warn : Ui.Muted;
    }

    static Dictionary<long, double> StockOf(IEnumerable<long> ids)
    {
        var d = new Dictionary<long, double>();
        var list = ids.ToList();
        if (list.Count == 0) return d;
        try
        {
            using var con = Db.Connect();
            foreach (var r in Db.Rows(con, $"SELECT item_id, SUM(qty) q FROM batches WHERE active=1 AND item_id IN ({string.Join(",", list)}) GROUP BY item_id"))
                d[Convert.ToInt64(r["item_id"])] = Convert.ToDouble(r["q"]);
        }
        catch { }
        return d;
    }

    void RefreshAll()
    {
        _mode.Text = S.Editing != null ? $"EDITING BILL {S.Editing.BillNo}" : "";
        _clock.Text = DateTime.Now.ToString("dd-MM-yyyy  hh:mm:ss tt");
        Render();
        var b = Bill;
        _count.Text = b.Lines.Count == 0 ? "No items yet" : $"{b.Lines.Count} item{(b.Lines.Count == 1 ? "" : "s")}";
        _gross.Text = Ui.Rs(b.Gross);
        _disc.Text = b.Discount > 0 ? "- " + Ui.Rs(b.Discount) : "0.00";
        _disc.ForeColor = b.Discount > 0 ? Ui.Bad : Ui.Ink;
        _round.Text = (b.RoundOff >= 0 ? "+ " : "- ") + Ui.Rs(Math.Abs(b.RoundOff));
        _saved.Text = b.Lines.Count > 0 && b.Savings > 0.004 ? $"Customer saves Rs {Ui.Rs(b.Savings)} on MRP" : "";
        Ui.FitText(_net, "Rs " + Ui.Rs(b.Payable), 40);
        // the last saved bill stays on show until the next bill is started on that tab
        if (_justSaved is { } js && js.slot == _slot && !S.IsEmpty) _justSaved = null;
        if (_justSaved is { } last && last.slot == _slot)
        {
            _netCaption.Text = $"LAST BILL  {last.billNo}"; _netCaption.ForeColor = Ui.Good;
            Ui.FitText(_net, "Rs " + Ui.Rs(last.net), 40); _net.ForeColor = Ui.Good;
            _count.Text = last.change > 0 ? $"GIVE CHANGE  Rs {Ui.Rs(last.change)}" : "Saved.  Scan the next bill.";
            _count.ForeColor = last.change > 0 ? Ui.Bad : Ui.Muted; _count.Font = Ui.F(last.change > 0 ? 14 : 12, last.change > 0 ? FontStyle.Bold : FontStyle.Regular);
        }
        else
        {
            _netCaption.Text = "BILL AMOUNT"; _netCaption.ForeColor = Ui.Muted; _net.ForeColor = Ui.BrandDark;
            _count.ForeColor = Ui.Muted; _count.Font = Ui.F(12);
        }
        for (int i = 0; i < _tabs.Length; i++)
        {
            var s = _slots[i]; var t = _tabs[i];
            t.Text = $"BILL {i + 1}" + (s.Editing != null ? "  EDIT" : "") + (s.Bill.Lines.Count > 0 ? $"    Rs {Ui.Rs(s.Bill.Payable)}" : "");
            t.BackColor = i == _slot ? Ui.BrandDark : s.IsEmpty ? Color.FromArgb(222, 228, 232) : Color.FromArgb(255, 226, 140);
            t.ForeColor = i == _slot ? Color.White : Ui.Ink;
        }
        if (_hint.ForeColor != Ui.Bad && _hint.ForeColor != Ui.Warn) Hint("");
    }

    void RefreshLastBills()
    {
        try
        {
            using var con = Db.Connect();
            _lastRows = Sales.List(con, DateTime.Today.ToString("yyyy-MM-dd")).Take(6).ToList();
        }
        catch { _lastRows = new(); }
        _lastBills.Rows.Clear();
        foreach (var b in _lastRows)
        {
            var time = DateTime.TryParse(b.Ts, out var t) ? t.ToString("hh:mm tt") : b.Ts;
            int r = _lastBills.Rows.Add(b.BillNo, time, Ui.Rs(b.Total), b.Cancelled ? "CANCELLED" : b.Mode);
            if (b.Cancelled) _lastBills.Rows[r].DefaultCellStyle.ForeColor = Ui.Bad;
        }
        _lastBills.ClearSelection();
    }

    // ------------------------------------------------------------------ for the in-memory check only

    /// <summary>null = just Enter, leaving what is in the box (the 1 filled in, or 2 from "2*code").</summary>
    internal void TypeAndEnter(string? text)
    {
        if (text == null) { }
        else if (_grid.EditingControl is TextBox tb) { tb.Text = text; tb.SelectionStart = text.Length; }
        else if (_grid.CurrentCell != null) { _grid.BeginEdit(true); if (_grid.EditingControl is TextBox tb2) tb2.Text = text; }
        OnEnter();
    }
    internal void DiscountForTest() => AskDiscount();
    internal void EscapeForTest() => OnEscape();
    internal void ClearForTest() => NewBill(false);
    internal int LineCount => Bill.Lines.Count;
    internal string Snapshot() =>
        string.Join(" | ", Bill.Lines.Select(l => $"{l.Name}x{l.Qty:0.###}@{l.Price:0.00}")) +
        $" || pending={S.Pending?.Name} cell={_grid.CurrentCell?.RowIndex},{_grid.CurrentCell?.ColumnIndex} edit={_grid.IsCurrentCellInEditMode} net={Bill.Payable:0.00}";
}
