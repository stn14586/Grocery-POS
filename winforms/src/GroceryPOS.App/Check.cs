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
        ProductLookup.Handler = new FakeLookup();          // the check never asks the real internet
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
                    case NewItemForm nf when nf.Visible: nf.FillForTest("Reynolds Pen Blue"); break;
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
        Step("8901058851427");
        Expect("same barcode again: no new row, its own line shows 2 in Qty", form.LineCount == 1 && form.Snapshot().StartsWith("Tata Salt 1kgx2@26.00 ||")
               && form.Snapshot().Contains("pending= cell=0,3 edit=True"), form.Snapshot());
        Step("8901058851427");     // scanned while the cursor is in that line's Qty
        Expect("a third scan: 3 on the same line", form.LineCount == 1 && form.Snapshot().StartsWith("Tata Salt 1kgx3@26.00 ||") && form.Snapshot().Contains("cell=0,3 edit=True"), form.Snapshot());
        Step("4");                 // typed over the 3: the total
        Expect("typing replaces the total; then a new row", form.Snapshot().StartsWith("Tata Salt 1kgx4@26.00 ||") && form.Snapshot().Contains("cell=1,1"), form.Snapshot());
        Step("onion"); Pump();
        Expect("letters open the finder; Enter takes the item, loose qty box empty", form.Snapshot().Contains("pending=Onion (loose)"), form.Snapshot());
        Step("500");
        Expect("500 = 500 g", form.Snapshot().Contains("Onion (loose)x0.5@35.00"), form.Snapshot());
        var scaleBody = "210004201250";
        Step(scaleBody + Barcode.EanCheckDigit(scaleBody));
        Expect("scale label added at once (1.25 kg, own line)", form.Snapshot().Contains("Onion (loose)x1.25@35.00") && form.LineCount == 3, form.Snapshot());
        Step("96385074");
        Step("8901058851427");     // the scanner fires while the cursor is in the soap's Qty
        Expect("scan into Qty keeps soap 1; Salt counted on its own line, cursor there", form.Snapshot().Contains("(pack of 4)x1@152.00")
               && form.Snapshot().StartsWith("Tata Salt 1kgx5@26.00") && form.Snapshot().Contains("cell=0,3 edit=True"), form.Snapshot());
        Step(null);
        Expect("Salt joins its line again", form.Snapshot().StartsWith("Tata Salt 1kgx5@26.00 |"), form.Snapshot());
        Step("2*96385074"); Step(null);
        Expect("2*code = 2 more packs", form.Snapshot().Contains("(pack of 4)x3@152.00"), form.Snapshot());
        Step("036000291452"); Pump(); Step(null);
        Expect("two MRPs: picker, Rs 95 batch chosen", form.Snapshot().Contains("Red Label Tea 250gx1@95.00"), form.Snapshot());
        Step("8901058851428");
        Expect("misread barcode refused, nothing added", form.LineCount == 5 && form.Snapshot().Contains("pending= "), form.Snapshot());
        Step("42"); Step("0");
        Expect("weight 0 refused, line not added", form.LineCount == 5 && form.Snapshot().Contains("pending=Onion"), form.Snapshot());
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

        // ---------------------------------------------------------------- purchase (F10)
        PurchaseForm.Quiet = true;
        var pur = new PurchaseForm { StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
        pur.Show(); Pump();
        void P(string? text) { pur.TypeAndEnter(text); Pump(); }
        pur.SetHeadForTest("Ravi Agencies", "INV-77"); Pump();
        P("8901058851427");
        Expect("known item: last prices filled, cursor in Qty", pur.Snapshot().Contains("q0 mrp28 sp26") && pur.Snapshot().Contains("cell=0,3"), pur.Snapshot());
        P("12+12");
        Expect("12+12 = 24, cursor to Cost", pur.Snapshot().Contains("q24 ") && pur.Snapshot().Contains("cell=0,6"), pur.Snapshot());
        P("22.5");
        Expect("cost typed, back to the new row", pur.Snapshot().Contains("c22.5 ") && pur.Snapshot().Contains("cell=1,1"), pur.Snapshot());
        P("036000291452"); P("10"); P("80");
        pur.GoForTest(1, PurchaseForm.ColMrp); Pump(); P("99");
        Expect("new MRP on the pack: sell follows it (was sold at MRP)", pur.Snapshot().Contains("Red Label Tea 250g q10 mrp99 sp99 c80"), pur.Snapshot());
        pur.GoForTest(1, PurchaseForm.ColSell); Pump(); P("100");
        Expect("sell above MRP refused", pur.Snapshot().Contains("sp99 ") && pur.Snapshot().Contains("above the MRP"), pur.Snapshot());
        P("97");
        pur.GoForTest(1, PurchaseForm.ColExp); Pump(); P("06/27");
        Expect("expiry 06/27 = 30-06-2027, sell 97 kept", pur.Snapshot().Contains("sp97 c80 e2027-06-30"), pur.Snapshot());
        pur.GoForTest(0, PurchaseForm.ColValue); Pump(); P("552");
        Expect("bill amount 552 for 24: cost worked back to 23", pur.Snapshot().Contains("Tata Salt 1kg q24 mrp28 sp26 c23 "), pur.Snapshot());
        P("onion"); Pump();
        Expect("loose item: qty empty to type", pur.Snapshot().Contains("Onion (loose) q0 ") && pur.Snapshot().Contains("cell=2,3"), pur.Snapshot());
        P("50"); P("30");
        Expect("50 = a 50 kg sack (no gram rule in purchase)", pur.Snapshot().Contains("Onion (loose) q50 mrp40 sp35 c30"), pur.Snapshot());
        P("8901058851427");
        Expect("scanned again: counts on its line", pur.Snapshot().Contains("Tata Salt 1kg q25 ") && pur.Snapshot().Contains("cell=0,3"), pur.Snapshot());
        P("24"); P(null);
        var penBody = "400638133393";
        P(penBody + Barcode.EanCheckDigit(penBody)); Pump(); Pump();
        Expect("unknown barcode: new item made, cursor in MRP", pur.Snapshot().Contains("Reynolds Pen Blue q0 mrp0") && pur.Snapshot().Contains("cell=3,4"), pur.Snapshot());
        P("10"); P(null); P("7"); P("20");
        Expect("new item: MRP > Sell (= MRP) > Cost > Qty", pur.Snapshot().Contains("Reynolds Pen Blue q20 mrp10 sp10 c7") && pur.Snapshot().Contains("cell=4,1"), pur.Snapshot());
        Pump();
        Shot(pur, Path.Combine(folder, "purchase.png"));
        Picker.AutoAnswer = 0;     // CREDIT
        pur.SaveForTest(); Pump();
        Expect("saved as credit", pur.SavedForTest != null, pur.Snapshot());
        using (var con = Db.Connect())
        {
            var p = Purchases.List(con, "2000-01-01", "2100-01-01").FirstOrDefault();
            // 24 x 23 + 10 x 80 + 50 x 30 + 20 x 7 = 552 + 800 + 1500 + 140
            Expect("purchase total 2992, CREDIT, supplier and invoice kept", p is { Total: 2992, PayMode: "CREDIT", Supplier: "Ravi Agencies", InvoiceNo: "INV-77", Lines: 4 },
                   $"{p?.Total} {p?.PayMode} {p?.Supplier} {p?.InvoiceNo} {p?.Lines}");
            Expect("salt topped up its batch (45 + 24), cost now 23",
                   Convert.ToDouble(Db.Scalar(con, "SELECT qty FROM batches WHERE id=$b", ("$b", saltBatch))) == 69
                   && Convert.ToDouble(Db.Scalar(con, "SELECT cost_price FROM batches WHERE id=$b", ("$b", saltBatch))) == 23, "checked");
            Expect("tea at the new MRP is a new batch with its expiry",
                   Db.Rows(con, "SELECT qty, expiry FROM batches WHERE item_id=$i AND mrp=99", ("$i", tea)) is [{ } tb] && Convert.ToDouble(tb["qty"]) == 10 && (string)tb["expiry"]! == "2027-06-30", "checked");
            var penCode = penBody + Barcode.EanCheckDigit(penBody);
            var sc = Scan.Code(con, penCode);
            Expect("the new item now scans at the counter at Rs 10", sc.Options[0].Price == 10 && sc.Item.Name == "Reynolds Pen Blue", sc.Item.Name);
        }
        var list = new PurchasesListForm { StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
        list.Show(); Pump(); Pump();
        Shot(list, Path.Combine(folder, "purchases.png"));
        list.Close();
        pur.Close();

        // ---------------------------------------------------------------- credit bills (F11)
        using (var con = Db.Connect())
        {
            Db.Run(con, "UPDATE settings SET value='' WHERE key='owner_pin'");       // no PIN box during the check
            BillDraft Draft(double qty) => new() { Lines = { new BillLine { ItemId = salt, BatchId = saltBatch, Name = "Tata Salt 1kg", Qty = qty, Mrp = 28, Price = 26, PackQty = 1, GstRate = 5 } } };
            Sales.Save(con, Draft(10), new Payment { Credit = 260, CustomerName = "Murugan", CustomerMobile = "9876543210" });
            Sales.Save(con, Draft(5), new Payment { Cash = 30, Tendered = 30, Credit = 100, CustomerName = "murugan" });   // split, same customer
            Sales.Save(con, Draft(2), new Payment { Credit = 52, CustomerName = "Selvi" });
        }
        CreditForm.Quiet = true;
        var cr = new CreditForm { StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
        cr.Show(); Pump(); Pump();
        Expect("two customers owe 412, Murugan first with 360", cr.Snapshot().Contains("MURUGAN  9876543210    owes Rs 360.00") && cr.Snapshot().Contains("2 customers owe  Rs 412.00"), cr.Snapshot());
        cr.PayForTest("muru", "100", "", true); Pump();
        Expect("UPI 100 taken: owes 260, ledger balance 260", cr.Snapshot().Contains("owes Rs 260.00") && cr.Snapshot().Contains("Paid UPI bal 260"), cr.Snapshot());
        cr.PayForTest("muru", "300", "", false); Pump();
        Expect("more than owed is refused", cr.Snapshot().Contains("owes Rs 260.00") && cr.Snapshot().Contains("more than"), cr.Snapshot());
        cr.PayForTest("muru", "250", "10", false); Pump();
        Expect("cash 250 + less 10 clears Murugan; only Selvi owes", cr.Snapshot().Contains("1 customer owes  Rs 52.00") && cr.Snapshot().Contains("SELVI"), cr.Snapshot());
        using (var con = Db.Connect())
            Expect("cash collected today 250 (into the drawer)", Credit.CashCollected(con, DateTime.Now.ToString("yyyy-MM-dd")) == 250, Credit.CashCollected(con, DateTime.Now.ToString("yyyy-MM-dd")).ToString());
        cr.FindForTest("muru", all: true); Pump();                    // the cleared account, for the screenshot
        Pump();
        Shot(cr, Path.Combine(folder, "credit.png"));
        cr.Close();

        // ---------------------------------------------------------------- items & stock (F5)
        using (var con = Db.Connect()) Db.Run(con, "UPDATE settings SET value='4321' WHERE key='owner_pin'");
        Prompt.AutoAnswers.Clear(); Prompt.AutoAnswers.Enqueue("4321"); Prompt.Asked = 0;
        ItemsForm.Quiet = true;
        var items = new ItemsForm { StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
        items.Show(); Pump();
        items.FindForTest("label tea"); Pump();
        Expect("tea: 3 batches, bills at the oldest price Rs 91", items.Snapshot().Contains("bills at Rs 91.00") && items.Snapshot().Contains("batches=3"), items.Snapshot());
        items.EditBatchForTest(0, ItemsForm.ColSell, "100"); Pump();
        Expect("selling price above MRP refused in the grid", items.Snapshot().Contains("above the MRP"), items.Snapshot());
        items.EditBatchForTest(2, ItemsForm.ColQty, "1"); Pump();
        items.SaveBatchesForTest("2 packs damaged"); Pump();
        using (var con = Db.Connect())
            Expect("stock correction saved with its reason, owner PIN asked once",
                   Convert.ToDouble(Db.Scalar(con, "SELECT qty FROM batches WHERE item_id=$i AND mrp=91", ("$i", tea))) == 1
                   && Items.Changes(con, tea) is [{ Field: "qty", Old: "3", New: "1", Note: "2 packs damaged" }] && Prompt.Asked == 1, $"asked {Prompt.Asked}");
        items.DetailsForTest("5", "77"); Pump();
        using (var con = Db.Connect())
            Expect("details saved without a second PIN; PLU 77 now scans tea", items.Snapshot().Contains("plu=77 reorder=5") && Prompt.Asked == 1
                   && Scan.Code(con, "77").Item.Id == tea, items.Snapshot());
        items.AddCodeForTest("8901058851428", "1"); Pump();
        Expect("misread barcode refused", items.Snapshot().Contains("check digit"), items.Snapshot());
        var sixBody = "890123456789"; var sixCode = sixBody + Barcode.EanCheckDigit(sixBody);
        items.AddCodeForTest(sixCode, "6"); Pump();
        Expect("a 6-pack barcode added", items.Snapshot().Contains(sixCode + "x6"), items.Snapshot());
        Pump();
        Shot(items, Path.Combine(folder, "items.png"));
        items.Close();
        Prompt.AutoAnswers.Clear();

        // ---------------------------------------------------------------- settings (F12)
        var st = new SettingsForm { StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
        st.Show(); Pump();
        st.SetForTest("Sri Murugan Stores", "murugan okaxis", "", "", "58"); Pump();
        Expect("UPI ID with a space refused", st.Message.Contains("UPI ID"), st.Message);
        st.SetForTest("Sri Murugan Stores", "murugan@okaxis", "5678", "5679", "58"); Pump();
        Expect("two different new PINs refused", st.Message.Contains("not the same"), st.Message);
        st.SetForTest("Sri Murugan Stores", "murugan@okaxis", "5678", "5678", "58"); Pump();
        using (var con = Db.Connect())
        {
            var s = Db.Settings(con);
            Expect("settings saved: name, UPI, 58 mm, new PIN", (s["shop_name"], s["upi_id"], s["receipt_width_mm"], s["owner_pin"]) == ("Sri Murugan Stores", "murugan@okaxis", "58", "5678"), st.Message);
        }
        Pump();
        Shot(st, Path.Combine(folder, "settings.png"));
        st.Close();

        // ---------------------------------------------------------------- expenses (F3)
        ExpenseForm.Quiet = true;
        var ex = new ExpenseForm { StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
        ex.Show(); Pump();
        ex.AddForTest("Tea & snacks", "60", "milk", false); Pump();
        ex.AddForTest("Tea & snacks", "40", "vada", false); Pump();
        ex.AddForTest("Diwali lights", "500", "", true); Pump();
        Expect("two tea entries on one line, a new head by UPI", ex.Snapshot().Contains("Tea & snacks: milk 60 + vada 40") && ex.Snapshot().Contains("Diwali lights: 500 (UPI)"), ex.Snapshot());
        Expect("drawer: 767 cash sales + 250 collected - 100 cash expenses = 917", ex.Snapshot().Contains("cash sales 767.00") && ex.Snapshot().Contains("=  Rs 917.00"), ex.Snapshot());
        Prompt.AutoAnswers.Clear(); Prompt.Asked = 0;
        ex.PickLineForTest("Tea & snacks"); Picker.AutoAnswer = 1;          // the vada entry
        ex.EditForTest("45"); Pump();
        Expect("a fresh entry changes without the PIN", ex.Snapshot().Contains("milk 60 + vada 45") && Prompt.Asked == 0, ex.Snapshot());
        using (var con = Db.Connect())
            Db.Run(con, "UPDATE expenses SET ts=$t WHERE note='milk'", ("$t", DateTime.Now.AddMinutes(-20).ToString("yyyy-MM-dd HH:mm:ss")));
        ex.ReloadForTest(); Pump();
        ex.PickLineForTest("Tea & snacks"); Picker.AutoAnswer = 0;          // the milk entry, now 20 minutes old
        Prompt.AutoAnswers.Enqueue("5678");
        ex.DeleteForTest(); Pump();
        Expect("an older entry needs the owner PIN to delete; drawer back up to 972", Prompt.Asked == 1 && ex.Snapshot().Contains("Tea & snacks: vada 45")
               && ex.Snapshot().Contains("=  Rs 972.00"), ex.Snapshot());
        using (var con = Db.Connect())
            Expect("edit and delete kept in the log", Convert.ToInt64(Db.Scalar(con, "SELECT COUNT(*) FROM expense_log")) == 2, "checked");
        Pump();
        Shot(ex, Path.Combine(folder, "expenses.png"));
        ex.Close();
        auto.Stop();

        // ---------------------------------------------------------------- online barcode lookup in the New item box (a fake reply, no internet)
        var nb = new NewItemForm("8901030865237", null) { StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
        nb.Show(); Pump();
        for (int i = 0; i < 50 && nb.Pending is { IsCompleted: false }; i++) Pump();
        Pump();
        Expect("a new barcode fills name, brand and pack size from the lookup", nb.SnapshotForTest().StartsWith("Kissan Tomato Ketchup 1.2kg | Kissan | 1.2 kg | Found"), nb.SnapshotForTest());
        Shot(nb, Path.Combine(folder, "new-item-lookup.png"));
        nb.Close();
        var nb2 = new NewItemForm("8901058851427", null) { StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
        nb2.Show(); Pump();
        for (int i = 0; i < 50 && nb2.Pending is { IsCompleted: false }; i++) Pump();
        Pump();
        Expect("a barcode not listed leaves the boxes empty and says so", nb2.SnapshotForTest().StartsWith(" |  |  g | Not listed"), nb2.SnapshotForTest());
        nb2.Close();
        // billing: a scan while a loose item waits for its weight takes it as 1 kg and goes on
        form.Activate(); Pump();
        int before = form.LineCount;
        Step("42");
        Step("8901058851427");
        Expect("scan while the onion waits for weight: onion 1 kg, Salt waits for its qty", form.LineCount == before + 1
               && form.Snapshot().Contains("Onion (loose)x1@35.00") && form.Snapshot().Contains("pending=Tata Salt"), form.Snapshot());
        Step(null);
        Expect("Enter = Salt 1, cursor back on a new row", form.LineCount == before + 2 && form.Snapshot().Contains("pending= "), form.Snapshot());
        Shot(form, Path.Combine(folder, "billing-scan-into-qty.png"));
        form.ClearForTest();
        // billing: an item with no price yet asks MRP and selling price at the counter, then goes on with Qty 1
        using (var con = Db.Connect())
        {
            var podi = Db.Insert(con, "INSERT INTO items(name, gst_rate, net_qty, unit) VALUES ('Seeraga Podi 50g',5,50,'g')");
            Db.Run(con, "INSERT INTO barcodes VALUES ('8906002082216', $i, 1)", ("$i", podi));
        }
        // the short counter box: a timer fills it (as the biller would) and saves; one screenshot of it is kept
        string? quickName = null; string quickMrp = "", quickSell = "", quickCost = ""; bool shotTaken = false;
        var quick = new System.Windows.Forms.Timer { Interval = 80 };
        quick.Tick += (_, _) =>
        {
            foreach (Form f in Application.OpenForms.Cast<Form>().ToList())
                if (f is QuickItemForm qf && qf.Visible)
                {
                    if (!shotTaken) { shotTaken = true; Shot(qf, Path.Combine(folder, "counter-new-item.png")); }
                    qf.FillForTest(quickName, quickMrp, quickSell, quickCost);
                }
        };
        quick.Start();
        (quickName, quickMrp, quickSell, quickCost) = (null, "40", "38", "30");
        Step("8906002082216");
        Expect("no price yet: the short box asks the prices, then the cursor waits in Qty",
               form.Snapshot().Contains("pending=Seeraga Podi 50g") && form.Snapshot().Contains(",3 edit=True"), form.Snapshot());
        Step(null);
        Expect("Enter = 1 at Rs 38", form.Snapshot().Contains("Seeraga Podi 50gx1@38.00"), form.Snapshot());
        form.ClearForTest();
        // billing: a barcode the shop does not have opens the short New item box (name, MRP, selling, purchase), then Qty 1
        shotTaken = false;
        (quickName, quickMrp, quickSell, quickCost) = ("Aachi Masala 100g", "55", "52", "45");
        QuickItemForm.CodeForTest = "777";
        Step("8906021120418");
        quick.Stop();
        Expect("unknown barcode: name and prices in one box, cursor in Qty",
               form.Snapshot().Contains("pending=Aachi Masala 100g") && form.Snapshot().Contains(",3 edit=True"), form.Snapshot());
        using (var con = Db.Connect())
            Expect("purchase price kept as the cost", Convert.ToDouble(Db.Scalar(con, "SELECT b.cost_price FROM batches b JOIN items i ON i.id=b.item_id WHERE i.name='Aachi Masala 100g'")) == 45, "checked");
        QuickItemForm.CodeForTest = null;
        using (var con = Db.Connect())
            Expect("a barcode item can get a product code too (777)", Convert.ToString(Db.Scalar(con, "SELECT plu FROM items WHERE name='Aachi Masala 100g'")) == "777", "");
        Step(null);
        Expect("Enter = 1 at Rs 52", form.Snapshot().Contains("Aachi Masala 100gx1@52.00"), form.Snapshot());
        form.ClearForTest();
        // an unknown short number is a new product code: the same box, the item gets that code (PLU), then Qty 1
        (quickName, quickMrp, quickSell, quickCost) = ("Pottukadalai 200g", "30", "28", "20");
        quick.Start();
        Step("12315");
        quick.Stop();
        Expect("unknown product code 12315: New item box, then the item waits for its qty",
               form.Snapshot().Contains("pending=Pottukadalai 200g") && form.Snapshot().Contains(",3 edit=True"), form.Snapshot());
        using (var con = Db.Connect())
            Expect("the new item has product code 12315", Convert.ToString(Db.Scalar(con, "SELECT plu FROM items WHERE name='Pottukadalai 200g'")) == "12315", "");
        form.ClearForTest();
        // billing: voice search (F6). The real recogniser hears a spoken .wav (Windows' own voice) instead of the headset.
        var wav = Path.Combine(folder, "say-lifebuoy-soap.wav");
        string heard;
        try
        {
            using (var tts = new System.Speech.Synthesis.SpeechSynthesizer())
            {
                tts.Rate = -1;
                tts.SetOutputToWaveFile(wav, new System.Speech.AudioFormat.SpeechAudioFormatInfo(16000, System.Speech.AudioFormat.AudioBitsPerSample.Sixteen, System.Speech.AudioFormat.AudioChannel.Mono));
                tts.Speak("lifebuoy soap");
            }
            var rr = form.VoiceEngineForTest().RecogniseFile(wav);
            heard = rr == null ? "(nothing)" : $"{rr.Text} ({rr.Confidence:0.00})";
        }
        catch (Exception vex) { heard = "error: " + vex.Message; }
        Expect("the recogniser picks the item name out of the spoken words", heard.StartsWith("lifebuoy soap ("), heard);
        form.ClearForTest(); Pump();
        form.VoiceForTest("lifebuoy soap"); Pump();
        Expect("a heard name works like typing it: the item waits for its qty", form.Snapshot().Contains("pending=Lifebuoy Soap 100g") && form.Snapshot().Contains(",3 edit=True"), form.Snapshot());
        form.VoiceForTest("lifebuoy soap", 0.2f); Pump();
        Expect("a doubtful hearing adds nothing", form.LineCount == 1 || form.Snapshot().Contains("pending=Lifebuoy"), form.Snapshot());
        form.ClearForTest();
        Expect("a spoken name is tidied: spaces and the full stop voice typing adds", QuickItemForm.Tidy("  Oral-B   Toothbrush. ") == "Oral-B Toothbrush", QuickItemForm.Tidy("  Oral-B   Toothbrush. "));
        // Google speech (Tamil / English) with the shop's key: a fake Google answers in Tamil; the Tamil-named item is found
        using (var con = Db.Connect()) Items.CreateAtCounter(con, "சீரக பொடி 50g", "8906002082223", 40, 38, 30);
        GoogleSpeech.Handler = new FakeGoogle("சீரக பொடி");
        form.ClearForTest(); Pump();
        form.GoogleFromPcmForTest(new byte[32000], "test-key").Wait(5000); Pump();
        Expect("Google hears Tamil: the Tamil-named item waits for its qty", form.Snapshot().Contains("pending=சீரக பொடி 50g") && form.Snapshot().Contains(",3 edit=True"), form.Snapshot());
        Step(null);
        using (var con = Db.Connect())
        {
            var it = Scan.Code(con, "8906002082223");
            var bill = new BillDraft { Lines = { BillLine.From(it, it.Options[0], 2) } };
            var saved = Sales.Save(con, bill, Payment.AllCash(76));
            using var tpic = ReceiptPrinter.Preview(Db.Settings(con), Sales.Load(con, saved.Id), false);
            tpic.Save(Path.Combine(folder, "receipt-tamil.png"));
            Expect("a Tamil name on the bill prints in the Tamil font", ReceiptPrinter.HasTamil(Sales.Load(con, saved.Id).Lines[0].Name), "receipt-tamil.png");
        }
        var qn = new QuickItemForm("8906002082230") { StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
        qn.Show(); Pump();
        GoogleSpeech.Handler = new FakeGoogle("Oral-B toothbrush.");
        qn.GoogleFromPcmForTest(new byte[32000], "test-key").Wait(5000); Pump();
        Expect("Google writes a spoken English name into the New item box", qn.SnapshotForTest().StartsWith("Oral-B toothbrush |"), qn.SnapshotForTest());
        qn.Close();
        GoogleSpeech.Handler = null;
        form.ClearForTest();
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

/// <summary>Open Food Facts for the screen check: one known product, everything else "not found".</summary>
sealed class FakeLookup : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) =>
        Task.FromResult(r.RequestUri!.AbsolutePath.Contains("8901030865237")
            ? new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("""{"product":{"brands":"kissan","product_name":"Tomato Ketchup","product_quantity":1200,"product_quantity_unit":"g"},"status":1}""") }
            : new HttpResponseMessage(System.Net.HttpStatusCode.NotFound) { Content = new StringContent("""{"status":0}""") });
}

/// <summary>Google speech for the screen check: always hears the given words.</summary>
sealed class FakeGoogle(string words) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) =>
        Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { results = new[] { new { alternatives = new[] { new { transcript = words } } } } }))
        });
}
