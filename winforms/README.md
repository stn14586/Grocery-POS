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
| Credit bills (F11) | **Done 17-12-2026**: who owes, account with running balance, cash / UPI payments, write-off (owner PIN), mobile, WhatsApp reminder text |
| Items & stock (F5) | **Done 17-12-2026**: find, item details, barcodes, price / stock corrections (logged, owner PIN), low stock, hide items |
| Settings (F12) | **Done 17-12-2026**: shop details, printer + test print, paper width, print on save, stock rules, owner PIN, backup copy |
| Expenses (F3) | **Done 17-12-2026**: heads that narrow as you type, cash / UPI, one line per head, change / delete (owner PIN after 10 minutes, logged), earlier days, the day's drawer cash |
| Reports, owner phone view | not yet (the web app had them) |

The web app is no longer installed (17-12-2026); reports and the owner's phone view have no screen here yet.

## Billing keys (vvmbill's flow)

Everything is typed into the grid; the yellow new row is always last.

| Key | Does |
|---|---|
| Code, Enter | barcode, PLU or scale label. Letters = item search under the cell (↓ to choose, Enter to take). `3*code` = 3 of it |
| Qty, Enter | 1 is filled in and selected. Loose items: `250` = 250 g, `1.5` = 1.5 kg. Then the next new row |
| scan while in Qty | the waiting item is taken as 1 pack (a loose item as 1 kg) and the scanned item goes on the next row - the scanner never becomes a qty |
| F6 | voice search: say the item name into the headset mic; it comes up as if typed (one match = taken, more = the list). Listens only for your own item names, offline. F6 again stops |
| Google speech (Tamil + English) | with the shop's own Google Cloud API key in Settings (F12), both F6 keys record the name and Google writes it in Tamil or English (like Gboard voice typing). Tamil names print in Nirmala UI on the bill. Without a key: offline English item search; new names are typed |
| barcode or product code (1-6 digits) the shop does not have | a short New item box (a short number becomes the new item's product code): Name > MRP > Selling price (Enter = MRP) > Purchase price, Enter to the next, Enter on the last saves; F6 = say the name (needs the Google speech key). The name is suggested from the online lookup when listed. Then Qty 1. GST 5 %, by the piece: change in Items (F5) |
| item with no price yet | the same short box asks MRP, selling price and purchase price; stock starts at 0 until a Purchase is entered |
| same pack again | counted on its own line (no new row): the cursor goes to that line's Qty with the new total, so 4 scans show 4. Typing replaces the total, Enter = next item. Loose items never join: each weighing is its own line |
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


**Online lookup in the New item box.** A scanned barcode is looked up on Open Food Facts (free, no
account; only the barcode number is sent). If it is listed, the empty Name, Brand and Pack size boxes
are filled for you to check against the pack; what you typed is never changed. F6 tries again. Not
listed or no internet: type it as before. Many Indian products are listed, many are not. Settings (F12)
can turn it off.
## Credit bills keys (F11 in billing; a window of its own)

Credit is given in the payment window (F3 credit, F4 customer; a split can put part on credit).

| Key | Does |
|---|---|
| Find | name or mobile; ↓ into the list. "Only those who owe" hides settled customers |
| Enter on a customer | to Amount paid |
| F1 / F2 | paid by cash (goes INTO the drawer) / UPI (QR for the amount when `upi_id` is set) |
| Less | written off; asks the owner PIN. Not more than they owe |
| Enter | save the payment (asks to confirm) |
| Enter / double-click on a credit bill | shows the bill |
| F4 | mobile number (10 digits) |
| F6 | copies a reminder of what they owe, to paste in WhatsApp |
| Esc | close |

Owed = the credit part of their bills (cancelled bills drop out) - payments - write-offs.
A cancelled bill after a payment can leave a customer paid in advance (shown green).

## Items & stock keys (F5 in billing; a window of its own)

| Key | Does |
|---|---|
| Find | words of the name / brand, or a barcode / PLU; ↓ into the list, Enter to the details |
| F8 | save the item's details: name, brand, pack size, GST, HSN, PLU, loose, reorder level, Sold (untick = hidden from billing) |
| Barcodes | scan into the box, pack of N, Add (check digit checked, never another item's code); Del removes the picked one |
| Batches grid | type over MRP, Sell, Qty, Expiry, Live; never above MRP |
| F9 | save batch changes: asks a reason (needed for a stock correction); each change is logged (Change history) |
| F4 | new item (its price and stock come in through Purchase) |

Changes need the owner PIN once per window. "Bills at" is the price billing takes first (oldest live batch);
`+` means more prices are in stock and billing will ask.

## Settings (F12 in billing, owner PIN)

Shop name, address, phone, GSTIN, UPI ID, footer, bill prefix (printed on the bill); printer, paper width,
print on save, Test print (the last bill as DUPLICATE); expiry warning days, billing at zero stock;
new owner PIN (typed twice). "Backup copy of the data" saves a full copy of pos.db anywhere (a USB stick),
safe while billing goes on.

## Expenses keys (F3 in billing; a window of its own)

| Key | Does |
|---|---|
| For, Enter | type any part of the name: the list narrows, Enter takes the top one. A new name becomes a new head |
| Amount, Enter > Note, Enter | saves (today). F1 cash = out of the drawer, F2 UPI |
| F4 / double-click a line | change an entry (a head with more entries asks which); Esc cancels the change |
| Del | delete an entry |
| Day ◀ ▶ Today | look at an earlier day |

Changing or deleting is free for 10 minutes after saving; later it asks the owner PIN. The entry as it
was is kept in `expense_log`. The bottom line is the day's drawer: cash part of bills (cancelled bills
left out) + cash from credit customers - cash purchases - cash expenses, plus the opening cash.

## What the WinForms app adds to pos.db

Only new tables (`customers`, `sale_payments`, `sale_log`, `purchase_info`, `customer_payments`, `batch_changes`, `expense_heads`, `expenses`, `expense_log`) and two settings, so the web app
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
