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

## Build and run (on the shop PC)

1. Open PowerShell in `D:\VSVBILL\Grocery-POS\winforms`.
2. `dotnet build GroceryPOS.slnx`
3. `dotnet test GroceryPOS.slnx`  (all must pass)
4. `dotnet run --project src\GroceryPOS.App`

| Folder | What |
|---|---|
| src\GroceryPOS.Core | Database, barcode, money and service rules (no screens) |
| src\GroceryPOS.App | The WinForms screens |
| tests\GroceryPOS.Tests | xUnit tests for the rules |
