using GroceryPOS.Core;

namespace GroceryPOS.App;

/// <summary>
/// A new item, from the purchase screen when a barcode or name is not known (the web app's item form, short).
/// A scanned barcode is looked up online (Open Food Facts) to fill the name, brand and pack size; F6 tries again.
/// Enter moves to the next box; Enter on the last one (or F8) saves. Esc = cancel.
/// </summary>
sealed class NewItemForm : Form
{
    readonly TextBox _barcode = Ui.Box(13, 220);
    readonly TextBox _name = Ui.Box(13, 380);
    readonly TextBox _brand = Ui.Box(13, 220);
    readonly TextBox _net = Ui.Box(13, 90);
    readonly ComboBox _unit = new() { DropDownStyle = ComboBoxStyle.DropDownList, Font = Ui.F(13), Width = 80 };
    readonly ComboBox _gst = new() { DropDownStyle = ComboBoxStyle.DropDownList, Font = Ui.F(13), Width = 80 };
    readonly TextBox _hsn = Ui.Box(13, 120);
    readonly CheckBox _loose = new() { Text = "Loose - sold by weight (price per kg)", AutoSize = true, Font = Ui.F(11) };
    readonly TextBox _plu = Ui.Box(13, 90);
    readonly TextBox _pack = Ui.Box(13, 90);
    readonly Label _error = Ui.Label("", 10, FontStyle.Bold, Ui.Bad);
    readonly Label _online = Ui.Label("", 10, FontStyle.Bold, Ui.Muted);
    readonly Button _lookup = Ui.Button("F6  Look up online", Ui.BrandDark, 190, 34);
    readonly CancellationTokenSource _closing = new();
    readonly bool _autoLookup;
    readonly Control[] _order;

    public long? ItemId { get; private set; }

    public NewItemForm(string? barcode, string? name)
    {
        Text = "New item"; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent; ClientSize = new Size(640, 500); BackColor = Color.White; KeyPreview = true;
        try { using var con = Db.Connect(); _autoLookup = Db.Settings(con).GetValueOrDefault("online_lookup", "1") == "1"; } catch { }
        _unit.Items.AddRange(["g", "kg", "ml", "l", "pc"]); _unit.SelectedIndex = 0;
        _gst.Items.AddRange(["0", "5", "12", "18", "28"]); _gst.SelectedIndex = 1;
        _barcode.Text = barcode ?? ""; _name.Text = name ?? ""; _pack.Text = "1";

        int y = 18;
        void Row(string label, params Control[] boxes)
        {
            var l = Ui.Label(label, 11, FontStyle.Bold, Ui.Muted); l.Location = new Point(20, y + 6);
            Controls.Add(l);
            int x = 170;
            foreach (var b in boxes) { b.Location = new Point(x, y); Controls.Add(b); x += b.Width + 10; }
            y += 46;
        }
        Row("Barcode", _barcode, _lookup);
        _online.Location = new Point(170, y - 8); _online.MaximumSize = new Size(450, 0); Controls.Add(_online); y += 22;
        _lookup.Click += (_, _) => _ = LookupAsync();
        Row("Name *", _name);
        Row("Brand", _brand);
        Row("Pack size", _net, _unit);
        Row("GST %", _gst, Ui.Label("   HSN", 11, FontStyle.Bold, Ui.Muted), _hsn);
        Row("", _loose);
        Row("PLU (loose)", _plu, Ui.Label("short code typed at the counter / on scale labels", 9, FontStyle.Regular, Ui.Muted));
        Row("Barcode is a", _pack, Ui.Label("pack of this many (1 = single)", 9, FontStyle.Regular, Ui.Muted));
        _error.Location = new Point(20, y); _error.MaximumSize = new Size(580, 0);
        var ok = Ui.Button("SAVE ITEM  (F8)", Ui.Good, 200, 42); ok.Location = new Point(20, y + 28); ok.Click += (_, _) => Save();
        var cancel = Ui.Button("Cancel  (Esc)", Ui.Muted, 160, 42); cancel.Location = new Point(230, y + 28); cancel.DialogResult = DialogResult.Cancel;
        CancelButton = cancel;
        Controls.AddRange([_error, ok, cancel]);
        _loose.CheckedChanged += (_, _) => { if (_loose.Checked) { _unit.SelectedItem = "kg"; _net.Text = "1"; } };
        _order = [_barcode, _name, _brand, _net, _unit, _gst, _hsn, _loose, _plu, _pack];
        Shown += (_, _) =>
        {
            var first = _name.Text.Length == 0 ? _name : _brand; first.Focus();
            if (_autoLookup && _name.Text.Length == 0 && IsBarcode(_barcode.Text)) Pending = LookupAsync();
        };
        FormClosed += (_, _) => _closing.Cancel();
    }

    static bool IsBarcode(string s) => s.Trim() is { Length: >= 8 and <= 14 } t && t.All(char.IsAsciiDigit);

    /// <summary>The lookup in progress (the screen check waits on it).</summary>
    internal Task? Pending { get; private set; }

    /// <summary>
    /// Asks Open Food Facts about the barcode (only the number is sent) and fills the boxes that are still empty:
    /// name, brand, pack size. What was typed is never overwritten; the result is a suggestion to check against the pack.
    /// </summary>
    async Task LookupAsync()
    {
        if (!IsBarcode(_barcode.Text)) { _online.ForeColor = Ui.Bad; _online.Text = "Scan the full barcode first (8 to 14 digits)."; _barcode.Focus(); return; }
        _lookup.Enabled = false;
        _online.ForeColor = Ui.Muted; _online.Text = $"Looking up {_barcode.Text.Trim()} on {ProductLookup.Source} ...";
        LookupResult r;
        try { r = await ProductLookup.FindAsync(_barcode.Text, _closing.Token); }
        catch (OperationCanceledException) { return; }                       // the box was closed
        catch (Exception ex) { r = new LookupResult(null, "Lookup failed: " + ex.Message); }
        if (IsDisposed) return;
        _lookup.Enabled = true;
        _online.Text = r.Message;
        _online.ForeColor = r.Info != null ? Ui.Good : Ui.Muted;
        if (r.Info is not { } i) return;
        bool filledName = false;
        if (_name.Text.Trim().Length == 0) { _name.Text = i.Name; filledName = true; }
        if (_brand.Text.Trim().Length == 0 && i.Brand != null) _brand.Text = i.Brand;
        if (_net.Text.Trim().Length == 0 && i.NetQty != null && i.Unit != null)
        {
            _net.Text = i.NetQty.Value.ToString("0.###");
            _unit.SelectedItem = i.Unit;
        }
        if (filledName && (ActiveControl == _name || ActiveControl == _brand)) { _name.Focus(); _name.SelectAll(); }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        if (key == Keys.F8) { Save(); return true; }
        if (key == Keys.F6) { _ = LookupAsync(); return true; }
        if (key == Keys.Enter)
        {
            int at = Array.IndexOf(_order, ActiveControl);
            if (at >= 0 && at < _order.Length - 1) { _order[at + 1].Focus(); if (_order[at + 1] is TextBox t) t.SelectAll(); }
            else Save();
            return true;
        }
        return base.ProcessCmdKey(ref msg, key);
    }

    internal void FillForTest(string name, double pack = 1) { _name.Text = name; _pack.Text = pack.ToString(); Save(); }
    internal string SnapshotForTest() => $"{_name.Text} | {_brand.Text} | {_net.Text} {_unit.SelectedItem} | {_online.Text}";

    void Save()
    {
        _error.Text = "";
        if (_name.Text.Trim().Length == 0) { _error.Text = "Type the item name."; _name.Focus(); return; }
        double? net = _net.Text.Trim().Length == 0 ? null : Ui.Num(_net.Text);
        if (_net.Text.Trim().Length > 0 && net is null or <= 0) { _error.Text = "Pack size must be a number."; _net.Focus(); return; }
        if (Ui.Num(_pack.Text) is not { } pack || pack <= 0 || pack != Math.Floor(pack)) { _error.Text = "Pack of: a whole number, 1 or more."; _pack.Focus(); return; }
        try
        {
            using var con = Db.Connect();
            ItemId = Items.Create(con, new Items.NewItem(_name.Text, _brand.Text, net, (string)_unit.SelectedItem!, _hsn.Text,
                                                         double.Parse((string)_gst.SelectedItem!), _plu.Text, _loose.Checked, _barcode.Text, pack));
            DialogResult = DialogResult.OK;
        }
        catch (PosException ex) { _error.Text = ex.Message; }
        catch (Exception ex) { _error.Text = "Not saved: " + ex.Message; }
    }
}
