using GroceryPOS.Core;
using QRCoder;

namespace GroceryPOS.App;

/// <summary>
/// Payment (vvmbill's PaymentForm): any mix of cash, UPI, card and credit.
/// ↑↓ = CASH / UPI / CARD / CREDIT / SPLIT.  F1 all cash, F2 all UPI (QR with the amount), F5 all card, F3 all credit,
/// F4 customer.  Cash part = bill - UPI - card - credit. The cursor starts in Cash received; Enter saves.
/// </summary>
sealed class PaymentForm : Form
{
    readonly double _net;
    readonly string _billRef, _upiId, _payee;

    readonly TextBox _upi = Ui.Box(20, 180);
    readonly TextBox _card = Ui.Box(20, 180);
    readonly TextBox _credit = Ui.Box(20, 180);
    readonly TextBox _tendered = Ui.Box(20, 180);
    readonly Label _cashPart = Ui.Label("", 20, FontStyle.Bold);
    readonly Label _change = Ui.Label("", 26, FontStyle.Bold, Ui.Good);
    readonly Label _error = Ui.Label("", 11, FontStyle.Bold, Ui.Bad);
    readonly PictureBox _qr = new() { Size = new Size(260, 260), SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.White };
    readonly Label _qrCaption = Ui.Label("", 12, FontStyle.Bold, Ui.BrandDark);
    readonly Panel _customerPanel = new() { Size = new Size(520, 104) };
    readonly TextBox _mobile = Ui.Box(14, 170);
    readonly TextBox _custName = Ui.Box(14, 270);
    readonly Label _custInfo = Ui.Label("", 10, FontStyle.Regular, Ui.Muted);
    readonly ListBox _custList = new() { Font = new Font("Consolas", 12f), IntegralHeight = false, BorderStyle = BorderStyle.FixedSingle, Size = new Size(520, 150) };
    List<Customer> _custHits = new();
    Customer? _customer;
    bool _picking;
    double _lastQrAmount = -1;

    static readonly string[] Modes = ["CASH", "UPI", "CARD", "CREDIT", "SPLIT"];
    const int MCash = 0, MUpi = 1, MCard = 2, MCredit = 3, MSplit = 4;
    readonly Label[] _modeLabels = new Label[Modes.Length];
    int _mode;
    bool _settingMode, _tenderedTyped, _autoTender;

    public Payment Result { get; private set; } = new();

    public PaymentForm(BillDraft bill, Dictionary<string, string> settings, string? editingRef, Payment? before = null)
    {
        _net = bill.Payable;
        _billRef = editingRef ?? "new bill";
        _upiId = settings.GetValueOrDefault("upi_id", "").Trim();
        _payee = settings.GetValueOrDefault("shop_name", "");
        Text = "Payment"; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent; ClientSize = new Size(860, 640); BackColor = Color.White; KeyPreview = true;

        var head = new Panel { Dock = DockStyle.Top, Height = 92, BackColor = Ui.Brand };
        var cap = Ui.Label(editingRef != null ? $"BILL AMOUNT  (editing {editingRef})" : "BILL AMOUNT", 11, FontStyle.Bold, Color.FromArgb(200, 235, 240));
        cap.Location = new Point(24, 12);
        var amt = Ui.Label("", 32, FontStyle.Bold, Color.White); amt.Location = new Point(20, 32);
        amt.AutoSize = false; amt.Size = new Size(352, 54); Ui.FitText(amt, "Rs " + Ui.Rs(_net), 32);
        var paidBy = Ui.Label("PAID BY  (Up / Down)", 9, FontStyle.Bold, Color.FromArgb(200, 235, 240)); paidBy.Location = new Point(400, 8);
        head.Controls.Add(paidBy);
        for (int i = 0; i < Modes.Length; i++)
        {
            var m = new Label { Text = Modes[i], AutoSize = false, Size = new Size(84, 32), Location = new Point(400 + i * 88, 26), TextAlign = ContentAlignment.MiddleCenter,
                                Font = Ui.F(11, FontStyle.Bold), ForeColor = Color.White, BorderStyle = BorderStyle.FixedSingle, Cursor = Cursors.Hand };
            int idx = i; m.Click += (_, _) => SetMode(idx);
            _modeLabels[i] = m; head.Controls.Add(m);
        }
        var keys = Ui.Label("F1 cash  F2 UPI  F5 card  F3 credit  F4 customer  Enter = SAVE", 9, FontStyle.Regular, Color.White);
        keys.Location = new Point(400, 64);
        head.Controls.AddRange([cap, amt, keys]);
        Controls.Add(head);

        int y = 112;
        void Row(string label, Control box, string? note = null)
        {
            var l = Ui.Label(label, 13, FontStyle.Bold, Ui.Muted); l.Location = new Point(24, y + 8);
            box.Location = new Point(250, y);
            Controls.AddRange([l, box]);
            if (note != null) { var n = Ui.Label(note, 9, FontStyle.Regular, Ui.Muted); n.Location = new Point(440, y + 12); Controls.Add(n); }
            y += 56;
        }
        Row("UPI", _upi);
        Row("Card", _card);
        Row("Credit", _credit, "needs a customer");

        _customerPanel.Location = new Point(24, y - 4);
        var lm = Ui.Label("Customer  (optional - needed for credit)  -  type a name or mobile to search", 10, FontStyle.Bold, Ui.Muted); lm.Location = new Point(0, 0);
        var ln = Ui.Label("Name", 10, FontStyle.Bold, Ui.Muted); ln.Location = new Point(0, 20);
        _custName.Location = new Point(0, 40);
        var lmb = Ui.Label("Mobile", 10, FontStyle.Bold, Ui.Muted); lmb.Location = new Point(290, 20);
        _mobile.Location = new Point(290, 40);
        _custInfo.Location = new Point(0, 78);
        _customerPanel.Controls.AddRange([lm, ln, _custName, lmb, _mobile, _custInfo]);
        Controls.Add(_customerPanel);
        Controls.Add(_custList); _custList.Visible = false;
        _custList.MouseClick += (_, _) => PickCustomer();

        int cashTop = y + 108;
        var lcp = Ui.Label("Cash part of bill", 13, FontStyle.Bold, Ui.Muted); lcp.Location = new Point(24, cashTop + 4);
        _cashPart.Location = new Point(250, cashTop);
        var lt = Ui.Label("Cash received", 13, FontStyle.Bold, Ui.Muted); lt.Location = new Point(24, cashTop + 54);
        _tendered.Location = new Point(250, cashTop + 46);
        var lch = Ui.Label("GIVE CHANGE", 13, FontStyle.Bold, Ui.Muted); lch.Location = new Point(24, cashTop + 110);
        _change.Location = new Point(244, cashTop + 98);
        _error.Location = new Point(24, cashTop + 150);
        Controls.AddRange([lcp, _cashPart, lt, _tendered, lch, _change, _error]);

        _qr.Location = new Point(570, 112);
        _qrCaption.AutoSize = false; _qrCaption.Size = new Size(260, 50); _qrCaption.Location = new Point(570, 378); _qrCaption.TextAlign = ContentAlignment.TopCenter;
        Controls.AddRange([_qr, _qrCaption]);

        var save = Ui.Button("SAVE  (Enter)", Ui.Good, 260, 52); save.Location = new Point(570, 520);
        var cancel = Ui.Button("Back  (Esc)", Ui.Muted, 120, 40); cancel.Location = new Point(440, 578);
        save.Click += (_, _) => Finish();
        cancel.Click += (_, _) => DialogResult = DialogResult.Cancel;
        var printNote = Ui.Label("F7 on the bill screen prints the last bill", 9, FontStyle.Regular, Ui.Muted); printNote.Location = new Point(574, 580);
        Controls.AddRange([save, cancel, printNote]);

        // typing a UPI / card / credit part fills Cash received with the cash part, so Enter saves at once;
        // once the cashier types in Cash received it is left alone (until the mode changes)
        foreach (var b in new[] { _upi, _card, _credit }) b.TextChanged += (_, _) => { if (!_tenderedTyped) FollowCashPart(); };
        _tendered.TextChanged += (_, _) => { if (!_autoTender && _tendered.Focused) _tenderedTyped = true; };
        foreach (var b in new[] { _upi, _card, _credit, _tendered }) { b.TextAlign = HorizontalAlignment.Right; b.TextChanged += (_, _) => Recalc(); }
        _upi.Text = _card.Text = _credit.Text = "0";
        _tendered.Text = _net.ToString("0.##");

        _custName.TextChanged += (_, _) => { if (_picking) return; if (_customer != null && _custName.Text.Trim() != _customer.Name) _customer = null; SearchCustomers(_custName); };
        _mobile.TextChanged += (_, _) => { if (_picking) return; if (_customer != null && _mobile.Text.Trim() != (_customer.Mobile ?? "")) _customer = null; SearchCustomers(_mobile); };
        foreach (var b in new[] { _custName, _mobile })
            b.Leave += (_, _) => BeginInvoke(() => { if (!_custList.Focused && !_custName.Focused && !_mobile.Focused) _custList.Visible = false; });

        if (before?.CustomerName != null)       // editing a bill: its customer comes back
        {
            _picking = true;
            _custName.Text = before.CustomerName; _mobile.Text = before.CustomerMobile ?? "";
            _picking = false;
            if (before.CustomerId is { } cid) _customer = new Customer(cid, before.CustomerName, before.CustomerMobile, 0);
        }
        Shown += (_, _) => SetMode(MCash);
        PaintModes();
        Recalc();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        if (_custList.Visible && (_custName.Focused || _mobile.Focused || _custList.Focused))
        {
            switch (key)
            {
                case Keys.Down: if (_custList.SelectedIndex < _custList.Items.Count - 1) _custList.SelectedIndex++; return true;
                case Keys.Up: if (_custList.SelectedIndex > 0) _custList.SelectedIndex--; return true;
                case Keys.Enter: PickCustomer(); return true;
                case Keys.Escape: _custList.Visible = false; return true;
            }
        }
        switch (key)
        {
            case Keys.Up: SetMode((_mode + Modes.Length - 1) % Modes.Length); return true;
            case Keys.Down: SetMode((_mode + 1) % Modes.Length); return true;
            case Keys.F1: SetMode(MCash); return true;
            case Keys.F2: SetMode(MUpi); return true;
            case Keys.F5: SetMode(MCard); return true;
            case Keys.F3: SetMode(MCredit); return true;
            case Keys.F4: _custName.Focus(); _custName.SelectAll(); return true;
            case Keys.Escape: DialogResult = DialogResult.Cancel; return true;
            case Keys.Enter:
                if (_custName.Focused) { _mobile.Focus(); _mobile.SelectAll(); return true; }   // name > Enter > mobile > Enter = save
                if (_mobile.Focused) LookupCustomer();
                Finish(); return true;
        }
        return base.ProcessCmdKey(ref msg, key);
    }

    internal void SaveForTest(int mode, double? tendered) { SetMode(mode); if (tendered is { } t) _tendered.Text = t.ToString("0.##"); Finish(); }

    /// <summary>CASH / UPI / CARD / CREDIT put the whole bill on that mode; SPLIT lets you type the parts.</summary>
    void SetMode(int m)
    {
        _settingMode = true;
        _mode = m;
        _tenderedTyped = false;
        switch (m)
        {
            case MCash: Set(0, 0, 0); _tendered.Focus(); _tendered.SelectAll(); break;
            case MUpi: Set(_net, 0, 0); _tendered.Focus(); break;
            case MCard: Set(0, _net, 0); _tendered.Focus(); break;
            case MCredit: Set(0, 0, _net); _custName.Focus(); _custName.SelectAll(); break;
            default: _upi.Focus(); _upi.SelectAll(); break;
        }
        _settingMode = false;
        PaintModes();
        CustomerInfo();
        Recalc();
    }

    void PaintModes()
    {
        for (int i = 0; i < _modeLabels.Length; i++)
        {
            _modeLabels[i].BackColor = i == _mode ? Color.White : Ui.BrandDark;
            _modeLabels[i].ForeColor = i == _mode ? Ui.BrandDark : Color.White;
        }
    }

    void Set(double upi, double card, double credit)
    {
        _upi.Text = upi.ToString("0.##"); _card.Text = card.ToString("0.##"); _credit.Text = credit.ToString("0.##");
        _tenderedTyped = false; FollowCashPart();
    }

    double CashPart => Money.R2(_net - (Ui.Num(_upi.Text) ?? 0) - (Ui.Num(_card.Text) ?? 0) - (Ui.Num(_credit.Text) ?? 0));

    void FollowCashPart()
    {
        _autoTender = true;
        _tendered.Text = Math.Max(0, CashPart).ToString("0.##");
        _autoTender = false;
    }

    void Recalc()
    {
        // typing a part by hand = SPLIT
        if (!_settingMode && (_upi.Focused || _card.Focused || _credit.Focused) && _mode != MSplit) { _mode = MSplit; PaintModes(); }
        var upi = Ui.Num(_upi.Text); var card = Ui.Num(_card.Text); var credit = Ui.Num(_credit.Text); var tendered = Ui.Num(_tendered.Text);
        var cash = CashPart;
        _cashPart.Text = "Rs " + Ui.Rs(Math.Max(0, cash));
        _change.Text = tendered is { } t && cash > 0 && t >= cash ? "Rs " + Ui.Rs(t - cash) : "-";
        _error.Text = upi == null || card == null || credit == null || tendered == null ? "Type numbers only."
                    : upi < 0 || card < 0 || credit < 0 ? "Amounts cannot be negative."
                    : cash < 0 ? "UPI + card + credit is more than the bill."
                    : cash > 0 && tendered < cash ? $"Cash received is Rs {Ui.Rs(cash - tendered.Value)} short."
                    : "";
        var u = upi ?? 0;
        if (u != _lastQrAmount) { _lastQrAmount = u; DrawQr(u); }
    }

    void DrawQr(double amount)
    {
        _qr.Image?.Dispose(); _qr.Image = null;
        if (amount <= 0 || _upiId.Length == 0)
        {
            _qrCaption.Text = amount > 0 ? "UPI id not set\n(Settings > upi_id)" : "UPI QR shows here";
            _qrCaption.ForeColor = Ui.Muted; return;
        }
        _qr.Image = Qr.Picture(Qr.UpiLink(_upiId, _payee, amount, _billRef), 10);
        _qrCaption.Text = $"UPI  Rs {Ui.Rs(amount)}\n{_upiId}";
        _qrCaption.ForeColor = Ui.BrandDark;
    }

    void LookupCustomer()
    {
        var m = _mobile.Text.Trim();
        if (m.Length < 4 || _customer != null) return;
        try
        {
            using var con = Db.Connect();
            if (Sales.FindCustomers(con, m).FirstOrDefault(c => c.Mobile == m) is { } found) Use(found); else ShowNewInfo();
        }
        catch (Exception ex) { _custInfo.Text = "Lookup failed: " + ex.Message; }
    }

    void SearchCustomers(TextBox box)
    {
        var t = box.Text.Trim();
        bool byMobile = box == _mobile;
        if (byMobile ? t.Count(char.IsDigit) < 3 : t.Length < 2) { _custList.Visible = false; ShowNewInfo(); return; }
        try { using var con = Db.Connect(); _custHits = Sales.FindCustomers(con, t); }
        catch (Exception ex) { _custInfo.Text = "Search failed: " + ex.Message; return; }
        if (_custHits.Count == 0) { _custList.Visible = false; ShowNewInfo(); return; }
        _custList.BeginUpdate(); _custList.Items.Clear();
        foreach (var c in _custHits) _custList.Items.Add(c.ToString());
        _custList.EndUpdate();
        _custList.SelectedIndex = 0;
        _custList.Location = new Point(_customerPanel.Left + box.Left, _customerPanel.Top + box.Bottom + 2);
        _custList.Height = Math.Min(_custHits.Count, 6) * _custList.ItemHeight + 6;
        _custList.Visible = true; _custList.BringToFront();
        _custInfo.Text = $"{_custHits.Count} customer{(_custHits.Count == 1 ? "" : "s")} found - ↑↓ and Enter (or click) to pick, Esc = new customer";
        _custInfo.ForeColor = Ui.Muted;
    }

    void PickCustomer()
    {
        if (_custList.SelectedIndex < 0 || _custList.SelectedIndex >= _custHits.Count) return;
        Use(_custHits[_custList.SelectedIndex]);
        _custList.Visible = false;
        _tendered.Focus(); _tendered.SelectAll();
    }

    void Use(Customer c)
    {
        _picking = true;
        _custName.Text = c.Name; _mobile.Text = c.Mobile ?? "";
        _picking = false;
        _customer = c;
        CustomerInfo();
    }

    void CustomerInfo()
    {
        if (_customer is not { } c) { ShowNewInfo(); return; }
        _custInfo.Text = "Existing customer" + (c.Outstanding > 0 ? $" - already owes Rs {Ui.Rs(c.Outstanding)}" : "");
        _custInfo.ForeColor = Ui.Good;
    }

    void ShowNewInfo()
    {
        if (_customer != null) return;
        _custInfo.Text = _custName.Text.Trim().Length > 0 ? "New customer - added to the customer list when the bill is saved" : "";
        _custInfo.ForeColor = Ui.Warn;
    }

    void Finish()
    {
        Recalc();
        if (_error.Text.Length > 0) { System.Media.SystemSounds.Beep.Play(); return; }
        var credit = Ui.Num(_credit.Text)!.Value;
        var name = _custName.Text.Trim();
        if (credit > 0 && name.Length == 0) { _error.Text = "Credit bill: type or pick the customer's name."; _custName.Focus(); return; }
        var cash = CashPart;
        Result = new Payment
        {
            Cash = cash, Upi = Ui.Num(_upi.Text)!.Value, Card = Ui.Num(_card.Text)!.Value, Credit = credit,
            Tendered = cash > 0 ? Ui.Num(_tendered.Text) : null,
            CustomerId = name.Length > 0 ? _customer?.Id : null,
            CustomerName = name.Length > 0 ? name.ToUpperInvariant() : null,
            CustomerMobile = _mobile.Text.Trim().Length > 0 ? _mobile.Text.Trim() : null,
        };
        DialogResult = DialogResult.OK;
    }
}

/// <summary>UPI QR pictures (same link as the web app's receipt).</summary>
static class Qr
{
    public static string UpiLink(string upiId, string payee, double amount, string note) =>
        $"upi://pay?pa={Uri.EscapeDataString(upiId)}&pn={Uri.EscapeDataString(payee)}&am={amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}&cu=INR&tn={Uri.EscapeDataString(note)}";

    public static Image Picture(string text, int pixelsPerModule)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        var png = new PngByteQRCode(data).GetGraphic(pixelsPerModule);
        return Image.FromStream(new MemoryStream(png));
    }
}
