using GroceryPOS.Core;

namespace GroceryPOS.App;

/// <summary>
/// Purchase entry (goods received), modelled on vvmbill's PurchaseForm and the billing grid, with the grocery GRN fields.
///   Supplier, invoice no, date at the top. Then scan / type a code (letters = item search) > Enter:
///   a known item comes with its last MRP, selling price and cost, the cursor in Qty > Enter > Cost > Enter > next code.
///   A new item (no price yet): MRP > Sell > Cost > Qty. ←/→ reach every box: Value (the bill amount: cost is worked back),
///   Expiry (03/27 = end of March 2027) and Batch.  Unknown barcode = New item box.
///   Selling price never above MRP. Same item scanned again adds to its qty.  F8 = save (Credit / Cash / UPI), F2 = past purchases.
/// </summary>
sealed class PurchaseForm : Form
{
    const int CNo = 0, CCode = 1, CItem = 2, CQty = 3, CMrp = 4, CSell = 5, CCost = 6, CValue = 7, CExp = 8, CBatch = 9, CStock = 10;
    static readonly int[] Editable = [CCode, CQty, CMrp, CSell, CCost, CValue, CExp, CBatch];

    readonly List<PurchaseLine> _lines = new();
    readonly HashSet<PurchaseLine> _fresh = new();       // items with no price before: MRP > Sell > Cost > Qty
    readonly ComboBox _supplier = new() { DropDownStyle = ComboBoxStyle.DropDown, Font = Ui.F(12), Width = 300, AutoCompleteMode = AutoCompleteMode.SuggestAppend, AutoCompleteSource = AutoCompleteSource.ListItems };
    readonly TextBox _invoice = Ui.Box(12, 150);
    readonly DateTimePicker _date = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "dd-MM-yyyy", Font = Ui.F(12), Width = 140 };
    readonly TextBox _note = Ui.Box(12, 220);
    readonly EntryGrid _grid = new();
    readonly ListBox _finder = new() { Font = new Font("Consolas", 13f), Visible = false, Width = 640, Height = 280, IntegralHeight = false, BorderStyle = BorderStyle.FixedSingle };
    readonly Label _hint = Ui.Label("", 11, FontStyle.Regular, Ui.Ink);
    readonly Label _total = Ui.Label("", 16, FontStyle.Bold, Ui.BrandDark);
    readonly Label _margin = Ui.Label("", 10, FontStyle.Regular, Ui.Muted);
    readonly HashSet<Control> _hooked = new();
    int _alertDays = 30;
    bool _rendering;

    public PurchaseForm()
    {
        Text = "Purchase - goods received"; Size = new Size(1320, 780); MinimumSize = new Size(1100, 600); BackColor = Color.White; KeyPreview = true; Font = Ui.F(11);

        var head = new Panel { Dock = DockStyle.Top, Height = 88, BackColor = Ui.Paper };
        var title = Ui.Label("PURCHASE  (goods received - adds to stock)", 13, FontStyle.Bold, Ui.BrandDark); title.Location = new Point(12, 8);
        int x = 12;
        void Field(string label, Control box)
        {
            var l = Ui.Label(label, 10, FontStyle.Bold, Ui.Muted); l.Location = new Point(x, 40);
            box.Location = new Point(x, 56 - 4);
            l.Top = 36; box.Top = 54;
            head.Controls.AddRange([l, box]);
            x += box.Width + 16;
        }
        Field("Supplier", _supplier);
        Field("Supplier invoice no", _invoice);
        Field("Date", _date);
        Field("Note", _note);
        var keys = Ui.Label("F8 save    F2 past purchases    F4 new item    Del remove line    Esc close", 10, FontStyle.Regular, Ui.Muted);
        keys.Location = new Point(460, 12);
        head.Controls.AddRange([title, keys]);

        _grid.Dock = DockStyle.Fill; _grid.AllowUserToAddRows = false; _grid.AllowUserToDeleteRows = false; _grid.AllowUserToResizeRows = false;
        _grid.RowHeadersVisible = false; _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect; _grid.MultiSelect = false;
        _grid.BackgroundColor = Color.White; _grid.BorderStyle = BorderStyle.None; _grid.EditMode = DataGridViewEditMode.EditOnKeystroke;
        _grid.Font = Ui.F(13); _grid.RowTemplate.Height = 34; _grid.ColumnHeadersHeight = 34;
        _grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing; _grid.EnableHeadersVisualStyles = false;
        _grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle { BackColor = Ui.BrandDark, ForeColor = Color.White, Font = Ui.F(10, FontStyle.Bold), SelectionBackColor = Ui.BrandDark };
        _grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(204, 236, 240); _grid.DefaultCellStyle.SelectionForeColor = Ui.Ink;
        _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        void Col(string name, int w, bool right, bool ro)
        {
            var c = new DataGridViewTextBoxColumn { HeaderText = name, FillWeight = w, SortMode = DataGridViewColumnSortMode.NotSortable, ReadOnly = ro };
            if (right) c.DefaultCellStyle.Alignment = c.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
            _grid.Columns.Add(c);
        }
        Col("#", 4, false, true); Col("Code", 15, false, false); Col("Item", 30, false, true); Col("Qty", 9, true, false);
        Col("MRP", 9, true, false); Col("Sell", 9, true, false); Col("Cost / unit", 10, true, false); Col("Value", 10, true, false);
        Col("Expiry", 11, false, false); Col("Batch", 9, false, false); Col("Stock now", 8, true, true);
        _grid.Columns[CCode].DefaultCellStyle.Font = Ui.F(11, FontStyle.Bold);
        _grid.Columns[CStock].DefaultCellStyle.ForeColor = Ui.Muted; _grid.Columns[CStock].DefaultCellStyle.Font = Ui.F(11);

        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 70, BackColor = Ui.Paper };
        var save = Ui.Button("SAVE PURCHASE  (F8)", Ui.Good, 240, 46); save.Location = new Point(12, 12); save.Click += (_, _) => Save();
        var past = Ui.Button("F2  Past purchases", Ui.BrandDark, 200, 46); past.Location = new Point(262, 12); past.Click += (_, _) => ShowPast();
        _hint.AutoSize = false; _hint.Location = new Point(476, 8); _hint.Size = new Size(460, 56); _hint.TextAlign = ContentAlignment.MiddleLeft;
        _total.AutoSize = false; _total.Size = new Size(360, 32); _total.TextAlign = ContentAlignment.MiddleRight; _total.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        _margin.AutoSize = false; _margin.Size = new Size(360, 20); _margin.TextAlign = ContentAlignment.MiddleRight; _margin.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        bottom.Controls.AddRange([save, past, _hint, _total, _margin]);
        bottom.Resize += (_, _) => { _total.Location = new Point(bottom.Width - 376, 6); _margin.Location = new Point(bottom.Width - 376, 40); _hint.Width = Math.Max(200, bottom.Width - 476 - 390); };

        Controls.Add(_grid); Controls.Add(bottom); Controls.Add(head); Controls.Add(_finder);
        _finder.BringToFront();

        _grid.EnterPressed += OnEnter;
        _grid.EscapePressed += OnEscape;
        _grid.DeletePressed += () => BeginInvoke(DeleteCurrent);
        _grid.SidePressed += MoveSideways;
        _grid.EditingControlShowing += HookEditor;
        // a box closed without Enter (arrow, click): it shows the stored value again
        _grid.CellEndEdit += (_, e) =>
        {
            if (_rendering || e.RowIndex < 0 || e.RowIndex >= _grid.Rows.Count) return;
            _grid.Rows[e.RowIndex].Cells[e.ColumnIndex].Value = e.RowIndex < _lines.Count ? CellText(_lines[e.RowIndex], e.ColumnIndex) : "";
        };
        _grid.CellFormatting += (_, e) =>
        {
            if (_grid.CurrentCell is { } cc && e.RowIndex == cc.RowIndex && e.ColumnIndex == cc.ColumnIndex && e.CellStyle is { } st)
            { st.BackColor = st.SelectionBackColor = Color.FromArgb(255, 196, 60); st.SelectionForeColor = Ui.Ink; }
        };
        _grid.CurrentCellChanged += (_, _) => _grid.Invalidate();
        _grid.MouseDown += (_, e) => { if (_grid.HitTest(e.X, e.Y).Type == DataGridViewHitTestType.None) BeginInvoke(GoNewRow); };
        _finder.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; PickFromFinder(); }
            else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; _finder.Visible = false; GoNewRow(); }
            else if (e.KeyCode == Keys.Up && _finder.SelectedIndex <= 0) { e.SuppressKeyPress = true; _grid.Focus(); _grid.BeginEdit(false); }
        };
        _finder.DoubleClick += (_, _) => PickFromFinder();
        // Enter in the top boxes moves on; from the note (or date) into the grid
        Control[] top = [_supplier, _invoice, _date, _note];
        foreach (var c in top)
            c.KeyDown += (_, e) =>
            {
                if (e.KeyCode != Keys.Enter || (c == _supplier && _supplier.DroppedDown)) return;
                e.SuppressKeyPress = true;
                int i = Array.IndexOf(top, c);
                if (i < top.Length - 1 && c != _date) top[i + 1].Focus(); else GoNewRow();
            };
        Shown += (_, _) => Start();
    }

    void Start()
    {
        try
        {
            using var con = Db.Connect();
            foreach (var s in Purchases.Suppliers(con)) _supplier.Items.Add(s.Name);
            _alertDays = int.TryParse(Db.Settings(con).GetValueOrDefault("expiry_alert_days", "30"), out var d) ? d : 30;
        }
        catch (Exception ex) { Ui.Error(this, ex.Message); }
        Render();
        _supplier.Focus();
    }

    // ------------------------------------------------------------------ keys

    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        switch (key)
        {
            case Keys.F8: case Keys.Control | Keys.S: Save(); return true;
            case Keys.F2: ShowPast(); return true;
            case Keys.F4: NewItem(null, CodeTyped()); return true;
            case Keys.Escape when !_grid.ContainsFocus && !_finder.Focused: AskClose(); return true;
        }
        if (key is Keys.Left or Keys.Right && !_finder.Visible && _grid.IsCurrentCellInEditMode && _grid.EditingControl is TextBox etb
            && etb.SelectionLength == etb.Text.Length)
        { MoveSideways(key == Keys.Left ? -1 : +1); return true; }
        if (key == Keys.Down && _finder.Visible && !_finder.Focused && _finder.Items.Count > 0)
        { _finder.SelectedIndex = Math.Min(1, _finder.Items.Count - 1); _finder.Focus(); return true; }
        return base.ProcessCmdKey(ref msg, key);
    }

    string? CodeTyped() =>
        _grid.IsCurrentCellInEditMode && _grid.CurrentCell?.ColumnIndex == CCode && _grid.EditingControl?.Text.Trim() is { Length: > 0 } t && !t.All(char.IsAsciiDigit) ? t : null;

    int NewRowIndex => _lines.Count;
    bool IsNewRow(int r) => r == NewRowIndex;

    void OnEnter()
    {
        if (_finder.Visible) { if (_finder.SelectedIndex < 0 && _finder.Items.Count > 0) _finder.SelectedIndex = 0; PickFromFinder(); return; }
        if (_grid.CurrentCell is not { } cell) { GoNewRow(); return; }
        int r = cell.RowIndex, c = cell.ColumnIndex;
        bool editing = _grid.IsCurrentCellInEditMode;
        var text = ((editing ? _grid.EditingControl?.Text : cell.Value?.ToString()) ?? "").Trim();
        _rendering = true; _grid.EndEdit(); _rendering = false;

        if (c == CCode) { CodeEntered(r, text); return; }
        if (IsNewRow(r)) { GoNewRow(); return; }
        if (!FieldEntered(r, c, text)) { BeginEditAt(r, c, text); return; }
        Render();
        // the next box: a known item Qty > Cost; a new item MRP > Sell > Cost > Qty; anything else back to the new row
        int[] seq = _fresh.Contains(_lines[r]) ? [CMrp, CSell, CCost, CQty] : [CQty, CCost];
        int at = Array.IndexOf(seq, c);
        if (at >= 0 && at < seq.Length - 1) BeginEditAt(r, seq[at + 1]);
        else
        {
            if (_lines[r].Qty <= 0) { BeginEditAt(r, CQty); Bad($"{_lines[r].Name}: type the quantity."); return; }
            _fresh.Remove(_lines[r]);
            GoNewRow();
        }
    }

    void OnEscape()
    {
        if (_finder.Visible) { _finder.Visible = false; GoNewRow(); return; }
        bool typing = _grid.IsCurrentCellInEditMode && _grid.EditingControl is { } ec && ec.Text.Trim() != (_grid.CurrentCell?.Value?.ToString() ?? "");
        _grid.CancelEdit();
        if (typing) { Render(); GoNewRow(); return; }
        AskClose();
    }

    void AskClose()
    {
        if (_lines.Count > 0 && MessageBox.Show(this, $"{_lines.Count} item(s) typed are NOT saved. Close anyway?", "Purchase",
                                               MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
        { GoNewRow(); return; }
        Close();
    }

    // ------------------------------------------------------------------ code > item

    void CodeEntered(int r, string text)
    {
        if (text.Length == 0)
        {
            if (!IsNewRow(r)) { Render(); }
            GoNewRow();
            if (IsNewRow(r) && _lines.Count > 0) Hint("Next item - or F8 to save the purchase.");
            return;
        }
        if (!text.All(char.IsAsciiDigit))
        {
            ShowFinder(text, r);
            if (_finder.Items.Count == 1) { _finder.SelectedIndex = 0; PickFromFinder(); }
            else if (_finder.Items.Count > 1) { _finder.SelectedIndex = 0; _finder.Focus(); }
            else
            {
                _finder.Visible = false;
                if (Ask($"No item called \"{text}\".\nMake a new item?")) NewItem(null, text, r);
                else BeginEditAt(r, CCode, text);
            }
            return;
        }
        try
        {
            using var con = Db.Connect();
            var (item, pack, scale) = Scan.Find(con, text);
            Use(r, item, text, scale?.Kg ?? (pack > 1 ? pack : 0));
        }
        catch (PosException ex) when (ex.Code == 404 && text.Length is >= 8 and <= 14)
        {
            if (Ask($"Barcode {text} is not known.\nMake a new item with it?")) NewItem(text, null, r);
            else BeginEditAt(r, CCode, "");
        }
        catch (PosException ex) { Bad(ex.Message); BeginEditAt(r, CCode, ex.Code == 422 ? "" : text); }
        catch (Exception ex) { Ui.Error(this, ex.Message); GoNewRow(); }
    }

    /// <summary>The item goes on row r (the new row adds a line). qty 0 = to be typed; a multipack or scale label fills it. Scanned again: its qty goes up.</summary>
    void Use(int r, ItemInfo item, string code, double qty)
    {
        _finder.Visible = false;
        PurchaseLine line;
        using (var con = Db.Connect()) line = Purchases.LineFor(con, item, code);
        if (IsNewRow(r))
        {
            // the same item already on this purchase (and not a different MRP yet): count it there
            if (_lines.FindLastIndex(l => l.ItemId == item.Id) is var at and >= 0 && !_fresh.Contains(_lines[at]))
            {
                if (!item.SoldByWeight || qty > 0) _lines[at].Qty = Math.Round(_lines[at].Qty + (qty > 0 ? qty : 1), 3);
                Render();
                BeginEditAt(at, CQty);
                Hint($"{item.Name} scanned again: qty now {Qty.Text(_lines[at].Qty, item.SoldByWeight)}. Type over it to change.", Ui.Warn);
                return;
            }
            line.Qty = qty;
            _lines.Add(line);
            if (line.Mrp <= 0) _fresh.Add(line);
            r = _lines.Count - 1;
        }
        else
        {
            line.Qty = _lines[r].Qty;
            _fresh.Remove(_lines[r]);
            _lines[r] = line;
            if (line.Mrp <= 0) _fresh.Add(line);
        }
        Render();
        if (_fresh.Contains(line)) { BeginEditAt(r, CMrp); Hint($"{item.Name}: new item - type MRP, selling price, cost and qty (Enter after each)."); }
        else
        {
            BeginEditAt(r, CQty);
            Hint($"{item.Name}: last MRP {Ui.Rs(line.Mrp)}, sell {Ui.Rs(line.SellPrice)}, cost {Ui.Rs(line.Cost)}. Different MRP on the pack? → to MRP." +
                 (qty > 1 && !item.SoldByWeight ? $"  This barcode is a pack of {qty:0}: qty is in single units." : ""));
        }
    }

    void NewItem(string? barcode, string? name, int? row = null)
    {
        if (_grid.IsCurrentCellInEditMode) _grid.CancelEdit();
        _finder.Visible = false;
        using var f = new NewItemForm(barcode, name);
        if (f.ShowDialog(this) != DialogResult.OK || f.ItemId is not { } id) { GoNewRow(); return; }
        using var con = Db.Connect();
        Use(row ?? NewRowIndex, Scan.Item(con, id), barcode ?? "", 0);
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
        _finder.Location = below.Y + _finder.Height < ClientSize.Height - 70 ? below : above;
        _finder.Visible = true; _finder.BringToFront();
        if (_finder.Items.Count > 0) _finder.SelectedIndex = 0;
        Hint(hits.Count == 0 ? "No item matches - Enter to make a new item (F4)" : $"{hits.Count} match{(hits.Count == 1 ? "" : "es")} - ↓ to choose, Enter to take");
    }

    void PickFromFinder()
    {
        if (_finder.SelectedItem is not ItemInfo item || _grid.CurrentCell == null) return;
        int r = _grid.CurrentCell.RowIndex;
        _grid.CancelEdit();
        _finder.Visible = false;
        _grid.Focus();
        Use(r, item, item.Plu ?? "", 0);
    }

    // ------------------------------------------------------------------ the boxes of a line

    /// <summary>Checks and stores what was typed. False = wrong (the hint says why).</summary>
    bool FieldEntered(int r, int c, string text)
    {
        var l = _lines[r];
        switch (c)
        {
            case CQty:
                if (text.Length == 0) { Bad($"{l.Name}: type the quantity{(l.SoldByWeight ? " in kg" : "")}."); return false; }
                double sum = 0;
                foreach (var part in text.Split('+'))      // "12+12" = 24 (like vvmbill)
                {
                    if (Qty.Parse(part, l.SoldByWeight, gramsRule: false) is not { } q) { Bad(l.SoldByWeight ? "Type kg: 50 = 50 kg, 0.5 = 500 g, 500g = 500 g" : "Type the number of packs (whole numbers, 12+12 adds)."); return false; }
                    sum += q;
                }
                if (sum > 2000 && MessageBox.Show(this, $"{sum:0.###} of {l.Name}? That is a lot - is it right?", "Check quantity",
                                                  MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return false;
                l.Qty = Math.Round(sum, 3);
                return true;
            case CMrp:
                if (Ui.Num(text) is not { } mrp || mrp <= 0) { Bad("Type the MRP printed on the pack."); return false; }
                // sold at MRP before: the selling price follows the new MRP; never above it
                if (l.SellPrice <= 0 || l.SellPrice > mrp || Math.Abs(l.SellPrice - l.Mrp) < 0.001) l.SellPrice = mrp;
                l.Mrp = Money.R2(mrp);
                return true;
            case CSell:
                if (text.Length == 0) { l.SellPrice = l.Mrp; return true; }
                if (Ui.Num(text) is not { } sp || sp <= 0) { Bad("Type the selling price (empty = MRP)."); return false; }
                if (l.Mrp > 0 && sp > l.Mrp + 1e-9) { Bad($"Rs {Ui.Rs(sp)} is above the MRP Rs {Ui.Rs(l.Mrp)} - not allowed."); return false; }
                l.SellPrice = Money.R2(sp);
                return true;
            case CCost:
                if (Ui.Num(text.Length == 0 ? "0" : text) is not { } cost || cost < 0) { Bad("Type the cost of one unit (what we pay)."); return false; }
                l.Cost = Math.Round(cost, 4);
                if (l.BelowCost) Hint($"{l.Name}: selling Rs {Ui.Rs(l.SellPrice)} is BELOW cost Rs {Ui.Rs(l.Cost)}.", Ui.Warn);
                return true;
            case CValue:   // the bill amount wins; the cost per unit is worked back (a printed rate is often rounded)
                if (Ui.Num(text.Length == 0 ? "0" : text) is not { } value || value < 0) { Bad("Type the amount on the supplier's bill for this line."); return false; }
                if (l.Qty <= 0) { Bad("Type the qty first, then the amount."); return false; }
                l.Cost = Math.Round(value / l.Qty, 4);
                return true;
            case CExp:
                if (Purchases.ParseExpiry(text) is not { } exp) { Bad("Expiry: 03/27 = end of March 2027, or 15-03-2027."); return false; }
                l.Expiry = exp.Length == 0 ? null : exp;
                if (l.Expiry != null && DateTime.Parse(l.Expiry) is var d && d < DateTime.Today.AddDays(_alertDays))
                    Hint($"{l.Name} expires {d:dd-MM-yyyy}{(d < DateTime.Today ? " - ALREADY EXPIRED" : " - soon")}.", Ui.Warn);
                return true;
            case CBatch:
                l.BatchNo = text.Length == 0 ? null : text;
                return true;
        }
        return true;
    }

    void HookEditor(object? s, DataGridViewEditingControlShowingEventArgs e)
    {
        if (e.Control is not TextBox tb || !_hooked.Add(tb)) return;
        tb.TextChanged += (_, _) =>
        {
            if (_rendering || _grid.CurrentCell is not { } cell) return;
            if (cell.ColumnIndex == CCode)
            {
                var t = tb.Text.Trim();
                if (t.Length > 0 && !t.All(char.IsAsciiDigit)) ShowFinder(t, cell.RowIndex); else _finder.Visible = false;
            }
        };
        tb.KeyDown += (_, k) =>
        {
            if (k.KeyCode == Keys.Delete && tb.Text.Length == 0) { k.SuppressKeyPress = true; BeginInvoke(DeleteCurrent); }
        };
    }

    void MoveSideways(int dir)
    {
        if (_finder.Visible || _grid.CurrentCell is not { } c) return;
        int r = c.RowIndex;
        if (IsNewRow(r)) return;
        int at = Array.IndexOf(Editable, c.ColumnIndex);
        int to = Math.Clamp((at < 0 ? 0 : at) + dir, 0, Editable.Length - 1);
        if (at == to) return;
        _grid.CancelEdit();
        Render(keepCell: true);
        BeginEditAt(r, Editable[to]);
    }

    void GoNewRow() => BeginEditAt(NewRowIndex, CCode);

    void BeginEditAt(int r, int c, string? initial = null)
    {
        if (r < 0 || r >= _grid.Rows.Count) return;
        if (_grid.IsCurrentCellInEditMode) { _rendering = true; _grid.EndEdit(); _rendering = false; }
        if (!_finder.Focused) _grid.Focus();
        _grid.CurrentCell = _grid.Rows[r].Cells[c];
        if (initial != null) _grid.CurrentCell.Value = initial;
        if (_grid.CurrentCell.ReadOnly) return;
        _grid.BeginEdit(true);
        _grid.EditingControl?.Focus();
        if (IsHandleCreated)
            BeginInvoke(() =>
            {
                if (Form.ActiveForm != this || _finder.Visible || _grid.CurrentCell is not { } cell || cell.RowIndex != r || cell.ColumnIndex != c) return;
                if (!_grid.IsCurrentCellInEditMode) _grid.BeginEdit(true);
                if (_grid.EditingControl is { Focused: false } ec) ec.Focus();
            });
    }

    void DeleteCurrent()
    {
        if (_grid.CurrentCell is not { } cell) return;
        int r = cell.RowIndex;
        if (IsNewRow(r)) { if (_lines.Count == 0) { GoNewRow(); return; } r = _lines.Count - 1; }
        var l = _lines[r];
        _lines.RemoveAt(r); _fresh.Remove(l);
        Hint($"Removed line {r + 1}: {l.Name}", Ui.Warn);
        Render();
        GoNewRow();
    }

    // ------------------------------------------------------------------ save

    void Save()
    {
        if (_grid.IsCurrentCellInEditMode) OnEnter();          // what is in the open box counts
        _finder.Visible = false;
        if (_lines.Count == 0) { Bad("Scan or type the items first."); GoNewRow(); return; }
        for (int i = 0; i < _lines.Count; i++)
        {
            var l = _lines[i];
            if (l.Mrp <= 0) { Bad($"Line {i + 1} {l.Name}: type the MRP."); BeginEditAt(i, CMrp); return; }
            if (l.Qty <= 0) { Bad($"Line {i + 1} {l.Name}: type the quantity."); BeginEditAt(i, CQty); return; }
        }
        var supplier = _supplier.Text.Trim();
        var total = _lines.Sum(l => l.Value);
        var noCost = _lines.Count(l => l.Cost <= 0);
        if (noCost > 0 && MessageBox.Show(this, $"{noCost} item(s) have no cost. Save anyway?", "Purchase", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
        { BeginEditAt(_lines.FindIndex(l => l.Cost <= 0), CCost); return; }
        var options = new[] { "CREDIT  (we owe the supplier)", "CASH  from the drawer", "UPI / GPay" };
        var pick = Picker.Choose(this, "Purchase" + (supplier.Length > 0 ? " from " + supplier : ""), $"{_lines.Count} items, Rs {Ui.Rs(total)}  -  paid by:", options);
        if (pick is not { } p) { GoNewRow(); return; }
        var mode = Purchases.PayModes[p];
        if (mode == "CREDIT" && supplier.Length == 0) { Bad("A credit purchase needs the supplier's name."); _supplier.Focus(); return; }
        try
        {
            using var con = Db.Connect();
            var r = Purchases.Save(con, supplier, _invoice.Text, _date.Value.ToString("yyyy-MM-dd"), _lines, mode, _note.Text);
            var msg = $"Purchase #{r.Id} saved: {(supplier.Length > 0 ? supplier + ", " : "")}{_lines.Count} items, Rs {Ui.Rs(r.Total)}, {mode}." +
                      (mode == "CASH" ? "\nThe cash went OUT of the drawer." : mode == "CREDIT" ? $"\nAdded to what we owe {supplier}." : "");
            if (!_supplier.Items.Contains(supplier) && supplier.Length > 0) _supplier.Items.Add(supplier);
            _lines.Clear(); _fresh.Clear();
            _invoice.Text = ""; _note.Text = ""; _supplier.Text = "";
            Render();
            Hint(msg.Replace("\n", "  "), Ui.Good);
            SavedForTest = r.Id;
            if (!Quiet) MessageBox.Show(this, msg, "Purchase saved");
            _supplier.Focus();
        }
        catch (PosException ex) { Ui.Error(this, ex.Message); GoNewRow(); }
        catch (Exception ex) { Ui.Error(this, "The purchase was NOT saved.\n\n" + ex.Message); GoNewRow(); }
    }

    void ShowPast()
    {
        if (_grid.IsCurrentCellInEditMode) _grid.CancelEdit();
        Ui.ShowFree("purchases", new PurchasesListForm());
    }

    // ------------------------------------------------------------------ showing

    void Hint(string text, Color? color = null) { _hint.Text = text; _hint.ForeColor = color ?? Ui.Ink; }
    void Bad(string text) { System.Media.SystemSounds.Beep.Play(); Hint(text, Ui.Bad); }

    static string CellText(PurchaseLine l, int c) => c switch
    {
        CCode => l.Code,
        CItem => l.Name + (l.SoldByWeight ? "  (kg)" : ""),
        CQty => l.Qty > 0 ? Qty.Text(l.Qty, l.SoldByWeight) : "",
        CMrp => l.Mrp > 0 ? Ui.Rs(l.Mrp) : "",
        CSell => l.SellPrice > 0 ? Ui.Rs(l.SellPrice) : "",
        CCost => l.Cost > 0 ? l.Cost.ToString("0.00##") : "",
        CValue => l.Value > 0 ? Ui.Rs(l.Value) : "",
        CExp => l.Expiry is { } e ? DateTime.Parse(e).ToString("dd-MM-yyyy") : "",
        CBatch => l.BatchNo ?? "",
        _ => "",
    };

    void Render(bool keepCell = false)
    {
        var at = _grid.CurrentCell is { } cc ? (cc.RowIndex, cc.ColumnIndex) : (-1, -1);
        _rendering = true;
        try
        {
            if (_grid.IsCurrentCellInEditMode) _grid.CancelEdit();
            var stock = new Dictionary<long, double>();
            if (_lines.Count > 0)
                try
                {
                    using var con = Db.Connect();
                    foreach (var s in Db.Rows(con, $"SELECT item_id, SUM(qty) q FROM batches WHERE active=1 AND item_id IN ({string.Join(",", _lines.Select(l => l.ItemId).Distinct())}) GROUP BY item_id"))
                        stock[Convert.ToInt64(s["item_id"])] = Convert.ToDouble(s["q"]);
                }
                catch { }
            _grid.Rows.Clear();
            int n = 0;
            foreach (var l in _lines)
            {
                int r = _grid.Rows.Add(++n, CellText(l, CCode), CellText(l, CItem), CellText(l, CQty), CellText(l, CMrp), CellText(l, CSell),
                                       CellText(l, CCost), CellText(l, CValue), CellText(l, CExp), CellText(l, CBatch),
                                       stock.TryGetValue(l.ItemId, out var s) ? s.ToString("0.###") : "0");
                var row = _grid.Rows[r];
                if (l.BelowCost) row.Cells[CSell].Style.ForeColor = Ui.Bad;
                if (l.SellPrice > 0 && l.SellPrice < l.Mrp) row.Cells[CSell].Style.ForeColor = l.BelowCost ? Ui.Bad : Ui.Good;
                if (l.Expiry is { } ex && DateTime.Parse(ex) < DateTime.Today.AddDays(_alertDays)) row.Cells[CExp].Style.ForeColor = Ui.Bad;
                foreach (var c in new[] { CQty, CMrp }) if (row.Cells[c].Value as string == "") row.Cells[c].Style.BackColor = Color.FromArgb(255, 228, 228);   // still to type
            }
            int nr = _grid.Rows.Add("+", "", "", "", "", "", "", "", "", "", "");
            var nrow = _grid.Rows[nr];
            nrow.DefaultCellStyle.BackColor = Color.FromArgb(255, 250, 225);
            nrow.DefaultCellStyle.SelectionBackColor = Color.FromArgb(255, 238, 170);
            foreach (var c in Editable.Where(c => c != CCode)) nrow.Cells[c].ReadOnly = true;
        }
        finally { _rendering = false; }
        var total = _lines.Sum(l => l.Value);
        var sell = _lines.Sum(l => l.Qty * l.SellPrice);
        _total.Text = $"{_lines.Count} item{(_lines.Count == 1 ? "" : "s")}    Rs {Ui.Rs(total)}";
        _margin.Text = _lines.Count == 0 ? "" : $"sells for Rs {Ui.Rs(Money.R2(sell))}" + (total > 0 ? $"   margin {(sell - total) / sell * 100:0.0}%" : "");
        if (keepCell && at.Item1 >= 0 && at.Item1 < _grid.Rows.Count) _grid.CurrentCell = _grid.Rows[at.Item1].Cells[at.Item2];
    }

    // ------------------------------------------------------------------ for the screen check only

    internal static bool Quiet;
    bool Ask(string question) => Quiet || MessageBox.Show(this, question, "Purchase", MessageBoxButtons.YesNo) == DialogResult.Yes;
    internal void GoForTest(int r, int col) => BeginEditAt(r, col);
    internal const int ColSell = CSell, ColValue = CValue, ColExp = CExp, ColMrp = CMrp;
    internal long? SavedForTest;
    internal void TypeAndEnter(string? text)
    {
        if (text != null)
        {
            if (!_grid.IsCurrentCellInEditMode) _grid.BeginEdit(true);
            if (_grid.EditingControl is TextBox tb) { tb.Text = text; tb.SelectionStart = text.Length; }
        }
        OnEnter();
    }
    internal void SideForTest(int dir) => MoveSideways(dir);
    internal void SetHeadForTest(string supplier, string invoice) { _supplier.Text = supplier; _invoice.Text = invoice; GoNewRow(); }
    internal void SaveForTest() => Save();
    internal string Snapshot() =>
        string.Join(" | ", _lines.Select(l => $"{l.Name} q{l.Qty:0.###} mrp{l.Mrp:0.##} sp{l.SellPrice:0.##} c{l.Cost:0.####} e{l.Expiry}")) +
        $" || cell={_grid.CurrentCell?.RowIndex},{_grid.CurrentCell?.ColumnIndex} hint={_hint.Text}";
}
