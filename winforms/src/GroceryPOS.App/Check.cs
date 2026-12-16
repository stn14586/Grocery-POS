using GroceryPOS.Core;

namespace GroceryPOS.App;

/// <summary>
/// GroceryPOS.App.exe --check &lt;folder&gt;: a throwaway pos.db in that folder (never the shop's), a few items,
/// then the billing keys are driven in memory. Writes check.log and screenshots (billing.png, receipt.png).
/// Exit code 0 = every step gave what it should.
/// </summary>
static class Check
{
    public static int Run(string folder)
    {
        Directory.CreateDirectory(folder);
        foreach (var f in Directory.GetFiles(folder, "pos.db*")) File.Delete(f);
        Environment.SetEnvironmentVariable("POS_DATA_DIR", folder);
        var log = new List<string>();
        int bad = 0;
        void Expect(string what, bool ok, string got) { log.Add($"{(ok ? "OK  " : "BAD ")} {what}: {got}"); if (!ok) bad++; }

        long salt, tea, onion, soap, teaNew, saltBatch, soapBatch;
        using (var con = Db.Connect())
        {
            Db.Init(con);
            Db.Run(con, "UPDATE settings SET value='0' WHERE key='print_on_save'");     // no paper during the check
            Db.Run(con, "UPDATE settings SET value='Check Stores' WHERE key='shop_name'");
            Db.Run(con, "UPDATE settings SET value='checkshop@upi' WHERE key='upi_id'");
            long Item(string n, string? plu = null, bool w = false, double? net = null, string unit = "g") =>
                Db.Insert(con, "INSERT INTO items(name, plu, sold_by_weight, gst_rate, net_qty, unit) VALUES ($n,$p,$w,5,$q,$u)",
                          ("$n", n), ("$p", plu), ("$w", w ? 1 : 0), ("$q", net), ("$u", unit));
            long Batch(long i, double mrp, double sp, double q, string on) =>
                Db.Insert(con, "INSERT INTO batches(item_id, mrp, sell_price, qty, received_on) VALUES ($i,$m,$s,$q,$d)",
                          ("$i", i), ("$m", mrp), ("$s", sp), ("$q", q), ("$d", on));
            salt = Item("Tata Salt 1kg", net: 1, unit: "kg"); saltBatch = Batch(salt, 28, 26, 50, "2026-12-01");
            Db.Run(con, "INSERT INTO barcodes VALUES ('8901058851427', $i, 1)", ("$i", salt));
            tea = Item("Red Label Tea 250g", net: 250); Batch(tea, 91, 91, 3, "2026-11-01"); teaNew = Batch(tea, 95, 95, 10, "2026-12-01");
            Db.Run(con, "INSERT INTO barcodes VALUES ('036000291452', $i, 1)", ("$i", tea));
            onion = Item("Onion (loose)", plu: "42", w: true); Batch(onion, 40, 35, 80, "2026-12-01");
            soap = Item("Lifebuoy Soap 100g", net: 100); soapBatch = Batch(soap, 40, 38, 40, "2026-12-01");
            Db.Run(con, "INSERT INTO barcodes VALUES ('96385074', $i, 4)", ("$i", soap));     // 4-pack code
        }

        // modal boxes during the check: the MRP picker takes the 2nd price (Rs 95), discount Rs 5, payment = cash, 1000 received
        var auto = new System.Windows.Forms.Timer { Interval = 50 };
        auto.Tick += (_, _) =>
        {
            foreach (Form f in Application.OpenForms.Cast<Form>().ToList())
                switch (f)
                {
                    case BatchPicker bp when bp.Visible: bp.PickForTest(1); break;
                    case DiscountForm df when df.Visible: df.SaveForTest(0, 5); break;
                    case PaymentForm pf when pf.Visible:
                        Shot(pf, Path.Combine(folder, "payment.png"));
                        pf.SaveForTest(0, 1000); break;
                }
        };
        auto.Start();

        var form = new BillingForm { WindowState = FormWindowState.Normal, Size = new Size(1366, 768), StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
        form.Show();
        Pump();
        void Step(string? text) { form.TypeAndEnter(text); Pump(); }

        Step("8901058851427");
        Expect("scan puts Salt on the new row, cursor in Qty", form.Snapshot().Contains("pending=Tata Salt 1kg") && form.Snapshot().Contains(",3 edit=True"), form.Snapshot());
        Step(null);        // Enter on the 1 filled in
        Expect("Enter = qty 1", form.Snapshot().StartsWith("Tata Salt 1kgx1@26.00 ||"), form.Snapshot());
        Step("8901058851427"); Step("3");          // typed over the 1
        Expect("same barcode adds to its line", form.Snapshot().StartsWith("Tata Salt 1kgx4@26.00 ||"), form.Snapshot());
        Step("onion"); Pump();
        Expect("letters open the finder; Enter takes the item, loose qty box empty", form.Snapshot().Contains("pending=Onion (loose)"), form.Snapshot());
        Step("500");
        Expect("500 = 500 g", form.Snapshot().Contains("Onion (loose)x0.5@35.00"), form.Snapshot());
        var scaleBody = "210004201250";
        Step(scaleBody + Barcode.EanCheckDigit(scaleBody));
        Expect("scale label added at once (1.25 kg, own line)", form.Snapshot().Contains("Onion (loose)x1.25@35.00") && form.LineCount == 3, form.Snapshot());
        Step("96385074");
        Step("8901058851427");     // the scanner fires while the cursor is in the soap's Qty
        Expect("scan into Qty keeps qty 1 and takes the new code", form.Snapshot().Contains("(pack of 4)x1@152.00") && form.Snapshot().Contains("pending=Tata Salt"), form.Snapshot());
        Step(null);
        Expect("Salt joins its line again", form.Snapshot().StartsWith("Tata Salt 1kgx5@26.00 |"), form.Snapshot());
        Step("2*96385074"); Step(null);
        Expect("2*code = 2 more packs", form.Snapshot().Contains("(pack of 4)x3@152.00"), form.Snapshot());
        Step("036000291452"); Pump(); Step(null);
        Expect("two MRPs: picker, Rs 95 batch chosen", form.Snapshot().Contains("Red Label Tea 250gx1@95.00"), form.Snapshot());
        Step("8901058851428");
        Expect("misread barcode refused, nothing added", form.LineCount == 5 && form.Snapshot().Contains("pending= "), form.Snapshot());
        Step("8901058851427"); Step("0");
        Expect("qty 0 refused, line not added", form.LineCount == 5 && form.Snapshot().Contains("pending=Tata Salt"), form.Snapshot());
        form.EscapeForTest(); Pump();
        Expect("Esc drops the half-typed line", form.LineCount == 5 && form.Snapshot().Contains("pending= "), form.Snapshot());
        Pump();
        Shot(form, Path.Combine(folder, "billing.png"));
        // 5 x 26 + 0.5 x 35 + 1.25 x 35 + 3 x 152 + 95 = 130 + 17.5 + 43.75 + 456 + 95 = 742.25
        form.DiscountForTest(); Pump(); Pump();
        Expect("F9 Rs 5 then pay; the bill is saved and the screen is clear", form.LineCount == 0, form.Snapshot());

        using (var con = Db.Connect())
        {
            var id = Sales.LastSaleId(con);
            Expect("bill saved", id != null, id?.ToString() ?? "none");
            if (id is { } sid)
            {
                var d = Sales.Load(con, sid);
                Expect("total = round(742.25 - 5) = 737", d.Total == 737 && d.Discount == 5 && d.RoundOff == -0.25, $"total {d.Total} disc {d.Discount} round {d.RoundOff}");
                Expect("cash, 1000 received, change 263", d.Mode == "CASH" && d.Tendered == 1000 && d.Change == 263, $"{d.Mode} {d.Tendered} {d.Change}");
                Expect("stock: salt 50-5, soap 40-12, tea new batch 10-1",
                       Convert.ToDouble(Db.Scalar(con, "SELECT qty FROM batches WHERE id=$b", ("$b", saltBatch))) == 45
                       && Convert.ToDouble(Db.Scalar(con, "SELECT qty FROM batches WHERE id=$b", ("$b", soapBatch))) == 28
                       && Convert.ToDouble(Db.Scalar(con, "SELECT qty FROM batches WHERE id=$b", ("$b", teaNew))) == 9, "checked");
                var cfg = Db.Settings(con);
                using var pic = ReceiptPrinter.Preview(cfg, d, false);
                pic.Save(Path.Combine(folder, "receipt.png"));
            }
        }
        Pump();
        Shot(form, Path.Combine(folder, "billing-after-save.png"));
        var bills = new BillsForm { StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
        bills.Show(); Pump(); Pump();
        Shot(bills, Path.Combine(folder, "bills.png"));
        bills.Close();
        auto.Stop();
        form.Close();
        File.WriteAllLines(Path.Combine(folder, "check.log"), log.Append(bad == 0 ? "ALL OK" : $"{bad} BAD"));
        return bad == 0 ? 0 : 1;
    }

    static void Pump() { for (int i = 0; i < 6; i++) { Application.DoEvents(); Thread.Sleep(60); } }

    static void Shot(Control c, string file)
    {
        using var bmp = new Bitmap(c.Width, c.Height);
        c.DrawToBitmap(bmp, new Rectangle(0, 0, c.Width, c.Height));
        bmp.Save(file);
    }
}
