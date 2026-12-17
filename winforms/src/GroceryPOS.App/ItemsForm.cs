using GroceryPOS.Core;

namespace GroceryPOS.App;

/// <summary>
/// Items &amp; stock (F5 in billing): the web app's items page, keyboard first.
/// Top: find (words of the name / brand, or a barcode / PLU), the list with stock, the price billing takes, next expiry.
/// Bottom, for the picked item: its details (F8 saves), its barcodes (add / remove), its batches - MRP, selling price,
/// qty and expiry can be corrected in the grid (never above MRP) and F9 saves them with a reason; every change is logged.
/// Changes need the owner PIN once per window. F4 = new item. Esc closes.
/// </summary>
sealed class ItemsForm : Form
{
    readonly TextBox _search = Ui.Box(13, 280);
    readonly CheckBox _hidden = new() { Text = "Show hidden items", AutoSize = true, Font = Ui.F(10) };
    readonly CheckBox _low = new() { Text = "Only low stock", AutoSize = true, Font = Ui.F(10) };
    readonly Label _count = Ui.Label("", 11, FontStyle.Bold, Ui.BrandDark);
    readonly DataGridView _list = new();

    // details
    readonly Label _title = Ui.Label("", 13, FontStyle.Bold, Ui.BrandDark);
    readonly TextBox _name = Ui.Box(12, 330), _brand = Ui.Box(12, 160), _net = Ui.Box(12, 70), _hsn = Ui.Box(12, 100), _plu = Ui.Box(12, 70), _reorder = Ui.Box(12, 70);
    readonly ComboBox _unit = new() { DropDownStyle = ComboBoxStyle.DropDownList, Font = Ui.F(12), Width = 70 };
    readonly ComboBox _gst = new() { DropDownStyle = ComboBoxStyle.DropDownList, Font = Ui.F(12), Width = 70 };
    readonly CheckBox _loose = new() { Text = "Loose (price per kg)", AutoSize = true, Font = Ui.F(10) };
    readonly CheckBox _active = new() { Text = "Sold (untick to hide from billing)", AutoSize = true, Font = Ui.F(10) };
    // barcodes
    readonly ListBox _codes = new() { Font = new Font("Consolas", 12f), IntegralHeight = false, Width = 230, Height = 150 };
    readonly TextBox _newCode = Ui.Box(12, 150), _newPack = Ui.Box(12, 50);
    // batches
    readonly DataGridView _batches = new();
    readonly Label _msg = Ui.Label("", 10, FontStyle.Bold, Ui.Muted);

    List<ItemRow> _rows = new();
    ItemDetail? _item;
    readonly HashSet<int> _dirty = new();
    bool _pinOk, _loading;

    const int BNo = 0, BMrp = 1, BSell = 2, BCost = 3, BQty = 4, BExp = 5, BLive = 6, BIn = 7;

    public ItemsForm()
    {
        Text = "Items & stock"; Size = new Size(1340, 800); MinimumSize = new Size(1200, 700); BackColor = Color.White; KeyPreview = true; Font = Ui.F(11);
        _unit.Items.AddRange(Items.Units); foreach (var g in Items.GstRates) _gst.Items.Add(g.ToString("0"));

        // ---- top: find + list
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 48, WrapContents = false, Padding = new Padding(8, 8, 0, 0) };
        var find = Ui.Label("Find", 11, FontStyle.Bold, Ui.Muted); find.Margin = new Padding(0, 6, 4, 0);
        var add = Ui.Button("F4  New item", Ui.Brand, 140, 32); add.Click += (_, _) => NewItem();
        _hidden.Margin = new Padding(14, 8, 0, 0); _low.Margin = new Padding(10, 8, 0, 0); add.Margin = new Padding(14, 0, 0, 0); _count.Margin = new Padding(16, 6, 0, 0);
        top.Controls.AddRange([find, _search, _hidden, _low, add, _count]);
        Grid(_list, true, ("Item", 30, false), ("Brand", 11, false), ("Barcodes / PLU", 22, false), ("GST", 5, true), ("Stock", 8, true),
             ("MRP", 7, true), ("Bills at", 7, true), ("Next expiry", 9, false), ("Value (cost)", 9, true));
        _list.Dock = DockStyle.Fill;

        // ---- bottom: the picked item
        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 360, BackColor = Ui.Paper };
        _title.Location = new Point(10, 6); _title.AutoSize = false; _title.Size = new Size(1300, 28); _title.Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right;
        bottom.Controls.Add(_title);

        var det = new Panel { Location = new Point(8, 38), Size = new Size(430, 316) };
        int y = 0;
        void Row(string label, params Control[] cs)
        {
            var l = Ui.Label(label, 10, FontStyle.Bold, Ui.Muted); l.Location = new Point(0, y + 6); det.Controls.Add(l);
            int x = 88;
            foreach (var c in cs) { c.Location = new Point(x, y); det.Controls.Add(c); x += c.Width + 8; }
            y += 36;
        }
        _name.Width = 330;
        Row("Name", _name);
        Row("Brand", _brand, Ui.Label("HSN", 10, FontStyle.Bold, Ui.Muted), _hsn);
        Row("Pack size", _net, _unit, Ui.Label("GST %", 10, FontStyle.Bold, Ui.Muted), _gst);
        Row("PLU", _plu, _loose);
        Row("Reorder at", _reorder, Ui.Label("stock or less = low", 9, FontStyle.Regular, Ui.Muted));
        Row("", _active);
        var saveDet = Ui.Button("F8  Save details", Ui.Good, 180, 38); saveDet.Location = new Point(88, y + 4); saveDet.Click += (_, _) => SaveDetails();
        det.Controls.Add(saveDet);
        bottom.Controls.Add(det);

        var bc = new Panel { Location = new Point(446, 38), Size = new Size(246, 316) };
        var bl = Ui.Label("Barcodes", 10, FontStyle.Bold, Ui.Muted); bl.Location = new Point(0, 2);
        _codes.Location = new Point(0, 24);
        var nl = Ui.Label("Scan to add      pack of", 9, FontStyle.Regular, Ui.Muted); nl.Location = new Point(0, 180);
        _newCode.Location = new Point(0, 200); _newPack.Location = new Point(158, 200); _newPack.Text = "1";
        var addCode = Ui.Button("Add", Ui.BrandDark, 70, 32); addCode.Location = new Point(0, 238); addCode.Click += (_, _) => AddCode();
        var delCode = Ui.Button("Remove picked", Ui.Muted, 150, 32); delCode.Location = new Point(78, 238); delCode.Click += (_, _) => RemoveCode();
        bc.Controls.AddRange([bl, _codes, nl, _newCode, _newPack, addCode, delCode]);
        bottom.Controls.Add(bc);

        var bt = new Panel { Location = new Point(700, 38), Size = new Size(620, 316), Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right };
        var btl = Ui.Label("Batches - type over MRP / Sell / Qty / Expiry / Live, then F9", 10, FontStyle.Bold, Ui.Muted); btl.Location = new Point(0, 2);
        Grid(_batches, false, ("Batch", 11, false), ("MRP", 11, true), ("Sell", 11, true), ("Cost", 10, true), ("Qty", 11, true), ("Expiry", 15, false), ("Live", 7, false), ("Received", 14, false));
        _batches.Location = new Point(0, 24); _batches.Size = new Size(620, 210); _batches.Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right;
        _batches.ReadOnly = false; _batches.EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2;
        foreach (DataGridViewColumn c in _batches.Columns) c.ReadOnly = c.Index is BNo or BCost or BIn;
        var saveB = Ui.Button("F9  Save batch changes", Ui.Good, 230, 38); saveB.Location = new Point(0, 242); saveB.Click += (_, _) => SaveBatches();
        var hist = Ui.Button("Change history", Ui.Muted, 160, 38); hist.Location = new Point(240, 242); hist.Click += (_, _) => ShowHistory();
        _msg.Location = new Point(0, 288); _msg.MaximumSize = new Size(620, 0);
        bt.Controls.AddRange([btl, _batches, saveB, hist, _msg]);
        bottom.Controls.Add(bt);
        bottom.Resize += (_, _) => { bt.Width = Math.Max(500, bottom.Width - 712); _batches.Width = bt.Width; };

        Controls.Add(_list); Controls.Add(bottom); Controls.Add(top);

        _search.TextChanged += (_, _) => LoadList();
        _hidden.CheckedChanged += (_, _) => LoadList();
        _low.CheckedChanged += (_, _) => LoadList();
        _list.SelectionChanged += (_, _) => { if (!_loading) ShowItem(); };
        _batches.CellEndEdit += (_, e) => BatchCellEdited(e.RowIndex, e.ColumnIndex);
        _batches.CellValueChanged += (_, e) => { if (!_loading && e.RowIndex >= 0 && e.ColumnIndex == BLive) MarkDirty(e.RowIndex); };
        _batches.CurrentCellDirtyStateChanged += (_, _) => { if (_batches.CurrentCell?.ColumnIndex == BLive) _batches.CommitEdit(DataGridViewDataErrorContexts.Commit); };
        _newCode.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; AddCode(); } };
        _newPack.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; AddCode(); } };
        _codes.KeyDown += (_, e) => { if (e.KeyCode == Keys.Delete) { e.SuppressKeyPress = true; RemoveCode(); } };
        Shown += (_, _) => { LoadList(); _search.Focus(); };
    }

    static void Grid(DataGridView g, bool readOnly, params (string h, int w, bool right)[] cols)
    {
        g.ReadOnly = readOnly; g.AllowUserToAddRows = false; g.AllowUserToDeleteRows = false; g.RowHeadersVisible = false;
        g.SelectionMode = readOnly ? DataGridViewSelectionMode.FullRowSelect : DataGridViewSelectionMode.CellSelect;
        g.MultiSelect = false; g.Font = Ui.F(11); g.BackgroundColor = Color.White; g.BorderStyle = BorderStyle.None;
        g.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill; g.EnableHeadersVisualStyles = false; g.ColumnHeadersHeight = 30;
        g.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing; g.AllowUserToResizeRows = false; g.RowTemplate.Height = 28;
        g.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle { BackColor = Ui.BrandDark, ForeColor = Color.White, Font = Ui.F(10, FontStyle.Bold), SelectionBackColor = Ui.BrandDark };
        g.DefaultCellStyle.SelectionBackColor = Color.FromArgb(204, 236, 240); g.DefaultCellStyle.SelectionForeColor = Ui.Ink;
        foreach (var (h, w, r) in cols)
        {
            DataGridViewColumn c = h == "Live" ? new DataGridViewCheckBoxColumn() : new DataGridViewTextBoxColumn();
            c.HeaderText = h; c.FillWeight = w; c.SortMode = DataGridViewColumnSortMode.NotSortable;
            if (r) c.DefaultCellStyle.Alignment = c.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
            g.Columns.Add(c);
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        switch (key)
        {
            case Keys.Escape when _batches.IsCurrentCellInEditMode: return base.ProcessCmdKey(ref msg, key);
            case Keys.Escape: AskClose(); return true;
            case Keys.F4: NewItem(); return true;
            case Keys.F8: case Keys.Control | Keys.S: SaveDetails(); return true;
            case Keys.F9: if (_batches.IsCurrentCellInEditMode) _batches.EndEdit(); SaveBatches(); return true;
            case Keys.Down when _search.Focused && _list.Rows.Count > 0: _list.Focus(); return true;
            case Keys.Enter when _search.Focused || _list.Focused:
                if (_item != null) { _name.Focus(); _name.SelectAll(); }
                return true;
        }
        return base.ProcessCmdKey(ref msg, key);
    }

    void AskClose()
    {
        if (_dirty.Count > 0 && !Quiet && MessageBox.Show(this, "Batch changes are NOT saved (F9). Close anyway?", "Items", MessageBoxButtons.YesNo,
                                                          MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        Close();
    }

    bool Pin(string why)
    {
        if (_pinOk) return true;
        _pinOk = Ui.OwnerPin(this, why);
        return _pinOk;
    }

    // ------------------------------------------------------------------ list

    void LoadList(long? select = null)
    {
        var keep = select ?? _item?.Id;
        try { using var con = Db.Connect(); _rows = Items.List(con, _search.Text, _hidden.Checked, _low.Checked); }
        catch (Exception ex) { Ui.Error(this, ex.Message); return; }
        _loading = true;
        _list.Rows.Clear();
        foreach (var r in _rows)
        {
            var codes = r.Codes + (r.Plu != null ? (r.Codes.Length > 0 ? "   " : "") + "PLU " + r.Plu : "");
            int i = _list.Rows.Add(r.Name, r.Brand ?? "", codes, r.GstRate.ToString("0") + "%", r.Stock.ToString("0.###") + (r.SoldByWeight ? " kg" : ""),
                                   r.Mrp > 0 ? Ui.Rs(r.Mrp) : "", r.Price > 0 ? Ui.Rs(r.Price) + (r.PriceCount > 1 ? " +" : "") : "no price",
                                   r.NextExpiry is { } e ? DateTime.Parse(e).ToString("dd-MM-yyyy") : "", Ui.Rs(r.StockValue));
            var row = _list.Rows[i];
            if (!r.Active) row.DefaultCellStyle.ForeColor = Ui.Muted;
            if (r.Low) row.Cells[4].Style.ForeColor = Ui.Bad;
            if (r.Price <= 0) row.Cells[6].Style.ForeColor = Ui.Bad;
            if (r.NextExpiry is { } ne && DateTime.Parse(ne) < DateTime.Today.AddDays(30)) row.Cells[7].Style.ForeColor = Ui.Bad;
        }
        int at = keep is { } k ? _rows.FindIndex(r => r.Id == k) : -1;
        if (at < 0 && _rows.Count > 0) at = 0;
        if (at >= 0) _list.CurrentCell = _list.Rows[at].Cells[0];
        _loading = false;
        _count.Text = $"{_rows.Count} item{(_rows.Count == 1 ? "" : "s")}   stock value Rs {Ui.Rs(_rows.Sum(r => r.StockValue))}" +
                      (_rows.Count(r => r.Low) is var low and > 0 ? $"   {low} low" : "");
        ShowItem();
    }

    ItemRow? Current => _list.CurrentRow is { } r && r.Index < _rows.Count ? _rows[r.Index] : null;

    void ShowItem()
    {
        _dirty.Clear();
        if (Current is not { } row) { _item = null; _title.Text = _rows.Count == 0 ? "No item matches - F4 makes a new one" : ""; ClearDetails(); return; }
        try { using var con = Db.Connect(); _item = Items.Get(con, row.Id); }
        catch (Exception ex) { Ui.Error(this, ex.Message); return; }
        var d = _item;
        _loading = true;
        _title.Text = $"{d.Name}    stock {row.Stock:0.###}{(d.SoldByWeight ? " kg" : "")}" + (row.Price > 0 ? $"    bills at Rs {Ui.Rs(row.Price)}" : "    NO PRICE - add stock in Purchase (F10)");
        _name.Text = d.Name; _brand.Text = d.Brand ?? ""; _net.Text = d.NetQty?.ToString("0.###") ?? ""; _hsn.Text = d.Hsn ?? ""; _plu.Text = d.Plu ?? "";
        _reorder.Text = d.ReorderLevel > 0 ? d.ReorderLevel.ToString("0.###") : "";
        _unit.SelectedItem = Items.Units.Contains(d.Unit) ? d.Unit : "g";
        _gst.SelectedItem = d.GstRate.ToString("0");
        _loose.Checked = d.SoldByWeight; _active.Checked = d.Active;
        _codes.Items.Clear();
        foreach (var c in d.Barcodes) _codes.Items.Add(c.Code + (c.PackQty > 1 ? $"  x{c.PackQty:0}" : ""));
        _batches.Rows.Clear();
        foreach (var b in d.Batches)
        {
            int i = _batches.Rows.Add(b.BatchNo ?? "-", Ui.Rs(b.Mrp), Ui.Rs(b.SellPrice), b.Cost.ToString("0.00##"), b.Qty.ToString("0.###"),
                                      b.Expiry is { } e ? DateTime.Parse(e).ToString("dd-MM-yyyy") : "", b.Active,
                                      DateTime.TryParse(b.ReceivedOn.Replace('T', ' '), out var rd) ? rd.ToString("dd-MM-yyyy") : b.ReceivedOn);
            if (!b.Active) _batches.Rows[i].DefaultCellStyle.ForeColor = Ui.Muted;
        }
        _loading = false;
        _msg.Text = d.Batches.Count == 0 ? "No batches yet - stock comes in through Purchase (F10)." : "";
        _msg.ForeColor = Ui.Muted;
    }

    void ClearDetails()
    {
        foreach (var t in new[] { _name, _brand, _net, _hsn, _plu, _reorder }) t.Text = "";
        _codes.Items.Clear(); _batches.Rows.Clear();
    }

    // ------------------------------------------------------------------ details

    void SaveDetails()
    {
        if (_item is not { } d) { Bad("Pick an item first."); return; }
        double? net = _net.Text.Trim().Length == 0 ? null : Ui.Num(_net.Text);
        if (_net.Text.Trim().Length > 0 && net is null) { Bad("Pack size must be a number."); _net.Focus(); return; }
        var reorder = _reorder.Text.Trim().Length == 0 ? 0 : Ui.Num(_reorder.Text);
        if (reorder is null or < 0) { Bad("Reorder at: a number (0 = no warning)."); _reorder.Focus(); return; }
        if (!_active.Checked && d.Active && !Quiet && MessageBox.Show(this, $"Hide {d.Name} from billing?\nIts stock stays; tick Sold again to bring it back.", "Items",
                                                                     MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        if (!Pin($"Change the details of {d.Name}")) return;
        try
        {
            using var con = Db.Connect();
            Items.Update(con, d.Id, new Items.NewItem(_name.Text, _brand.Text, net, (string)_unit.SelectedItem!, _hsn.Text, double.Parse((string)_gst.SelectedItem!),
                                                      _plu.Text, _loose.Checked, null, ReorderLevel: reorder.Value), _active.Checked);
            Good($"Saved {_name.Text.Trim()}.");
            Changed = true;
            LoadList(d.Id);
        }
        catch (PosException ex) { Bad(ex.Message); }
    }

    void NewItem()
    {
        var typed = _search.Text.Trim();
        bool digits = typed.Length >= 8 && typed.All(char.IsAsciiDigit);
        using var f = new NewItemForm(digits ? typed : null, digits ? null : typed.Length > 0 ? typed : null);
        if (f.ShowDialog(this) != DialogResult.OK || f.ItemId is not { } id) return;
        Changed = true;
        _search.Text = ""; _hidden.Checked = false; _low.Checked = false;
        LoadList(id);
        Good("New item saved. Its price and stock come in through Purchase (F10).");
    }

    // ------------------------------------------------------------------ barcodes

    void AddCode()
    {
        if (_item is not { } d) { Bad("Pick an item first."); return; }
        if (Ui.Num(_newPack.Text) is not { } pack) { Bad("Pack of: a whole number."); return; }
        if (!Pin($"Add a barcode to {d.Name}")) return;
        try
        {
            using var con = Db.Connect();
            Items.AddBarcode(con, d.Id, _newCode.Text, pack);
            Good($"Barcode {_newCode.Text.Trim()} added to {d.Name}.");
            _newCode.Text = ""; _newPack.Text = "1";
            Changed = true;
            LoadList(d.Id);
            _newCode.Focus();
        }
        catch (PosException ex) { Bad(ex.Message); _newCode.Focus(); _newCode.SelectAll(); }
    }

    void RemoveCode()
    {
        if (_item is not { } d || _codes.SelectedIndex < 0) { Bad("Pick the barcode in the list first."); return; }
        var code = d.Barcodes[_codes.SelectedIndex].Code;
        if (!Quiet && MessageBox.Show(this, $"Remove barcode {code} from {d.Name}?\nScanning it will then say unknown code.", "Items",
                                      MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        if (!Pin($"Remove a barcode of {d.Name}")) return;
        using (var con = Db.Connect()) Items.RemoveBarcode(con, d.Id, code);
        Good($"Barcode {code} removed.");
        Changed = true;
        LoadList(d.Id);
    }

    // ------------------------------------------------------------------ batches

    void MarkDirty(int r)
    {
        if (r < 0 || r >= _batches.Rows.Count) return;
        _dirty.Add(r);
        _batches.Rows[r].DefaultCellStyle.BackColor = Color.FromArgb(255, 243, 205);
        _msg.ForeColor = Ui.Warn; _msg.Text = $"{_dirty.Count} batch{(_dirty.Count == 1 ? "" : "es")} changed - F9 saves.";
    }

    void BatchCellEdited(int r, int c)
    {
        if (_loading || _item == null || r < 0 || r >= _item.Batches.Count) return;
        var b = _item.Batches[r];
        var cell = _batches.Rows[r].Cells[c];
        var text = cell.Value?.ToString()?.Trim() ?? "";
        void Put(string shown) { _loading = true; cell.Value = shown; _loading = false; }
        switch (c)
        {
            case BMrp or BSell or BQty:
                if (Ui.Num(text) is not { } v || v < 0 || (c != BQty && v == 0))
                {
                    Bad(c == BQty ? "Qty: a number (0 = none left)." : "Type a price.");
                    Put(c == BMrp ? Ui.Rs(b.Mrp) : c == BSell ? Ui.Rs(b.SellPrice) : b.Qty.ToString("0.###"));
                    return;
                }
                Put(c == BQty ? v.ToString("0.###") : Ui.Rs(v));
                if (c == BMrp && Ui.Num(_batches.Rows[r].Cells[BSell].Value?.ToString() ?? "") is { } sp && sp > v)
                {
                    _loading = true; _batches.Rows[r].Cells[BSell].Value = Ui.Rs(v); _loading = false;
                    _msg.Text = "Selling price brought down to the new MRP.";
                }
                if (c == BSell && Ui.Num(_batches.Rows[r].Cells[BMrp].Value?.ToString() ?? "") is { } m && v > m)
                { Bad($"Rs {Ui.Rs(v)} is above the MRP Rs {Ui.Rs(m)} - not allowed."); Put(Ui.Rs(b.SellPrice)); return; }
                break;
            case BExp:
                if (Purchases.ParseExpiry(text) is not { } exp) { Bad("Expiry: 03/27 = end of March 2027, or 15-03-2027."); Put(b.Expiry is { } e ? DateTime.Parse(e).ToString("dd-MM-yyyy") : ""); return; }
                Put(exp.Length == 0 ? "" : DateTime.Parse(exp).ToString("dd-MM-yyyy"));
                break;
            default: return;
        }
        MarkDirty(r);
    }

    void SaveBatches()
    {
        if (_item is not { } d) { Bad("Pick an item first."); return; }
        if (_dirty.Count == 0) { Bad("Nothing changed in the batches."); return; }
        bool qtyChanged = _dirty.Any(r => Ui.Num(_batches.Rows[r].Cells[BQty].Value?.ToString() ?? "") is { } q && Math.Abs(q - d.Batches[r].Qty) > 1e-9);
        string? note = NoteForTest;
        if (note == null)
        {
            note = Prompt.Ask(this, "Reason", qtyChanged ? "Stock correction - why? (damaged, counted, expired ...)" : "Price change - note (optional):");
            if (note == null) return;
        }
        if (qtyChanged && note.Trim().Length == 0) { Bad("A stock correction needs a reason."); return; }
        if (!Pin($"Change prices / stock of {d.Name}")) return;
        int n = 0;
        try
        {
            using var con = Db.Connect();
            foreach (var r in _dirty.OrderBy(x => x))
            {
                var row = _batches.Rows[r];
                var exp = Purchases.ParseExpiry(row.Cells[BExp].Value?.ToString() ?? "") ?? "";
                n += Items.UpdateBatch(con, d.Batches[r].Id, Ui.Num(row.Cells[BMrp].Value?.ToString() ?? "") ?? 0, Ui.Num(row.Cells[BSell].Value?.ToString() ?? "") ?? 0,
                                       Ui.Num(row.Cells[BQty].Value?.ToString() ?? "") ?? 0, exp.Length == 0 ? null : exp, row.Cells[BLive].Value is true, note);
            }
            Changed = true;
            LoadList(d.Id);
            Good($"Saved {n} change{(n == 1 ? "" : "s")} to {d.Name}.");
        }
        catch (PosException ex) { Bad(ex.Message); }
    }

    void ShowHistory()
    {
        if (_item is not { } d) return;
        List<(string Ts, long BatchId, string Field, string? Old, string? New, string? Note)> list;
        using (var con = Db.Connect()) list = Items.Changes(con, d.Id);
        var text = list.Count == 0 ? "No price or stock changes made here yet."
            : string.Join("\n", list.Take(40).Select(c => $"{c.Ts}   batch {c.BatchId}   {c.Field}: {c.Old ?? "-"} → {c.New ?? "-"}{(c.Note != null ? "   (" + c.Note + ")" : "")}"));
        MessageBox.Show(this, text, "Changes - " + d.Name);
    }

    void Bad(string t) { System.Media.SystemSounds.Beep.Play(); _msg.ForeColor = Ui.Bad; _msg.Text = t; }
    void Good(string t) { _msg.ForeColor = Ui.Good; _msg.Text = t; }

    /// <summary>Something changed: billing reloads what it shows.</summary>
    public bool Changed { get; private set; }

    // ------------------------------------------------------------------ for the screen check only

    internal static bool Quiet;
    internal string? NoteForTest;
    internal void FindForTest(string text) { _search.Text = text; }
    internal void EditBatchForTest(int row, int col, string value) { _batches.Rows[row].Cells[col].Value = value; BatchCellEdited(row, col); }
    internal void SaveBatchesForTest(string note) { NoteForTest = note; SaveBatches(); NoteForTest = null; }
    internal void DetailsForTest(string reorder, string plu) { _reorder.Text = reorder; _plu.Text = plu; SaveDetails(); }
    internal void AddCodeForTest(string code, string pack) { _newCode.Text = code; _newPack.Text = pack; AddCode(); }
    internal const int ColMrp = BMrp, ColSell = BSell, ColQty = BQty, ColExp = BExp;
    internal string Snapshot() => $"{_title.Text} || rows={_rows.Count} batches={_item?.Batches.Count} codes={string.Join(",", _item?.Barcodes.Select(b => b.Code + "x" + b.PackQty) ?? [])} plu={_item?.Plu} reorder={_item?.ReorderLevel} msg={_msg.Text} count={_count.Text}";
}
