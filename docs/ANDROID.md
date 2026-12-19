# VSV Bill — Android app

The app bills on a phone **with or without the shop PC**. It keeps a copy of the items, barcodes and batch MRPs
from the PC (VSV Bill on Windows, port 8765), so it can scan and bill anywhere in the shop even when the PC is off
or out of Wi-Fi reach. Bills and new items wait on the phone and go to the PC as soon as it can be reached (every
30 seconds, right after each bill, or Menu → Sync now). Then a fresh copy of the items comes back.

What it does
- 📷 Camera barcode scanning built into the app (ZXing): no internet and no Google download needed.
  The first scan asks to allow the camera.
- Same rules as the counter: the MRP picker when batches have different MRPs, the EAN check digit (misreads are
  refused), PLU codes ask for the weight, scale labels starting with 21-29 carry it.
- Never above MRP: the phone refuses it, and the PC checks again. A synced line must use an MRP the item's batch
  has (or had before a change in Items F5); otherwise the PC refuses that bill and the phone shows why.
- **New item** (or scan an unknown barcode): name, barcode or PLU, MRP, selling price, purchase price, loose by
  weight. It can be billed at once; on sync the PC makes the item, or joins it to an item with the same barcode.
- Save the bill as Cash / UPI / Card. For UPI the phone draws the payment QR itself (works offline).
- Bills show on the phone as M0001, M0002 ...; on the PC they get a normal bill number, customer "Phone", the time
  they were made on the phone, and an "offline M0001" note in the bill log.
- Stock: an offline bill is a sale that already happened, so the PC saves it even if it takes stock below 0.
- **Menu → Bills on this phone** lists what is waiting, what the PC refused (with the reason), and the PC bill
  numbers of synced bills. **Menu → Today** opens the owner view from the PC.

Security: the owner PIN is asked once, with the PC address, and kept on the phone for syncing. Turn phone billing
off on the PC in Settings (F12): the phone then keeps its bills until it is turned on again.

## Version check (PC and phone)
The PC (`PhoneServer.SyncProtocol`) and the app (`Compat.APP_PROTOCOL`) carry a number for the sync messages. Before each
sync the app reads the PC's numbers. If the app is older than `PhoneServer.MinPhoneProtocol` it shows "Please update the
app", and the PC also refuses it (426). If the PC is older than `Compat.MIN_PC` it asks to update the PC. Billing goes on
and the bills wait on the phone. App 0.4.0 sends no number and counts as 1.
When the sync messages change: add 1 on both sides; raise the minimum only when old ones can no longer work.

## How the app is built
- Code: `android/` (Java). The billing screen is `android/app/src/main/assets/app/index.html` inside the app, so
  screen changes need a new app version. `Store.java` keeps catalog.json and queue.json; `Net.java` talks to the
  PC over the Wi-Fi network itself (the PC hotspot has no internet, so Android might otherwise use mobile data).
- PC side: `/api/sync/catalog` and `/api/sync/push` in `winforms/src/GroceryPOS.Core/PhoneSync.cs` (branch winforms).
- GitHub Actions → **Android app** builds `VSV-Bill-x.y.z.apk` and `.aab`. A `v*` tag attaches them to the GitHub
  Release; "Run workflow" with a version (for example 0.4.0) builds a Play version from any branch.

## Signing key (set once)
Every APK must be signed with the same key or the phone refuses the update.
Add two repository secrets (GitHub → repo → Settings → Secrets and variables → Actions →
New repository secret): `ANDROID_KEYSTORE_B64` and `ANDROID_KEYSTORE_PASSWORD`.
Without them the build still works but uses a throwaway key (testing only).
Keep a copy of the key file somewhere safe; losing it means uninstalling and reinstalling the app.

## Google Play
Publish from the vvmsweetshop Play developer account, starting with the **Internal testing** track.
Upload `VSV-Bill-x.y.z.aab` from the GitHub Release (it must be signed with the key above, which becomes
the Play *upload key*; Play App Signing signs the final app). Play needs targetSdk 36 (Android 16) from
31 Aug 2026; the app targets 36. Store text, graphics and Data safety answers: the "VSV Bill Play Store
listing" doc in the project.
