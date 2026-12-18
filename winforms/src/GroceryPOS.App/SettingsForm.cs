using System.Drawing.Printing;
using GroceryPOS.Core;

namespace GroceryPOS.App;

/// <summary>
/// Settings (F12 in billing, owner PIN to open): the web app's settings page plus the printer.
/// Shop details printed on the bill, printing, stock rules, owner PIN, and a backup copy of pos.db.
/// Enter moves to the next box; F8 / Ctrl+S saves; Esc closes.
/// </summary>
sealed class SettingsForm : Form
{
    readonly TextBox _shop = Ui.Box(12, 360), _address = Ui.Box(12, 360), _phone = Ui.Box(12, 160), _gstin = Ui.Box(12, 200),
                     _upi = Ui.Box(12, 240), _footer = Ui.Box(12, 360), _prefix = Ui.Box(12, 60), _expiry = Ui.Box(12, 60),
                     _pin = Ui.Box(12, 110), _pin2 = Ui.Box(12, 110);
    readonly ComboBox _printer = new() { DropDownStyle = ComboBoxStyle.DropDownList, Font = Ui.F(12), Width = 300 };
    readonly ComboBox _width = new() { DropDownStyle = ComboBoxStyle.DropDownList, Font = Ui.F(12), Width = 90 };
    readonly CheckBox _printOnSave = new() { Text = "Print the bill when it is saved (off = only F7)", AutoSize = true, Font = Ui.F(11) };
    readonly CheckBox _negative = new() { Text = "Allow billing when stock shows zero", AutoSize = true, Font = Ui.F(11) };
    readonly CheckBox _online = new() { Text = "Look up new barcodes online (Open Food Facts; only the barcode number is sent)", AutoSize = true, Font = Ui.F(11) };
    readonly CheckBox _phoneBill = new() { Text = "The VSV Bill phone app can make bills (off = only its Today view)", AutoSize = true, Font = Ui.F(11) };
    readonly Label _phoneState = Ui.Label("", 10, FontStyle.Bold, Ui.BrandDark);
    readonly TextBox _gkey = Ui.Box(12, 300);
    readonly Label _msg = Ui.Label("", 11, FontStyle.Bold, Ui.Muted);
    readonly List<Control> _order = new();
    const string DefaultPrinter = "(Windows default printer)";

    public bool Saved { get; private set; }

    public SettingsForm()
    {
        Text = "Settings"; ClientSize = new Size(930, 700); FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false;
        BackColor = Color.White; KeyPreview = true; Font = Ui.F(11);
        _pin.UseSystemPasswordChar = _pin2.UseSystemPasswordChar = _gkey.UseSystemPasswordChar = true;
        _width.Items.AddRange(["80", "58"]);
        _printer.Items.Add(DefaultPrinter);
        try { foreach (string p in PrinterSettings.InstalledPrinters) _printer.Items.Add(p); } catch { }

        int y = 12;
        void Head(string text) { var l = Ui.Label(text, 13, FontStyle.Bold, Ui.BrandDark); l.Location = new Point(16, y); Controls.Add(l); y += 34; }
        void Row(string label, params Control[] cs)
        {
            var l = Ui.Label(label, 10, FontStyle.Bold, Ui.Muted); l.Location = new Point(28, y + 6); Controls.Add(l);
            int x = 250;
            foreach (var c in cs) { c.Location = new Point(x, y); Controls.Add(c); x += c.Width + 10; if (c is TextBox or ComboBox or CheckBox) _order.Add(c); }
            y += 38;
        }
        Head("Shop - printed on every bill");
        Row("Shop name", _shop);
        Row("Address", _address);
        Row("Phone", _phone, Ui.Label("GSTIN", 10, FontStyle.Bold, Ui.Muted), _gstin);
        Row("UPI ID (QR on bills)", _upi, Ui.Label("like shopname@okaxis", 9, FontStyle.Regular, Ui.Muted));
        Row("Bill footer", _footer);
        Row("Bill number prefix", _prefix, Ui.Label("B = bills B000123 ...", 9, FontStyle.Regular, Ui.Muted));
        y += 6;
        Head("Printing");
        var test = Ui.Button("Test print", Ui.BrandDark, 120, 32); test.Click += (_, _) => TestPrint();
        Row("Printer", _printer, test);
        Row("Paper width (mm)", _width);
        Row("", _printOnSave);
        y += 6;
        Head("Stock and owner");
        Row("Warn of expiry, days ahead", _expiry);
        Row("", _negative);
        Row("", _online);
        Row("Google speech key", _gkey, Ui.Label("Tamil + English voice (F6); empty = offline English", 9, FontStyle.Regular, Ui.Muted));
        y += 6;
        Head("Phone app (VSV Bill on the owner's phone, same Wi-Fi or this PC's hotspot)");
        _phoneState.Text = Phone.Status(); _phoneState.MaximumSize = new Size(620, 0); _phoneState.ForeColor = Phone.Running ? Ui.Good : Ui.Bad;
        Row("Phone service", _phoneState);
        Row("", _phoneBill);
        Row("New owner PIN", _pin, Ui.Label("again", 10, FontStyle.Bold, Ui.Muted), _pin2, Ui.Label("empty = keep", 9, FontStyle.Regular, Ui.Muted));

        var save = Ui.Button("SAVE  (F8)", Ui.Good, 170, 44); save.Location = new Point(28, y + 10); save.Click += (_, _) => Save();
        var backup = Ui.Button("Backup copy of the data...", Ui.BrandDark, 250, 44); backup.Location = new Point(210, y + 10); backup.Click += (_, _) => Backup();
        var folder = Ui.Button("Open data folder", Ui.Muted, 170, 44); folder.Location = new Point(472, y + 10);
        folder.Click += (_, _) => { try { System.Diagnostics.Process.Start("explorer.exe", Db.DataDir()); } catch (Exception ex) { Bad(ex.Message); } };
        _msg.Location = new Point(28, y + 64); _msg.MaximumSize = new Size(840, 0);
        var where = Ui.Label("Data: " + Db.DbPath() + "   (a copy is made in backups every day)", 9, FontStyle.Regular, Ui.Muted);
        where.Location = new Point(28, y + 92);
        Controls.AddRange([save, backup, folder, _msg, where]);
        ClientSize = new Size(900, y + 124);
        Shown += (_, _) => { Fill(); _shop.Focus(); _shop.SelectAll(); };
    }

    void Fill()
    {
        Dictionary<string, string> s;
        using (var con = Db.Connect()) s = Db.Settings(con);
        _shop.Text = s["shop_name"]; _address.Text = s["shop_address"]; _phone.Text = s["shop_phone"]; _gstin.Text = s["shop_gstin"];
        _upi.Text = s["upi_id"]; _footer.Text = s["receipt_footer"]; _prefix.Text = s["bill_prefix"]; _expiry.Text = s["expiry_alert_days"];
        var pr = s.GetValueOrDefault("printer_name", "");
        if (pr.Length > 0 && !_printer.Items.Contains(pr)) _printer.Items.Add(pr + "");      // saved but not installed now: still shown
        _printer.SelectedItem = pr.Length == 0 ? DefaultPrinter : pr;
        _width.SelectedItem = s["receipt_width_mm"] == "58" ? "58" : "80";
        _printOnSave.Checked = s.GetValueOrDefault("print_on_save", "1") == "1";
        _negative.Checked = s["allow_negative_stock"] == "1";
        _online.Checked = s.GetValueOrDefault("online_lookup", "1") == "1";
        _gkey.Text = s.GetValueOrDefault("google_speech_key", "");
        _phoneBill.Checked = s.GetValueOrDefault("phone_billing", "1") == "1";
    }

    Dictionary<string, string> Values() => new()
    {
        ["shop_name"] = _shop.Text, ["shop_address"] = _address.Text, ["shop_phone"] = _phone.Text, ["shop_gstin"] = _gstin.Text,
        ["upi_id"] = _upi.Text, ["receipt_footer"] = _footer.Text, ["bill_prefix"] = _prefix.Text, ["expiry_alert_days"] = _expiry.Text,
        ["printer_name"] = (string?)_printer.SelectedItem is { } p && p != DefaultPrinter ? p : "",
        ["receipt_width_mm"] = (string?)_width.SelectedItem ?? "80",
        ["print_on_save"] = _printOnSave.Checked ? "1" : "0", ["allow_negative_stock"] = _negative.Checked ? "1" : "0", ["online_lookup"] = _online.Checked ? "1" : "0", ["phone_billing"] = _phoneBill.Checked ? "1" : "0", ["google_speech_key"] = _gkey.Text, ["owner_pin"] = _pin.Text,
    };

    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        switch (key)
        {
            case Keys.Escape: Close(); return true;
            case Keys.F8: case Keys.Control | Keys.S: Save(); return true;
            case Keys.Enter:
                int at = _order.IndexOf(ActiveControl!);
                if (at >= 0 && at < _order.Count - 1) { _order[at + 1].Focus(); if (_order[at + 1] is TextBox t) t.SelectAll(); }
                else Save();
                return true;
        }
        return base.ProcessCmdKey(ref msg, key);
    }

    void Save()
    {
        if (_pin.Text != _pin2.Text) { Bad("The two new PINs are not the same."); _pin.Focus(); _pin.SelectAll(); return; }
        try
        {
            int n;
            using (var con = Db.Connect()) n = ShopSettings.Save(con, Values());
            _pin.Text = _pin2.Text = "";
            Saved |= n > 0;
            _msg.ForeColor = Ui.Good;
            _msg.Text = n == 0 ? "Nothing changed." : $"Saved {n} setting{(n == 1 ? "" : "s")}. The billing screen uses them from now on.";
        }
        catch (PosException ex) { Bad(ex.Message); }
    }

    void TestPrint()
    {
        try
        {
            using var con = Db.Connect();
            if (Sales.LastSaleId(con) is not { } id) { Bad("No bill saved yet to print as a test."); return; }
            var cfg = Db.Settings(con);
            foreach (var (k, v) in Values()) if (k != "owner_pin") cfg[k] = v.Trim();      // what is on the screen, saved or not
            ReceiptPrinter.Print(cfg, Sales.Load(con, id), duplicate: true);
            _msg.ForeColor = Ui.Good; _msg.Text = "The last bill was sent to the printer (marked DUPLICATE COPY).";
        }
        catch (Exception ex) { Bad("Could not print: " + ex.Message); }
    }

    void Backup()
    {
        using var d = new SaveFileDialog { Title = "Save a backup copy of the shop data", Filter = "Shop data (*.db)|*.db",
                                           FileName = $"grocery-pos-backup-{DateTime.Now:yyyy-MM-dd_HHmm}.db" };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            using (var con = Db.Connect()) ShopSettings.BackupTo(con, d.FileName);
            _msg.ForeColor = Ui.Good; _msg.Text = "Backup saved: " + d.FileName;
        }
        catch (Exception ex) { Bad("Backup NOT saved: " + ex.Message); }
    }

    void Bad(string t) { System.Media.SystemSounds.Beep.Play(); _msg.ForeColor = Ui.Bad; _msg.Text = t; }

    // ------------------------------------------------------------------ for the screen check only
    internal void SetForTest(string shop, string upi, string pin1, string pin2, string width)
    {
        _shop.Text = shop; _upi.Text = upi; _pin.Text = pin1; _pin2.Text = pin2; _width.SelectedItem = width; Save();
    }
    internal string Message => _msg.Text;
}
