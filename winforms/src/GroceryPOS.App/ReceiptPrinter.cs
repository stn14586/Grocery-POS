using System.Drawing.Printing;
using GroceryPOS.Core;

namespace GroceryPOS.App;

/// <summary>
/// The GST bill on the thermal printer (settings: printer_name, empty = Windows default; receipt_width_mm 80 or 58).
/// Same content as the web app's receipt. Drawn in 1/100 inch; the same drawing makes the on-screen preview.
/// </summary>
static class ReceiptPrinter
{
    public static void Print(Dictionary<string, string> cfg, SaleDetail s, bool duplicate)
    {
        using var doc = new PrintDocument();
        var name = cfg.GetValueOrDefault("printer_name", "");
        if (name.Length > 0) doc.PrinterSettings.PrinterName = name;
        if (!doc.PrinterSettings.IsValid) throw new InvalidOperationException($"Printer '{doc.PrinterSettings.PrinterName}' not found. Set printer_name in Settings.");
        doc.DocumentName = "Bill " + s.BillNo;
        doc.PrintController = new StandardPrintController();      // no "Printing..." popup
        var (w, _) = Size(cfg);
        float height = Measure(cfg, s, duplicate);
        doc.DefaultPageSettings.PaperSize = new PaperSize("Roll", (int)w + 32, (int)height + 40);
        doc.DefaultPageSettings.Margins = new Margins(8, 8, 0, 0);
        doc.OriginAtMargins = true;
        doc.PrintPage += (_, e) => { Draw(e.Graphics!, cfg, s, duplicate); e.HasMorePages = false; };
        doc.Print();
    }

    /// <summary>Picture of the bill at 2x, for the screen.</summary>
    public static Bitmap Preview(Dictionary<string, string> cfg, SaleDetail s, bool duplicate)
    {
        var (w, _) = Size(cfg);
        float h = Measure(cfg, s, duplicate);
        var bmp = new Bitmap((int)(w * 2) + 40, (int)(h * 2) + 40);
        bmp.SetResolution(200, 200);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.White);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        g.TranslateTransform(20, 20);
        Draw(g, cfg, s, duplicate);
        return bmp;
    }

    /// <summary>Printable width (1/100 inch) and monospace columns for the roll width.</summary>
    static (float width, int cols) Size(Dictionary<string, string> cfg) =>
        cfg.GetValueOrDefault("receipt_width_mm", "80").Trim() == "58" ? (189f, 32) : (283f, 42);

    static float Measure(Dictionary<string, string> cfg, SaleDetail s, bool duplicate)
    {
        using var bmp = new Bitmap(10, 10);
        bmp.SetResolution(100, 100);
        using var g = Graphics.FromImage(bmp);
        return Draw(g, cfg, s, duplicate);
    }

    /// <summary>True when the text has Tamil letters (U+0B80 - U+0BFF): those lines print in Nirmala UI.</summary>
    internal static bool HasTamil(string t) => t.Any(ch => ch is >= '\u0B80' and <= '\u0BFF');

    static float Draw(Graphics g, Dictionary<string, string> cfg, SaleDetail s, bool duplicate)
    {
        var (W, Cols) = Size(cfg);
        g.PageUnit = GraphicsUnit.Inch;
        g.PageScale = 0.01f;
        float pt = Cols == 32 ? 7.2f : 8f;          // 58 mm paper: 32 Consolas letters must fit in 48 mm
        using var mono = new Font("Consolas", pt, FontStyle.Regular, GraphicsUnit.Point);
        using var bold = new Font("Consolas", pt, FontStyle.Bold, GraphicsUnit.Point);
        using var big = new Font("Consolas", Cols == 32 ? 10.5f : 12f, FontStyle.Bold, GraphicsUnit.Point);
        using var title = new Font("Segoe UI", 11f, FontStyle.Bold, GraphicsUnit.Point);
        using var center = new StringFormat { Alignment = StringAlignment.Center };
        using var left = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.MeasureTrailingSpaces };
        float y = 0;

        void Text(string t, Font f, bool centered = false)
        {
            if (t.Length == 0) return;
            using var tamil = HasTamil(t) ? new Font("Nirmala UI", f.SizeInPoints, f.Style, GraphicsUnit.Point) : null;   // Consolas has no Tamil letters
            var font = tamil ?? f;
            g.DrawString(t, font, Brushes.Black, new RectangleF(0, y, W, 400), centered ? center : left);
            y += g.MeasureString(t, font, (int)W, centered ? center : left).Height;
        }
        void Rule() => Text(new string('-', Cols), mono);
        string LR(string l, string r, int cols) => l.Length + r.Length >= cols ? l + " " + r : l + r.PadLeft(cols - l.Length);
        string Cols4(string a, string b, string c, string d)
        {
            int w = (Cols - 4) / 4;      // qty | mrp | rate | amount, the amount column takes what is left
            return a.PadRight(w) + b.PadLeft(w) + c.PadLeft(w) + d.PadLeft(Cols - 3 * w);
        }

        Text(cfg.GetValueOrDefault("shop_name", ""), title, centered: true);
        Text(cfg.GetValueOrDefault("shop_address", ""), mono, centered: true);
        if (cfg.GetValueOrDefault("shop_phone", "") is { Length: > 0 } ph) Text("Ph: " + ph, mono, centered: true);
        if (cfg.GetValueOrDefault("shop_gstin", "") is { Length: > 0 } gst) Text("GSTIN: " + gst, mono, centered: true);
        Text("TAX INVOICE", bold, centered: true);
        if (s.Cancelled) Text("** CANCELLED **", big, centered: true);
        if (duplicate) Text("DUPLICATE COPY", bold, centered: true);
        Rule();
        var when = DateTime.TryParse(s.Ts, out var dt) ? dt.ToString("dd-MM-yyyy hh:mm tt") : s.Ts;
        Text(LR("Bill: " + s.BillNo, when, Cols), mono);
        if (s.Customer is { Length: > 0 } c) Text("Customer: " + c + (s.CustomerMobile is { Length: > 0 } m ? "  " + m : ""), mono);
        Rule();
        Text(Cols4("Qty", "MRP", "Rate", "Amount"), bold);
        foreach (var l in s.Lines)
        {
            Text(l.Name, mono);
            Text(Cols4(Qty.Text(l.Qty, l.SoldByWeight) + (l.SoldByWeight ? "kg" : ""), Ui.Rs(l.Mrp), Ui.Rs(l.Price), Ui.Rs(l.Amount)), mono);
        }
        Rule();
        Text(LR($"Items: {s.Lines.Count}", Ui.Rs(s.Gross), Cols), mono);
        if (s.Discount > 0) Text(LR("Discount", "-" + Ui.Rs(s.Discount), Cols), mono);
        if (s.RoundOff != 0) Text(LR("Round off", (s.RoundOff > 0 ? "+" : "") + Ui.Rs(s.RoundOff), Cols), mono);
        y += 2;
        Text(LR("TOTAL", "Rs " + Ui.Rs(s.Total), Cols * 8 / 12), big);
        y += 2;
        foreach (var (mode, amount) in s.Payments) Text(LR("Paid by " + mode, Ui.Rs(amount), Cols), mono);
        if (s.Tendered is { } t && s.Change > 0)
        {
            Text(LR("Cash received", Ui.Rs(t), Cols), mono);
            Text(LR("Change", Ui.Rs(s.Change), Cols), mono);
        }
        Rule();
        Text(LR("GST%  Taxable", "CGST     SGST", Cols), bold);
        foreach (var r in s.Gst)
            Text(LR($"{r.Rate,4:0.##}  {Ui.Rs(r.Taxable),8}", $"{Ui.Rs(r.Cgst),8} {Ui.Rs(r.Sgst),8}", Cols), mono);
        if (s.Savings > 0.004) { Rule(); Text($"You saved Rs {Ui.Rs(s.Savings)}", bold, centered: true); }

        var upi = s.Paid("UPI");
        if (upi > 0 && !s.Cancelled && cfg.GetValueOrDefault("upi_id", "").Trim() is { Length: > 0 } upiId)
        {
            y += 6;
            using var img = Qr.Picture(Qr.UpiLink(upiId, cfg.GetValueOrDefault("shop_name", ""), upi, s.BillNo), 4);
            const float side = 134;      // 34 mm
            g.DrawImage(img, new RectangleF((W - side) / 2, y, side, side));
            y += side + 2;
            Text($"Scan to pay Rs {Ui.Rs(upi)} by UPI", mono, centered: true);
        }
        Rule();
        Text(cfg.GetValueOrDefault("receipt_footer", ""), mono, centered: true);
        return y + 10;
    }
}

/// <summary>A bill on screen: the receipt picture with Print (Enter) and Close (Esc).</summary>
sealed class ReceiptView : Form
{
    public ReceiptView(Image picture, string title, Action? print)
    {
        Text = title; StartPosition = FormStartPosition.CenterParent; KeyPreview = true; BackColor = Ui.Paper;
        ClientSize = new Size(Math.Min(picture.Width + 40, 760), Math.Min(picture.Height + 90, Screen.PrimaryScreen!.WorkingArea.Height - 80));
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Ui.Paper };
        scroll.Controls.Add(new PictureBox { Image = picture, SizeMode = PictureBoxSizeMode.AutoSize, Location = new Point(10, 10) });
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 56, Padding = new Padding(8), BackColor = Color.White };
        if (print != null)
        {
            var p = Ui.Button("Print  (Enter)", Ui.Brand, 170, 40); p.Click += (_, _) => { print(); Close(); };
            bar.Controls.Add(p);
            KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.Handled = true; print(); Close(); } };
        }
        var c = Ui.Button("Close  (Esc)", Ui.Muted, 150, 40); c.Click += (_, _) => Close();
        bar.Controls.Add(c);
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };
        Controls.Add(scroll); Controls.Add(bar);
    }
}
