using GroceryPOS.Core;

namespace GroceryPOS.App;

/// <summary>
/// Two batches with different MRPs in stock: pick the MRP printed on the pack in the customer's hand.
/// Number key 1..9 picks at once; ↑↓ + Enter; Esc = cancel. (Grocery rule; the web app's MRP picker.)
/// </summary>
sealed class BatchPicker : Form
{
    readonly ListBox _list = new() { Font = new Font("Consolas", 15f, FontStyle.Bold), IntegralHeight = false, BorderStyle = BorderStyle.FixedSingle, ItemHeight = 40, DrawMode = DrawMode.OwnerDrawFixed };

    BatchPicker(ScanResult s)
    {
        Text = "Pick the MRP on the pack"; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent; BackColor = Color.White; KeyPreview = true;
        var q = Ui.Label(s.Item.Name, 14, FontStyle.Bold, Ui.BrandDark); q.Location = new Point(20, 14);
        var n = Ui.Label("Batches with different prices are in stock. Pick the MRP printed on this pack (1, 2 ... or ↑↓ Enter):", 10, FontStyle.Regular, Ui.Muted);
        n.Location = new Point(20, 46); n.MaximumSize = new Size(640, 0);
        int h = Math.Min(s.Options.Count, 9) * 40 + 4;
        _list.Location = new Point(20, 76); _list.Size = new Size(640, h);
        int i = 0;
        foreach (var o in s.Options)
            _list.Items.Add($"{++i}  MRP {o.Mrp,8:0.00}  Rs {o.Price,8:0.00}   stock {o.Stock:0.###}" +
                            (o.Expiry is { Length: > 0 } ? $"  exp {o.Expiry}" : "") + (o.BatchNo is { Length: > 0 } ? $"  #{o.BatchNo}" : ""));
        _list.DrawItem += (_, e) =>
        {
            if (e.Index < 0) return;
            bool sel = (e.State & DrawItemState.Selected) != 0;
            using var bg = new SolidBrush(sel ? Ui.Brand : e.Index % 2 == 0 ? Color.White : Ui.Paper);
            e.Graphics.FillRectangle(bg, e.Bounds);
            TextRenderer.DrawText(e.Graphics, _list.Items[e.Index].ToString(), _list.Font, new Rectangle(e.Bounds.X + 10, e.Bounds.Y, e.Bounds.Width - 10, e.Bounds.Height),
                                  sel ? Color.White : Ui.Ink, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
        };
        _list.MouseClick += (_, e) => { if (_list.IndexFromPoint(e.Location) >= 0) DialogResult = DialogResult.OK; };
        var cancel = Ui.Button("Cancel  (Esc)", Ui.Muted, 180, 40); cancel.Location = new Point(20, 76 + h + 14); cancel.DialogResult = DialogResult.Cancel;
        CancelButton = cancel;
        ClientSize = new Size(680, 76 + h + 70);
        Controls.AddRange([q, n, _list, cancel]);
        Shown += (_, _) => { _list.Focus(); _list.SelectedIndex = 0; };
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        if (key == Keys.Enter && _list.SelectedIndex >= 0) { DialogResult = DialogResult.OK; return true; }
        int n = key is >= Keys.D1 and <= Keys.D9 ? key - Keys.D0 : key is >= Keys.NumPad1 and <= Keys.NumPad9 ? key - Keys.NumPad0 : 0;
        if (n > 0 && n <= _list.Items.Count) { _list.SelectedIndex = n - 1; DialogResult = DialogResult.OK; return true; }
        return base.ProcessCmdKey(ref msg, key);
    }

    internal void PickForTest(int i) { _list.SelectedIndex = i; DialogResult = DialogResult.OK; }

    /// <summary>The price picked, or null (cancelled). One price = no question.</summary>
    public static PriceOption? Choose(IWin32Window owner, ScanResult s)
    {
        if (!s.NeedsChoice) return s.Options[0];
        using var p = new BatchPicker(s);
        return p.ShowDialog(owner) == DialogResult.OK ? s.Options[p._list.SelectedIndex] : null;
    }
}

/// <summary>F9 discount: % box and Rs box, one or both (vvmbill's DiscountForm). % > Enter > Rs > Enter = OK.</summary>
sealed class DiscountForm : Form
{
    readonly double _gross;
    readonly TextBox _pct = Ui.Box(18, 140);
    readonly TextBox _rs = Ui.Box(18, 140);
    readonly Label _result = Ui.Label("", 13, FontStyle.Bold, Ui.BrandDark);
    readonly Label _error = Ui.Label("", 10, FontStyle.Bold, Ui.Bad);

    public double Pct { get; private set; }
    public double Rs { get; private set; }

    public DiscountForm(BillDraft bill)
    {
        _gross = bill.Gross;
        Text = "Discount"; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent; ClientSize = new Size(460, 290); BackColor = Color.White; KeyPreview = true;

        var grossLbl = Ui.Label($"Bill gross  Rs {Ui.Rs(_gross)}", 13, FontStyle.Bold); grossLbl.Location = new Point(24, 18);
        var lp = Ui.Label("Discount %", 13, FontStyle.Bold, Ui.Muted); lp.Location = new Point(24, 72);
        _pct.Location = new Point(200, 64);
        var lr = Ui.Label("Discount Rs", 13, FontStyle.Bold, Ui.Muted); lr.Location = new Point(24, 128);
        _rs.Location = new Point(200, 120);
        var both = Ui.Label("use one, or both to round off", 9, FontStyle.Regular, Ui.Muted); both.Location = new Point(200, 162);
        _result.Location = new Point(24, 186); _result.MaximumSize = new Size(420, 0);
        _error.Location = new Point(24, 214);
        var ok = Ui.Button("OK  (Enter)", Ui.Good, 190, 42); ok.Location = new Point(24, 236); ok.Click += (_, _) => Finish();
        var cancel = Ui.Button("Cancel  (Esc)", Ui.Muted, 190, 42); cancel.Location = new Point(230, 236); cancel.DialogResult = DialogResult.Cancel;
        CancelButton = cancel;
        Controls.AddRange([grossLbl, lp, _pct, lr, _rs, both, _result, _error, ok, cancel]);

        foreach (var b in new[] { _pct, _rs }) { b.TextAlign = HorizontalAlignment.Right; b.TextChanged += (_, _) => Recalc(); }
        _pct.Text = bill.DiscPct > 0 ? bill.DiscPct.ToString("0.##") : "";
        _rs.Text = bill.DiscRs > 0 ? bill.DiscRs.ToString("0.##") : "";
        Shown += (_, _) => { _pct.Focus(); _pct.SelectAll(); };
        Recalc();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        if (key == Keys.Enter)
        {
            if (_pct.Focused) { _rs.Focus(); _rs.SelectAll(); } else Finish();
            return true;
        }
        return base.ProcessCmdKey(ref msg, key);
    }

    internal void SaveForTest(double pct, double rs) { _pct.Text = pct.ToString("0.##"); _rs.Text = rs.ToString("0.##"); Finish(); }

    static double? Read(TextBox b) => b.Text.Trim().TrimEnd('%').Trim() is { Length: > 0 } t ? Ui.Num(t) : 0;

    bool Recalc()
    {
        var p = Read(_pct); var r = Read(_rs);
        _error.Text = p is null || r is null ? "Type numbers only."
                    : p < 0 || p > 100 ? "Percentage must be 0 to 100."
                    : r < 0 ? "Rupees cannot be negative."
                    : Money.R2(_gross * p.Value / 100) + r.Value > _gross ? "Discount is more than the bill."
                    : "";
        if (_error.Text.Length > 0) { _result.Text = ""; return false; }
        var disc = Math.Min(_gross, Money.R2(_gross * p!.Value / 100) + r!.Value);
        var net = Math.Round(Money.R2(_gross - disc), MidpointRounding.ToEven);
        _result.Text = disc == 0 ? "No discount" : $"Discount Rs {Ui.Rs(disc)}   →   Bill Rs {Ui.Rs(net)}";
        return true;
    }

    void Finish()
    {
        if (!Recalc()) { System.Media.SystemSounds.Beep.Play(); return; }
        Pct = Read(_pct)!.Value; Rs = Read(_rs)!.Value;
        DialogResult = DialogResult.OK;
    }
}
