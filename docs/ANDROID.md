# VSV Bill — Android app

The app bills on a phone using the **shop PC's** Grocery POS over the shop Wi-Fi.
The phone keeps no data of its own: items, batch MRPs, stock and bills all live in the PC
database, so the counter and the phone never disagree.

What it does
- 📷 Camera barcode scanning (Google code scanner, no camera permission needed).
- Same rules as the counter: the MRP picker when batches have different MRPs, the EAN check
  digit (misreads are refused), PLU codes ask for the weight, scale labels starting with 2 carry it.
- The price can never go above MRP (the PC refuses the bill).
- Save the bill as Cash / UPI / Card. For UPI the phone shows the payment QR for the customer.
- **Today** button opens the owner view (sales, alerts, recent bills).
- Bills from the phone show as customer "Phone" and can be reprinted on the PC.

Security: the app asks for the owner PIN. The PC only lets other devices reach `/m`,
`/owner` and the PIN-protected `/api/owner/` API. Turn phone billing off in
**Settings → Android app can make bills**.

## How the app is built
- Code: `android/` (Java, one screen: a WebView on `http://<PC>:8765/m` plus the camera scanner).
- The screens themselves are `static/mobile.html` on the PC, so screen changes reach the phone
  when the PC is updated, without reinstalling the app.
- GitHub Actions → **Android app** builds `VSV-Bill-x.y.z.apk`. A `v*` tag also attaches it to the
  GitHub Release next to the Windows installer.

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
