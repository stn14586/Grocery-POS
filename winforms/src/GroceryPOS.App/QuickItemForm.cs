using GroceryPOS.Core;

namespace GroceryPOS.App;

/// <summary>
/// The billing counter's New item box: only Name > MRP > Selling price > Purchase price, Enter to the next box,
/// Enter on the last one saves it all (the item with its barcode, and its price). F6 speaks the name (dictation).
/// A scanned barcode is looked up online first to suggest the name. For an item that exists but has no price yet,
/// the name is shown and only the prices are asked. GST 5 %, sold by the piece: change those later in Items (F5).
/// </summary>
sealed class QuickItemForm : Form
{
    readonly TextBox _name = Ui.Box(16, 440);
    readonly TextBox _mrp = Ui.Box(16, 150);
    readonly TextBox _sell = Ui.Box(16, 150);
    readonly TextBox _cost = Ui.Box(16, 150);
    readonly TextBox _bc = Ui.Box(14, 185);      // barcode (optional when a product code is given)
    readonly TextBox _pc = Ui.Box(14, 110);      // product code / PLU (optional)
    readonly Label _msg = Ui.Label("", 11, FontStyle.Bold, Ui.Muted);
    readonly Button _speak = Ui.Button("F6  Speak", Ui.BrandDark, 130, 38);
    readonly TextBox[] _order;
    readonly string? _barcode, _plu;
    readonly ItemInfo? _existing;
    readonly CancellationTokenSource _closing = new();

    /// <summary>The item made (or priced).</summary>
    public long? ItemId { get; private set; }
    internal Task? Pending { get; private set; }

    public QuickItemForm(string? barcode, ItemInfo? existing = null, string? plu = null)
    {
        _barcode = barcode; _existing = existing; _plu = plu;
        Text = existing == null ? "New item" : "Price for " + existing.Name;
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent; ClientSize = new Size(680, 400); BackColor = Color.White; KeyPreview = true;

        var head = Ui.Label(existing == null ? (plu != null ? $"New product   code {plu}" : $"New product   {barcode}") : $"{existing.Name}   - no price yet", 13, FontStyle.Bold, Ui.BrandDark);
        head.Location = new Point(24, 16); head.MaximumSize = new Size(640, 0);
        Controls.Add(head);
        int y = 62;
        void Row(string label, Control box, Control? extra = null)
        {
            var l = Ui.Label(label, 12, FontStyle.Bold, Ui.Muted); l.Location = new Point(24, y + 8); Controls.Add(l);
            box.Location = new Point(220, y); Controls.Add(box);
            if (extra != null) { extra.Location = new Point(box.Right + 12, y + 2); Controls.Add(extra); }
            y += 56;
        }
        if (existing == null)
        {
            _name.Width = 300; Row("Name", _name, null);
            _bc.Text = barcode ?? ""; _pc.Text = plu ?? "";
            if (barcode != null) _bc.ReadOnly = true;      // what was scanned / typed in billing stays
            if (plu != null) _pc.ReadOnly = true;
            var pcl = Ui.Label("Product code", 12, FontStyle.Bold, Ui.Muted); pcl.Location = new Point(420, y + 8); Controls.Add(pcl);
            _pc.Location = new Point(556, y); Controls.Add(_pc);
            Row("Barcode", _bc, null);
            var hint = Ui.Label("a product can have a barcode, a product code, or both (Enter = skip)", 9, FontStyle.Regular, Ui.Muted);
            hint.Location = new Point(220, y - 14); Controls.Add(hint); y += 8;
        }
        Row("MRP  Rs", _mrp, Ui.Label("printed on the pack", 9, FontStyle.Regular, Ui.Muted));
        Row("Selling price  Rs", _sell, Ui.Label("Enter = same as MRP", 9, FontStyle.Regular, Ui.Muted));
        Row("Purchase price  Rs", _cost, Ui.Label("what the shop paid (cost); Enter = 0", 9, FontStyle.Regular, Ui.Muted));
        foreach (var t in new[] { _mrp, _sell, _cost }) t.TextAlign = HorizontalAlignment.Right;
        if (existing == null)
        {
            _speak.Location = new Point(_name.Right + 10, 62);
            _speak.Click += (_, _) => Speak();
            Controls.Add(_speak);
        }
        _msg.Location = new Point(24, y); _msg.MaximumSize = new Size(630, 0); Controls.Add(_msg);
        var save = Ui.Button("SAVE  (Enter / F8)", Ui.Good, 220, 44); save.Location = new Point(24, y + 40); save.Click += (_, _) => Save();
        var cancel = Ui.Button("Cancel  (Esc)", Ui.Muted, 160, 44); cancel.Location = new Point(256, y + 40); cancel.DialogResult = DialogResult.Cancel;
        CancelButton = cancel;
        Controls.AddRange([save, cancel]);
        ClientSize = new Size(680, y + 100);
        _order = existing != null ? [_mrp, _sell, _cost]
               : barcode != null ? [_name, _pc, _mrp, _sell, _cost]
               : plu != null ? [_name, _bc, _mrp, _sell, _cost]
               : [_name, _bc, _pc, _mrp, _sell, _cost];

        Shown += (_, _) =>
        {
            _order[0].Focus();
            if (existing == null && _barcode is { Length: >= 8 } && _barcode.All(char.IsAsciiDigit) && LookupOn()) Pending = LookupAsync();
            else if (existing == null) Note("Type the name (F6 = say it, with the Google speech key in Settings).", Ui.Muted);
        };
        FormClosed += (_, _) => { _closing.Cancel(); _mic?.Dispose(); };
    }

    static bool LookupOn()
    {
        try { using var con = Db.Connect(); return Db.Settings(con).GetValueOrDefault("online_lookup", "1") == "1"; } catch { return false; }
    }

    async Task LookupAsync()
    {
        Note($"Looking up {_barcode} on {ProductLookup.Source} ...", Ui.Muted);
        LookupResult r;
        try { r = await ProductLookup.FindAsync(_barcode!, _closing.Token); }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { r = new LookupResult(null, "Lookup failed: " + ex.Message); }
        if (IsDisposed) return;
        if (r.Info is { } i && _name.Text.Trim().Length == 0)
        {
            _name.Text = i.Name;
            if (ActiveControl == _name) _name.SelectAll();
            Note(r.Message, Ui.Good);
        }
        else Note(r.Info == null ? r.Message.Replace("type the details from the pack", "type the name or press F6 and say it") : r.Message, Ui.Muted);
    }

    /// <summary>
    /// F6: Windows voice typing (the same as Win+H) into the Name box. Windows turns the speech into text (online,
    /// much better with brand names than the offline engine) and types it where the cursor is.
    /// </summary>
    void Speak()
    {
        if (_existing != null) return;
        if (_mic?.Recording == true) { _mic.Stop(); return; }
        _name.Focus();
        _name.SelectAll();                       // what is said replaces the box
        string key = "";
        try { using var con = Db.Connect(); key = Db.Settings(con).GetValueOrDefault("google_speech_key", "").Trim(); } catch { }
        if (key.Length > 0) { _ = GoogleSpeakAsync(key); return; }
        Note("Speaking a new name needs the Google speech key in Settings (F12). Type the name for now.", Ui.Warn);
    }

    MicRecorder? _mic;

    /// <summary>F6 with a Google key: the name said in Tamil or English comes back written (Tamil script or English).</summary>
    async Task GoogleSpeakAsync(string key)
    {
        try
        {
            _mic?.Dispose();
            _mic = new MicRecorder();
            var rec = _mic.RecordAsync();
            Note("LISTENING (Google, Tamil / English) - say the product name", Ui.Brand);
            var pcm = await rec;
            if (pcm.Length == 0) { Note("Heard nothing - press F6 and say the name", Ui.Bad); return; }
            Note("Recognising ...", Ui.Muted);
            await HeardFromGoogleAsync(pcm, key);
        }
        catch (Exception ex) { if (!IsDisposed) Note("Voice: " + ex.Message, Ui.Bad); }
    }

    async Task HeardFromGoogleAsync(byte[] pcm, string key)
    {
        var heard = await GoogleSpeech.RecognizeAsync(pcm, key, null, _closing.Token);
        if (IsDisposed) return;
        if (heard.Text == null) { Note(heard.Message, Ui.Bad); return; }
        _name.Text = Tidy(heard.Text);
        _name.Focus(); _name.SelectionStart = _name.Text.Length;
        Note("Heard - correct it if needed, then Enter.", Ui.Good);
    }

    internal Task GoogleFromPcmForTest(byte[] pcm, string key) => HeardFromGoogleAsync(pcm, key);

    /// <summary>A spoken name as a shelf name: spaces tidied, the full stop voice typing adds dropped.</summary>
    internal static string Tidy(string text) => string.Join(' ', text.Split(' ', StringSplitOptions.RemoveEmptyEntries)).TrimEnd('.', ' ');

    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        if (key == Keys.F8) { Save(); return true; }
        if (key == Keys.F6) { Speak(); return true; }
        if (key == Keys.Enter)
        {
            int at = Array.IndexOf(_order, ActiveControl);
            if (at < 0 || at == _order.Length - 1) { Save(); return true; }
            if (!StepOk(_order[at])) return true;
            var next = _order[at + 1];
            if (next == _sell && _sell.Text.Trim().Length == 0) _sell.Text = _mrp.Text.Trim();
            next.Focus(); next.SelectAll();
            return true;
        }
        return base.ProcessCmdKey(ref msg, key);
    }

    /// <summary>Checks the box being left, so a mistake is shown where it is.</summary>
    bool StepOk(TextBox box)
    {
        if (box == _name) _name.Text = Tidy(_name.Text);
        if (box == _name && _name.Text.Trim().Length == 0) { Note("Type the name (or F6 and say it).", Ui.Bad); return false; }
        if (box == _bc && _bc.Text.Trim() is { Length: > 0 } b && !(b.Length is >= 7 and <= 14 && b.All(char.IsAsciiDigit))) { Note("Barcode: 7 to 14 digits (or leave it empty).", Ui.Bad); _bc.SelectAll(); return false; }
        if (box == _pc && _pc.Text.Trim() is { Length: > 0 } p && (p.Length > 10 || p.Any(char.IsWhiteSpace))) { Note("Product code: up to 10 letters / digits, no spaces (or leave it empty).", Ui.Bad); _pc.SelectAll(); return false; }
        if (box == _mrp && Ui.Num(_mrp.Text) is not > 0) { Note("Type the MRP printed on the pack.", Ui.Bad); _mrp.SelectAll(); return false; }
        if (box == _sell && (Ui.Num(_sell.Text) is not { } s || s <= 0)) { Note("Type the selling price.", Ui.Bad); _sell.SelectAll(); return false; }
        if (box == _sell && Ui.Num(_sell.Text) > Ui.Num(_mrp.Text) + 1e-9) { Note("Selling price is above MRP - not allowed.", Ui.Bad); _sell.SelectAll(); return false; }
        Note("", Ui.Muted);
        return true;
    }

    void Save()
    {
        foreach (var b in _order.Take(_order.Length - 1)) if (!StepOk(b)) { b.Focus(); return; }
        if (_sell.Text.Trim().Length == 0) _sell.Text = _mrp.Text.Trim();
        if (!StepOk(_sell)) { _sell.Focus(); return; }
        double mrp = Ui.Num(_mrp.Text)!.Value, sell = Ui.Num(_sell.Text)!.Value;
        double cost = 0;
        if (_cost.Text.Trim().Length > 0)
        {
            if (Ui.Num(_cost.Text) is not { } c || c < 0) { Note("Purchase price: a number (or leave it empty).", Ui.Bad); _cost.Focus(); _cost.SelectAll(); return; }
            cost = c;
        }
        try
        {
            using var con = Db.Connect();
            if (_existing == null) ItemId = Items.CreateAtCounter(con, _name.Text.Trim(), _bc.Text.Trim() is { Length: > 0 } bc ? bc : null, mrp, sell, cost, _pc.Text.Trim() is { Length: > 0 } pc ? pc : null);
            else { Items.FirstPrice(con, _existing.Id, mrp, sell, cost); ItemId = _existing.Id; }
            DialogResult = DialogResult.OK;
        }
        catch (PosException ex) { Note(ex.Message, Ui.Bad); }
        catch (Exception ex) { Note("Not saved: " + ex.Message, Ui.Bad); }
    }

    void Note(string text, Color color) { _msg.ForeColor = color; _msg.Text = text; }

    // ------------------------------------------------------------------ for the screen check only
    internal static string? CodeForTest;
    internal void FillForTest(string? name, string mrp, string sell, string cost)
    {
        if (name != null) _name.Text = name;
        if (CodeForTest != null && !_pc.ReadOnly) _pc.Text = CodeForTest;
        _mrp.Text = mrp; _sell.Text = sell; _cost.Text = cost;
        Save();
    }
    internal string SnapshotForTest() => $"{_name.Text} | {_msg.Text}";
}
