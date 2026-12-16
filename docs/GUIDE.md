# Developer guide — from cloud to the shop counter

## The workflow in one picture
```
 edit code (Claude / Codespaces / your PC)
        │  git push
        ▼
 GitHub repo ── Actions: tests run on every push
        │  git tag v0.2.0 && git push --tags
        ▼
 GitHub Release: GroceryPOS-Setup-0.2.0.exe   ◄── download on the shop PC, double-click
```

## 1. Test in the cloud (no install on your PC)
1. Open the repo on github.com → green **Code** button → **Codespaces** → **Create codespace on main**.
2. Wait ~2 minutes. The POS starts with demo data and opens in a browser tab
   (or open the **Ports** tab → 8765 → globe icon).
3. Try scanning by typing these codes into the billing box and pressing Enter:
   - `8906002082506` Sakthi Ragi (one price)
   - `8906038500180` Apoorva Rava (two MRPs → picker)
   - `101` loose toor dal (asks weight) · `2100101005008` scale label, 500 g
   - `3*8908001921879` three Karich Murich
4. Run tests: `pytest -q` in the Codespace terminal.

Personal GitHub accounts get free Codespaces hours each month; stop the codespace when done
(github.com/codespaces → ⋯ → Stop).

## 2. Run on your own PC (development)
```bat
git clone https://github.com/stn14586/grocery-pos
cd grocery-pos
pip install -r requirements.txt
python run.py --demo
```
Browser opens at http://localhost:8765. Data goes to `%LOCALAPPDATA%\GroceryPOS`.
Use `set POS_DATA_DIR=C:\pos-test` to keep test data separate.

## 2a. Quick updates on the shop PC (no installer)
The shop PC keeps a git checkout at `D:\VSVBILL\Grocery-POS` and runs the app straight from it.
It uses the same database as the installed app (`%LOCALAPPDATA%\GroceryPOS\pos.db`).

```
 change made (Claude in the cloud, or Claude on this PC)
        │  tests pass, git push to main
        ▼
 GitHub repo (main)
        │  double-click "Grocery POS - Update & Run" on the shop PC
        ▼
 git pull → database backup → app restarts with the new code
```

- **Update-And-Run.bat**: gets the latest `main` from GitHub, backs up the database to
  `%LOCALAPPDATA%\GroceryPOS\backups\pos-before-local-<date>.db`, stops the installed copy,
  and starts the app from source. Keep the black window open; closing it stops the app.
- **Run-Local.bat**: the same without getting new code (to test local edits).
- First run makes `.venv` and installs the packages (needs internet once).
- Needs Python 3.12 (per-user, `%LOCALAPPDATA%\Programs\Python\Python312`) and Git.
- To go back to the installed version: close the black window and open the normal
  Grocery POS shortcut. To undo a bad change, restore the newest `pos-before-local-*.db`.

GitHub releases (section 3) are still the way to install on another PC or ship a tested version.

## 3. Make an installer
- **Any time:** GitHub → Actions → **Build** → **Run workflow**. When it finishes, download
  `GroceryPOS-Setup-…` from the run's **Artifacts** section.
- **A release for the shop:** bump nothing by hand, just tag:
  ```bash
  git tag v0.1.0
  git push --tags
  ```
  About 5 minutes later, GitHub → **Releases** has `GroceryPOS-Setup-0.1.0.exe`.

## 4. Install at the shop
1. Download the setup .exe on the shop PC, double-click, Next → Next → Install.
   Tick **Start with Windows** and **Allow owner's phone**.
2. Settings page: shop name, address, GSTIN, UPI ID, paper width, change the owner PIN from 1234.
3. Printer: set the thermal printer as **Windows default printer**, paper size 80 mm (or 58 mm).
   For no print dialog, edit the desktop shortcut target to open Chrome/Edge in kiosk printing mode:
   `"C:\Program Files\Google\Chrome\Application\chrome.exe" --kiosk-printing --app=http://localhost:8765/`
4. Load items: Purchase screen → scan each product off the shelf → fill MRP, price, qty.
   Do the fast movers first (top ~150 items cover most bills); the rest get added at the counter
   via quick-add as customers bring them.
5. Owner phone: run `ipconfig` on the shop PC, note the IPv4 address (e.g. 192.168.1.20),
   open `http://192.168.1.20:8765/owner` on the phone, add to home screen.
   Give the shop PC a fixed IP in the router so this link never changes.

## 5. Update the shop later
Push changes → tag `v0.1.1` → download new setup on shop PC → run it. Bills and stock stay.

## 6. Where things are
| Path | What |
|---|---|
| `app/barcode.py` | EAN check digit, scale label parsing |
| `app/services.py` | scan, billing, purchase, reports — all business rules |
| `app/main.py` | API routes, receipt HTML, LAN guard |
| `app/db.py` | SQLite schema, settings defaults, daily backup |
| `static/*.html` | screens (billing, purchase, items, reports, settings, owner) |
| `installer/GroceryPOS.iss` | Windows installer script |
| `.github/workflows/build.yml` | tests + installer build |
| `.devcontainer/` | Codespaces cloud test setup |
