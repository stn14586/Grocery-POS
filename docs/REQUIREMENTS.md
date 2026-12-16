# Grocery POS — Requirements (v1)

**Client:** single-counter grocery / kirana store, Tamil Nadu
**Users:** cashier (billing PC), owner (billing PC + phone on shop Wi-Fi)
**Status:** v0.1.0 prototype built — all items below marked ✅ are working and tested.

## 1. Goals
1. Bill a customer in seconds by scanning the pack's printed barcode.
2. Never charge above the printed MRP, even when old and new stock overlap.
3. Know stock, expiry and daily sales without a register book.
4. Work fully offline. No monthly fee, no internet needed for billing.

## 2. Barcode handling
| # | Requirement | Status |
|---|---|---|
| B1 | Read EAN-13 / EAN-8 / UPC-A from any USB keyboard-wedge scanner | ✅ |
| B2 | Store barcodes as text (keep leading zeros) | ✅ |
| B3 | Validate check digit; a misread code says "scan again", it does not open quick-add | ✅ |
| B4 | One item can have many barcodes (single pack, multipack with pack quantity, new artwork) | ✅ |
| B5 | Loose items by PLU short code (e.g. `101` = toor dal), weight typed in kg or grams | ✅ |
| B6 | Weighing-scale labels `2x PPPPP WWWWW C` auto-read item + weight | ✅ |
| B7 | Unknown barcode at counter → quick-add item + price without leaving the bill | ✅ |
| B8 | Barcode does **not** carry price/size/expiry — these live in the item master and batches | by design |

## 3. Pricing & batches
| # | Requirement | Status |
|---|---|---|
| P1 | Price is stored per batch (MRP, selling price, cost, expiry, qty) | ✅ |
| P2 | Scan loads the price automatically when only one price is live | ✅ |
| P3 | Two live batches with different prices → picker shows MRP choices (keys 1/2) | ✅ |
| P4 | Picker lists oldest batch first (FIFO) | ✅ |
| P5 | Selling price above MRP is blocked everywhere (purchase, batch edit, billing) | ✅ |
| P6 | Batch retires from the picker when stock reaches zero, or manually | ✅ |

## 4. Billing
| # | Requirement | Status |
|---|---|---|
| S1 | Keyboard-first: scan box always focused; F2 search, F4 cash, F8 save & print | ✅ |
| S2 | `3*code` adds quantity 3; repeat scan increments quantity | ✅ |
| S3 | Edit qty or remove line before saving | ✅ |
| S4 | Bill discount (₹), auto round-off to nearest rupee | ✅ |
| S5 | Payment mode Cash / UPI / Card; change to return for cash | ✅ |
| S6 | Stock reduces on save; cancelling a bill returns stock | ✅ |
| S7 | Sequential bill numbers with configurable prefix | ✅ |

## 5. Receipt
| # | Requirement | Status |
|---|---|---|
| R1 | 58 mm or 80 mm thermal receipt via Windows printer driver | ✅ |
| R2 | Shop name, address, phone, GSTIN | ✅ |
| R3 | Per line: qty, MRP, rate, amount | ✅ |
| R4 | GST breakup by rate (taxable, CGST, SGST); prices GST-inclusive | ✅ |
| R5 | "You saved ₹x" (MRP − price + discount) | ✅ |
| R6 | UPI QR with exact amount on UPI bills | ✅ |
| R7 | Reprint any bill | ✅ |

## 6. Purchase (goods received)
| # | Requirement | Status |
|---|---|---|
| G1 | Supplier, invoice no, date | ✅ |
| G2 | Code → Enter adds the row with Qty 1 (cursor in Qty); Enter again → next item. MRP/price pre-filled from last batch; no cost entry (stock valued at selling price) | ✅ |
| G3 | Batch no, expiry, qty per line; new MRP creates new batch, same MRP tops up | ✅ |
| G4 | Create new item from the purchase screen | ✅ |

## 7. Reports & alerts
| # | Requirement | Status |
|---|---|---|
| A1 | Day summary: sales, bills, cash/UPI/card split, estimated gross profit | ✅ |
| A2 | Bill list with view / cancel; CSV export | ✅ |
| A3 | Item-wise sales for a date range; CSV export | ✅ |
| A4 | Low stock (≤ reorder level) | ✅ |
| A5 | Expiring within N days (setting), expired highlighted | ✅ |
| A6 | Stock list with stock value at cost | ✅ |

## 8. Owner phone view
| # | Requirement | Status |
|---|---|---|
| O1 | `http://<shop-PC-IP>:8765/owner` on shop Wi-Fi, PIN protected | ✅ |
| O2 | Today's sales, 7-day chart, alerts, top items, recent bills; refreshes every minute | ✅ |
| O3 | Other devices can open **only** the owner view (billing/settings locked to the shop PC) | ✅ |
| O4 | Viewing from outside the shop (mobile data) | v2 — via Tailscale (free) |

## 9. Data safety
| # | Requirement | Status |
|---|---|---|
| D1 | Single SQLite file in `%LOCALAPPDATA%\GroceryPOS` — survives reinstall/upgrade | ✅ |
| D2 | Automatic daily backup on start, last 30 kept | ✅ |
| D3 | "Download backup" button (copy to pen drive / Google Drive) | ✅ |

## 10. Install & update
| # | Requirement | Status |
|---|---|---|
| I1 | One `GroceryPOS-Setup-x.y.z.exe` built automatically by GitHub | ✅ |
| I2 | Desktop shortcut, optional start-with-Windows, optional firewall rule for phone | ✅ |
| I3 | Upgrade = run newer setup; data untouched | ✅ |
| I4 | Cloud test run in GitHub Codespaces with demo data | ✅ |

## 11. Hardware (client buys)
| Item | Suggested | Approx. ₹ |
|---|---|---|
| PC | Any Windows 10/11, 4 GB RAM | existing |
| Barcode scanner | 2D imager, USB (reads glossy/crinkled packs + QR) | 2,500–4,000 |
| Thermal printer | 80 mm USB with auto-cutter | 4,500–7,000 |
| Cash drawer (optional) | RJ11 to printer | 2,000–3,000 |

## 12. Not in v1 (candidate v2)
Customer credit (khata) · WhatsApp bill · GSTR-1 export · Tally export · multi-counter LAN · supplier payments · loyalty points · remote owner access · Tamil receipt.
