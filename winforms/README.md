# Grocery POS - WinForms (Windows desktop) version

Being built to replace the web app. C# WinForms on .NET 10, opening the **same**
database as the web app (`%LOCALAPPDATA%\GroceryPOS\pos.db`), so bills, stock and
batches carry over. Every start makes a daily backup in `...\GroceryPOS\backups`.

The screens follow vvmbill (github.com/stn14586/vvmbill): Billing keyboard flow,
Purchase entry, Credit bills and Expenses, with the grocery rules kept:

- Never charge above the MRP printed on the pack; batches with different MRPs show a picker.
- Barcodes are text (leading zeros kept); EAN/UPC check digit checked (misread = scan again).
- Loose items use PLU codes; scale labels start with 2 (21-29: PLU + grams).
- GST-inclusive prices, GST bill with thermal print and UPI QR.
- Billing: code, Enter, Qty 1 with the cursor in Qty, Enter, next item.
- Purchase keeps Cost per unit.

## Status

| Screen | Status |
|---|---|
| Billing (opens at start) | **Done 16-12-2026**: grid flow, 3 bills, MRP picker, payment, F2 bills, print |
| Purchase entry (F10) | **Done 16-12-2026**: grid entry, last prices filled, new item box, expiry, paid by, F2 past purchases |
| Credit bills (F11) | next - billing already records credit and customers |
| Expenses (F3) | next |

Until those are built, F3 / F11 say "use the web app".

## Billing keys (vvmbill's flow)

Everything is typed into the grid; the yellow new row is always last.

| Key | Does |
|---|---|
| Code, Enter | barcode, PLU or scale label. Letters = item search under the cell (↓ to choose, Enter to take). `3*code` = 3 of it |
| Qty, Enter | 1 is filled in and selected. Loose items: `250` = 250 g, `1.5` = 1.5 kg. Then the next new row |
| scan while in Qty | keeps the qty (1 for a new line) and adds the scanned item - the scanner never becomes a qty |
| same pack again | adds to its line (loose items never join: each weighing is its own line) |
| scale label (21-29) | added at once with its weight |
| two MRPs in stock | picker: 1 / 2 / ... or ↑↓ Enter |
| ↑↓ to a line, type, Enter | new code / qty; → to Rate (owner PIN once per bill, never above MRP) |
| Del | removes the line (on the empty row: the line above) |
| Enter on the empty row, or Space | PAY: ↑↓ CASH / UPI / CARD / CREDIT / SPLIT, F1 cash, F2 UPI (QR with amount), F5 card, F3 credit, F4 customer, Enter saves |
| F1 / tab click | next of 3 bills (hold one customer, serve another) |
| F2 | bills of a day: Enter reprint, F4 edit (owner PIN), Del cancel (owner PIN, stock back) |
| F7 | print the last bill again (second print says DUPLICATE COPY) |
| F9 | discount: % and/or Rs, Enter goes on to payment |
| Esc | closes the list / drops what is half typed / clears the bill |

The bill prints when saved (setting `print_on_save` = 1; 0 = only F7, like vvmbill).
Printer: setting `printer_name` (empty = Windows default), roll width `receipt_width_mm` (80 or 58).

## Purchase keys (F10 in billing; a window of its own, billing goes on)

| Key | Does |
|---|---|
| Supplier, invoice no, date, note | Enter moves on; a new supplier name is added when saved |
| Code, Enter | barcode, PLU, or letters = item search. Comes with the last MRP, selling price and cost; cursor in Qty |
| Qty, Enter > Cost, Enter | next item. `12+12` adds. Loose items are plain kg here: `50` = a 50 kg sack, `500g` = 500 g |
| ← → | every box of the line: Qty, MRP, Sell, Cost, Value, Expiry, Batch |
| MRP | a new MRP on the pack: an item sold at MRP follows it; selling price is never above MRP |
| Value | the amount on the supplier's bill: the cost per unit is worked back from it |
| Expiry | `03/27` = 31-03-2027, `15-03-2027` = that day. Red when within `expiry_alert_days` |
| unknown barcode / name | New item box (name, brand, pack size, GST, HSN, loose, PLU, pack of N); then MRP > Sell > Cost > Qty |
| same item again | adds to its line |
| Del | removes the line |
| F8 / Ctrl+S | save: paid by CREDIT (needs the supplier) / CASH / UPI |
| F2 | past purchases with their lines (view only) |

Same item, MRP, selling price, expiry and batch no as a live batch: that batch is topped up (cost
becomes the new one), as the web app does. Anything different is a new batch. Not yet: supplier
payments / what we owe, purchase returns, editing a saved purchase.

## What the WinForms app adds to pos.db

Only new tables (`customers`, `sale_payments`, `sale_log`, `purchase_info`) and two settings, so the web app
keeps working on the same file. Split payments are one `sale_payments` row per mode;
`sales.payment_mode` says CASH / UPI / CARD / CREDIT, or SPLIT. Bills made by the web app
have no `sale_payments` rows and are read from `sales.payment_mode`. Bill numbers stay the
web app's series (`B000123`).

## Build and run (on the shop PC)

1. Open PowerShell in `D:\VSVBILL\Grocery-POS\winforms`.
2. `dotnet build GroceryPOS.slnx`
3. `dotnet test GroceryPOS.slnx`  (all must pass)
4. `dotnet run --project src\GroceryPOS.App`

Screen check (never touches the shop's pos.db): `GroceryPOS.App.exe --check <empty folder>`
makes a throwaway pos.db there, drives the billing keys, and writes `check.log`
(ends `ALL OK`) plus screenshots of billing, payment, bills and the receipt.

| Folder | What |
|---|---|
| src\GroceryPOS.Core | Database, barcode, money and service rules (no screens) |
| src\GroceryPOS.App | The WinForms screens |
| tests\GroceryPOS.Tests | xUnit tests for the rules |
