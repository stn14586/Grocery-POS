# Grocery POS

Offline barcode billing for a single-counter grocery store, as a Windows desktop app
(C# WinForms, .NET 10, SQLite): billing with batch-wise MRP, purchase entry with expiry,
credit bills, GST thermal receipts with UPI QR.

Everything is in [winforms/](winforms/README.md).

The earlier Python web app (FastAPI + HTML) is on the `main` branch and in git history;
it is no longer installed on the shop PC. Its data file `%LOCALAPPDATA%\GroceryPOS\pos.db`
is the one the desktop app uses.
