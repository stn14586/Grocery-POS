package com.vsv.bill;

import android.app.Activity;
import android.content.ActivityNotFoundException;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.graphics.Bitmap;
import android.graphics.Color;
import android.graphics.Typeface;
import android.media.AudioManager;
import android.media.ToneGenerator;
import android.net.ConnectivityManager;
import android.net.LinkAddress;
import android.net.LinkProperties;
import android.net.Network;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.os.VibrationEffect;
import android.os.Vibrator;
import android.speech.RecognizerIntent;
import android.text.InputType;
import android.util.Base64;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.view.WindowManager;
import android.webkit.JavascriptInterface;
import android.webkit.WebChromeClient;
import android.webkit.WebResourceError;
import android.webkit.WebResourceRequest;
import android.webkit.WebSettings;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import android.widget.Button;
import android.widget.EditText;
import android.widget.FrameLayout;
import android.widget.LinearLayout;
import android.widget.ProgressBar;
import android.widget.ScrollView;
import android.widget.TextView;
import android.window.OnBackInvokedDispatcher;

import com.google.zxing.BarcodeFormat;
import com.google.zxing.client.android.Intents;
import com.journeyapps.barcodescanner.BarcodeEncoder;
import com.journeyapps.barcodescanner.ScanIntentResult;
import com.journeyapps.barcodescanner.ScanOptions;

import org.json.JSONObject;

import java.io.ByteArrayOutputStream;
import java.net.Inet4Address;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.concurrent.atomic.AtomicInteger;

/**
 * VSV Bill: the shop's billing screen on an Android phone, working with or without the shop PC.
 *
 * The billing screen is inside the app (assets/app/index.html), with a copy of the items, barcodes and batch MRPs
 * from the PC (Store). Bills and new items made on the phone wait in a queue and go to the PC whenever it can be
 * reached on the Wi-Fi (every 30 seconds, after each bill, or Sync now); then a fresh copy of the items comes back.
 * The PC saves them with the same MRP, batch and stock rules as its own counter.
 * The barcode scanner (ZXing) is in the app too, so it works with no internet and no Google download.
 */
public class MainActivity extends Activity {
    static final int PORT = 8765;
    static final String PREFS = "vsv";
    static final String KEY_SERVER = "server";
    static final String KEY_PIN = "pin";
    static final String APP_URL = "file:///android_asset/app/index.html";
    private static final int REQ_SPEECH = 41;
    private static final int REQ_SCAN = 42;
    private static final long AUTO_SYNC_MS = 30_000;
    private static final long CATALOG_STALE_MS = 10 * 60_000;

    private final Handler ui = new Handler(Looper.getMainLooper());
    private final ExecutorService io = Executors.newCachedThreadPool();
    private final ExecutorService syncer = Executors.newSingleThreadExecutor();
    private final AtomicBoolean syncing = new AtomicBoolean(false);
    private FrameLayout root;
    private WebView web;
    private ToneGenerator tone;
    private Store store;
    private Net net;
    private boolean resumed;
    private long lastCatalogMs;
    private volatile String online = "unknown";      // "yes", "no", "unknown"
    private volatile String syncError = "";
    private volatile String update = Compat.OK;       // "app" / "pc": that side must be updated before they can sync
    private volatile String lastSync = "";

    @Override
    protected void onCreate(Bundle state) {
        super.onCreate(state);
        getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        store = new Store(this, prefs());
        net = new Net(this);
        lastSync = prefs().getString("catalog_at", "");
        root = new FrameLayout(this);
        // Android 15 draws apps under the status and navigation bars: keep content clear of them.
        root.setOnApplyWindowInsetsListener((v, insets) -> {
            v.setPadding(insets.getSystemWindowInsetLeft(), insets.getSystemWindowInsetTop(),
                    insets.getSystemWindowInsetRight(), insets.getSystemWindowInsetBottom());
            return insets;
        });
        root.setBackgroundColor(Color.parseColor("#0F5132"));
        setContentView(root);
        if (Build.VERSION.SDK_INT >= 33) {
            getOnBackInvokedDispatcher().registerOnBackInvokedCallback(
                    OnBackInvokedDispatcher.PRIORITY_DEFAULT, this::handleBack);
        }
        if (prefs().getString(KEY_SERVER, "").isEmpty() || !store.hasCatalog()) showSetup(null);
        else showApp();
    }

    private SharedPreferences prefs() {
        return getSharedPreferences(PREFS, MODE_PRIVATE);
    }

    @Override
    protected void onResume() {
        super.onResume();
        resumed = true;
        ui.removeCallbacks(autoSync);
        ui.postDelayed(autoSync, 1500);
    }

    @Override
    protected void onPause() {
        resumed = false;
        ui.removeCallbacks(autoSync);
        super.onPause();
    }

    /** Every 30 s while the app is open: send waiting bills, and refresh the item copy when it is 10 minutes old. */
    private final Runnable autoSync = new Runnable() {
        @Override
        public void run() {
            if (!resumed) return;
            boolean stale = System.currentTimeMillis() - lastCatalogMs > CATALOG_STALE_MS;
            if (web != null && (store.pendingBills() + store.pendingItems() > 0 || stale)) sync(false);
            ui.postDelayed(this, AUTO_SYNC_MS);
        }
    };

    // ------------------------------------------------------------------ setup screen
    private void showSetup(String message) {
        if (web != null) {
            web.destroy();
            web = null;
        }
        root.removeAllViews();
        ScrollView scroll = new ScrollView(this);
        scroll.setBackgroundColor(Color.parseColor("#EEF1EC"));
        LinearLayout box = new LinearLayout(this);
        box.setOrientation(LinearLayout.VERTICAL);
        int pad = dp(22);
        box.setPadding(pad, pad, pad, pad);
        scroll.addView(box);

        TextView title = text("VSV Bill", 28);
        title.setTypeface(Typeface.DEFAULT_BOLD);
        title.setTextColor(Color.parseColor("#0F5132"));
        box.addView(title);
        box.addView(text("Connect to the shop PC once", 18));
        box.addView(text("1. Connect this phone to the shop Wi-Fi or the PC hotspot.\n"
                + "2. Open VSV Bill on the shop PC. Settings (F12) shows the phone address, like 192.168.137.1:8765.\n"
                + "3. Type that address and the owner PIN below, then tap Connect.\n"
                + "After this the phone bills on its own and sends the bills when it is back near the PC.", 15));

        TextView status = text(message == null ? "" : message, 15);
        status.setTextColor(Color.parseColor("#B42318"));

        EditText addr = new EditText(this);
        addr.setHint("192.168.137.1:8765");
        addr.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_URI);
        addr.setTextSize(22);
        addr.setSingleLine(true);
        addr.setText(prefs().getString(KEY_SERVER, ""));
        box.addView(addr, matchWrap(dp(14)));

        EditText pin = new EditText(this);
        pin.setHint("Owner PIN");
        pin.setInputType(InputType.TYPE_CLASS_NUMBER | InputType.TYPE_NUMBER_VARIATION_PASSWORD);
        pin.setTextSize(22);
        pin.setSingleLine(true);
        pin.setText(prefs().getString(KEY_PIN, ""));
        box.addView(pin, matchWrap(dp(8)));

        ProgressBar spin = new ProgressBar(this);
        spin.setVisibility(View.GONE);

        Button connect = button("Connect", true);
        Button find = button("Find PC on Wi-Fi", false);
        box.addView(connect, matchWrap(dp(10)));
        box.addView(find, matchWrap(dp(8)));
        if (store.hasCatalog() && !prefs().getString(KEY_SERVER, "").isEmpty()) {
            Button back = button("Back to billing (keep the old settings)", false);
            back.setOnClickListener(v -> showApp());
            box.addView(back, matchWrap(dp(8)));
        }
        box.addView(spin, matchWrap(dp(10)));
        box.addView(status, matchWrap(dp(8)));

        connect.setOnClickListener(v -> {
            String server = normalise(addr.getText().toString());
            String p = pin.getText().toString().trim();
            if (server.isEmpty()) {
                status.setText("Type the PC address first.");
                return;
            }
            status.setTextColor(Color.parseColor("#66706A"));
            status.setText("Checking " + server + " …");
            spin.setVisibility(View.VISIBLE);
            connect.setEnabled(false);
            io.execute(() -> {
                String err = null;
                try {
                    JSONObject pc = net.version(server, 3000);
                    if (pc == null) {
                        err = "No VSV Bill at " + server + ". Is the PC on, VSV Bill open, and the phone on the shop Wi-Fi or PC hotspot?";
                    } else if (!Compat.OK.equals(Net.compat(pc))) {
                        err = Compat.message(Net.compat(pc));
                    } else {
                        String cat = net.call(server, "/api/sync/catalog", p, null, 20000);
                        new JSONObject(cat);   // must be a catalog
                        store.saveCatalog(cat);
                    }
                } catch (Net.HttpError e) {
                    err = e.code == 401 ? "Wrong PIN. Use the owner PIN set on the shop PC."
                            : e.code == 404 ? "The PC's VSV Bill is too old for offline billing. Update VSV Bill on the PC (Update & Run icon), then try again."
                            : e.getMessage();
                } catch (Exception e) {
                    err = "Could not read the items from the PC: " + e.getMessage();
                }
                String error = err;
                ui.post(() -> {
                    spin.setVisibility(View.GONE);
                    connect.setEnabled(true);
                    if (error == null) {
                        prefs().edit().putString(KEY_SERVER, server).putString(KEY_PIN, p).apply();
                        lastCatalogMs = System.currentTimeMillis();
                        lastSync = Store.now();
                        online = "yes";
                        syncError = "";
                        update = Compat.OK;
                        showApp();
                    } else {
                        status.setTextColor(Color.parseColor("#B42318"));
                        status.setText(error);
                    }
                });
            });
        });

        find.setOnClickListener(v -> {
            String prefix = wifiPrefix();
            if (prefix == null) {
                status.setText("This phone is not on Wi-Fi. Connect to the shop Wi-Fi or the PC hotspot first.");
                return;
            }
            status.setTextColor(Color.parseColor("#66706A"));
            status.setText("Looking for the shop PC on " + prefix + "* …");
            spin.setVisibility(View.VISIBLE);
            find.setEnabled(false);
            scanSubnet(prefix, found -> {
                spin.setVisibility(View.GONE);
                find.setEnabled(true);
                if (found != null) {
                    addr.setText(found);
                    status.setText("Found the shop PC at " + found + ". Type the PIN and tap Connect.");
                } else {
                    status.setTextColor(Color.parseColor("#B42318"));
                    status.setText("Could not find it. Check VSV Bill is open on the PC, then type the address from PC Settings (F12).");
                }
            });
        });
        root.addView(scroll);
    }

    /** "192.168.1.10" or "http://192.168.1.10:8765/" -> "192.168.1.10:8765". */
    static String normalise(String s) {
        s = s.trim().replaceFirst("^https?://", "");
        int slash = s.indexOf('/');
        if (slash >= 0) s = s.substring(0, slash);
        if (s.isEmpty()) return s;
        if (!s.contains(":")) s = s + ":" + PORT;
        return s;
    }

    /** "192.168.1." for the phone's Wi-Fi network, or null when not on Wi-Fi/LAN. */
    private String wifiPrefix() {
        ConnectivityManager cm = (ConnectivityManager) getSystemService(Context.CONNECTIVITY_SERVICE);
        Network n = net.lan();
        if (n == null) n = cm.getActiveNetwork();
        LinkProperties lp = n == null ? null : cm.getLinkProperties(n);
        if (lp == null) return null;
        for (LinkAddress la : lp.getLinkAddresses()) {
            if (la.getAddress() instanceof Inet4Address && !la.getAddress().isLoopbackAddress()
                    && la.getAddress().isSiteLocalAddress()) {
                String ip = la.getAddress().getHostAddress();
                return ip.substring(0, ip.lastIndexOf('.') + 1);
            }
        }
        return null;
    }

    interface Found {
        void done(String server);
    }

    /** Try every address .1 to .254 on port 8765 at the same time; report the first PC found. */
    private void scanSubnet(String prefix, Found cb) {
        ExecutorService pool = Executors.newFixedThreadPool(48);
        AtomicBoolean reported = new AtomicBoolean(false);
        AtomicInteger left = new AtomicInteger(254);
        for (int i = 1; i <= 254; i++) {
            String server = prefix + i + ":" + PORT;
            pool.execute(() -> {
                boolean ok = !reported.get() && net.isPos(server, 700);
                if (ok && reported.compareAndSet(false, true)) ui.post(() -> cb.done(server));
                if (left.decrementAndGet() == 0 && reported.compareAndSet(false, true)) ui.post(() -> cb.done(null));
            });
        }
        pool.shutdown();
    }

    // ------------------------------------------------------------------ billing screen (in the app)
    @SuppressWarnings("SetJavaScriptEnabled")
    private void showApp() {
        root.removeAllViews();
        web = new WebView(this);
        WebSettings s = web.getSettings();
        s.setJavaScriptEnabled(true);
        s.setDomStorageEnabled(true);
        s.setCacheMode(WebSettings.LOAD_NO_CACHE);
        web.addJavascriptInterface(new Bridge(), "VSVAndroid");
        web.setWebChromeClient(new WebChromeClient());
        web.setWebViewClient(new WebViewClient() {
            @Override
            public boolean shouldOverrideUrlLoading(WebView view, WebResourceRequest req) {
                // Only the app's own page and the PC's owner page (Today) open here.
                String url = req.getUrl().toString();
                String server = prefs().getString(KEY_SERVER, "");
                return !(url.startsWith("file:///android_asset/") || server.equals(req.getUrl().getAuthority()));
            }

            @Override
            public void onReceivedError(WebView view, WebResourceRequest req, WebResourceError err) {
                // The PC's Today page could not open: back to billing, which works offline.
                if (req.isForMainFrame() && !req.getUrl().toString().startsWith("file:")) {
                    view.loadUrl(APP_URL);
                    ui.postDelayed(() -> js("toast", "Cannot reach the shop PC for Today. Billing still works."), 800);
                }
            }
        });
        root.addView(web, new ViewGroup.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
        web.loadUrl(APP_URL);
    }

    // ------------------------------------------------------------------ sync
    /** Send the queue, then fetch a fresh item copy. Runs one at a time; tells the page with onSync(status). */
    private void sync(boolean manual) {
        if (!syncing.compareAndSet(false, true)) {
            if (manual) js("toast", "Sync is already running…");
            return;
        }
        syncer.execute(() -> {
            String server = prefs().getString(KEY_SERVER, "");
            String pin = prefs().getString(KEY_PIN, "");
            boolean changed = false;
            try {
                JSONObject v = net.version(server, 2500);
                if (v == null) {
                    online = "no";
                } else if (!Compat.OK.equals(Net.compat(v))) {
                    // Versions do not match: send nothing. Bills stay on the phone and go after the update.
                    online = "yes";
                    update = Net.compat(v);
                    syncError = Compat.message(update);
                } else {
                    online = "yes";
                    update = Compat.OK;
                    syncError = "";
                    if (store.pendingBills() + store.pendingItems() > 0) {
                        String ans = net.call(server, "/api/sync/push", pin, store.pushBody().toString(), 30000);
                        store.applyPush(new JSONObject(ans));
                        changed = true;
                    }
                    String cat = net.call(server, "/api/sync/catalog", pin, null, 20000);
                    new JSONObject(cat);
                    store.saveCatalog(cat);
                    lastCatalogMs = System.currentTimeMillis();
                    lastSync = Store.now();
                    changed = true;
                }
            } catch (Net.HttpError e) {
                if (e.code == 426) update = Compat.UPDATE_APP;
                syncError = e.code == 401 ? "PIN changed on the PC: open Menu → PC address & PIN"
                        : e.code == 404 ? "Update VSV Bill on the PC for offline billing"
                        : e.getMessage();
            } catch (Exception e) {
                online = "no";
            } finally {
                syncing.set(false);
            }
            boolean reload = changed;
            ui.post(() -> js("onSync", status(reload, manual)));
        });
    }

    private String status(boolean reload, boolean manual) {
        try {
            JSONObject o = new JSONObject();
            o.put("server", prefs().getString(KEY_SERVER, ""));
            o.put("online", online);
            o.put("syncing", syncing.get());
            o.put("error", syncError);
            o.put("update", update);
            o.put("last_sync", lastSync);
            o.put("bills", store.pendingBills());
            o.put("items", store.pendingItems());
            o.put("failed", store.failed());
            o.put("reload", reload);
            o.put("manual", manual);
            return o.toString();
        } catch (Exception e) {
            return "{}";
        }
    }

    /** Called from the billing page as window.VSVAndroid.* (strings only: JSON in, JSON out). */
    class Bridge {
        @JavascriptInterface
        public String catalog() {
            return store.catalogText();
        }

        @JavascriptInterface
        public String queue() {
            return store.queueText();
        }

        @JavascriptInterface
        public String status() {
            return MainActivity.this.status(false, false);
        }

        /** A finished bill: saved on the phone first, then sent to the PC if it is in reach. Returns the saved bill. */
        @JavascriptInterface
        public String addBill(String json) {
            try {
                JSONObject b = store.addBill(new JSONObject(json));
                ui.post(() -> sync(false));
                return b.toString();
            } catch (Exception e) {
                return "{\"error\":" + JSONObject.quote("Could not save the bill on the phone: " + e.getMessage()) + "}";
            }
        }

        @JavascriptInterface
        public String addItem(String json) {
            try {
                JSONObject it = store.addItem(new JSONObject(json));
                ui.post(() -> sync(false));
                return it.toString();
            } catch (Exception e) {
                return "{\"error\":" + JSONObject.quote("Could not save the item on the phone: " + e.getMessage()) + "}";
            }
        }

        @JavascriptInterface
        public boolean remove(String uid) {
            try {
                return store.remove(uid);
            } catch (Exception e) {
                return false;
            }
        }

        @JavascriptInterface
        public void syncNow() {
            ui.post(() -> sync(true));
        }

        /** A UPI payment QR as a PNG data: URL, made on the phone (works offline). */
        @JavascriptInterface
        public String qr(String text) {
            try {
                Bitmap bmp = new BarcodeEncoder().encodeBitmap(text, BarcodeFormat.QR_CODE, 600, 600);
                ByteArrayOutputStream out = new ByteArrayOutputStream();
                bmp.compress(Bitmap.CompressFormat.PNG, 100, out);
                return "data:image/png;base64," + Base64.encodeToString(out.toByteArray(), Base64.NO_WRAP);
            } catch (Exception e) {
                return "";
            }
        }

        @JavascriptInterface
        public void scan() {
            ui.post(MainActivity.this::startScanner);
        }

        /** Free voice input: the phone's own Google speech recognition, no Cloud key. */
        @JavascriptInterface
        public void listen(String prompt) {
            ui.post(() -> startListening(prompt));
        }

        @JavascriptInterface
        public void beep() {
            ui.post(() -> {
                try {
                    if (tone == null) tone = new ToneGenerator(AudioManager.STREAM_NOTIFICATION, 80);
                    tone.startTone(ToneGenerator.TONE_PROP_BEEP, 120);
                } catch (RuntimeException ignored) {
                }
            });
        }

        @JavascriptInterface
        public void vibrate() {
            Vibrator v = (Vibrator) getSystemService(Context.VIBRATOR_SERVICE);
            if (v != null) v.vibrate(VibrationEffect.createOneShot(250, VibrationEffect.DEFAULT_AMPLITUDE));
        }

        /** The PC's Today page (needs the PC). */
        @JavascriptInterface
        public void openOwner() {
            ui.post(() -> {
                if (web != null) web.loadUrl("http://" + prefs().getString(KEY_SERVER, "") + "/owner");
            });
        }

        @JavascriptInterface
        public void changeServer() {
            ui.post(() -> showSetup(null));
        }

        @JavascriptInterface
        public String server() {
            return prefs().getString(KEY_SERVER, "");
        }

        @JavascriptInterface
        public String appVersion() {
            try {
                return getPackageManager().getPackageInfo(getPackageName(), 0).versionName;
            } catch (Exception e) {
                return "";
            }
        }
    }

    // ------------------------------------------------------------------ camera scanner (ZXing, in the app)
    private void startScanner() {
        ScanOptions o = new ScanOptions();
        o.setDesiredBarcodeFormats(Arrays.asList("EAN_13", "EAN_8", "UPC_A", "UPC_E", "CODE_128", "CODE_39", "ITF"));
        o.setPrompt("Point the camera at the barcode");
        o.setBeepEnabled(false);              // the page beeps once the item is found
        o.setOrientationLocked(false);
        o.setBarcodeImageEnabled(false);
        try {
            startActivityForResult(o.createScanIntent(this), REQ_SCAN);
        } catch (ActivityNotFoundException e) {
            js("onNativeScanError", "Camera scanner could not start: " + e.getMessage());
        }
    }

    private void startListening(String prompt) {
        Intent i = new Intent(RecognizerIntent.ACTION_RECOGNIZE_SPEECH);
        i.putExtra(RecognizerIntent.EXTRA_LANGUAGE_MODEL, RecognizerIntent.LANGUAGE_MODEL_FREE_FORM);
        // Indian English: item names in the shop list are typed in English letters.
        i.putExtra(RecognizerIntent.EXTRA_LANGUAGE, "en-IN");
        i.putExtra(RecognizerIntent.EXTRA_MAX_RESULTS, 1);
        i.putExtra(RecognizerIntent.EXTRA_PROMPT, prompt == null || prompt.isEmpty() ? "Say the item name" : prompt);
        try {
            startActivityForResult(i, REQ_SPEECH);
        } catch (ActivityNotFoundException e) {
            js("onNativeSpeechError", "Voice input is not available. Install or update the Google app from Play Store.");
        }
    }

    @Override
    @SuppressWarnings("deprecation")
    protected void onActivityResult(int requestCode, int resultCode, Intent data) {
        super.onActivityResult(requestCode, resultCode, data);
        if (requestCode == REQ_SCAN) {
            ScanIntentResult r = ScanIntentResult.parseActivityResult(resultCode, data);
            // Barcodes stay text: leading zeros matter. The page checks the EAN check digit.
            if (r.getContents() != null) js("onNativeScan", r.getContents());
            else if (data != null && data.hasExtra(Intents.Scan.MISSING_CAMERA_PERMISSION))
                js("onNativeScanError", "Allow the camera for VSV Bill (phone Settings → Apps → VSV Bill → Permissions).");
            return;
        }
        if (requestCode != REQ_SPEECH || resultCode != RESULT_OK || data == null) return;
        ArrayList<String> said = data.getStringArrayListExtra(RecognizerIntent.EXTRA_RESULTS);
        if (said != null && !said.isEmpty() && said.get(0) != null) js("onNativeSpeech", said.get(0));
    }

    /** Call window.fn("arg") on the billing page, if the page has it. */
    private void js(String fn, String arg) {
        if (web != null) web.evaluateJavascript("window." + fn + " && window." + fn + "(" + JSONObject.quote(arg) + ")", null);
    }

    /** Back: leave the PC's Today page, else let the page close its open box, else leave the app. */
    private void handleBack() {
        if (web == null) {
            if (store.hasCatalog() && !prefs().getString(KEY_SERVER, "").isEmpty()) showApp();
            else finish();
            return;
        }
        String url = web.getUrl();
        if (url != null && !url.startsWith("file:")) {
            web.loadUrl(APP_URL);
            return;
        }
        web.evaluateJavascript("window.onBack ? window.onBack() : false", r -> {
            if (!"true".equals(r)) finish();
        });
    }

    @Override
    @SuppressWarnings("deprecation")
    public void onBackPressed() {
        handleBack();
    }

    @Override
    protected void onDestroy() {
        if (tone != null) tone.release();
        io.shutdownNow();
        syncer.shutdownNow();
        super.onDestroy();
    }

    // ------------------------------------------------------------------ small view helpers
    private int dp(int v) {
        return Math.round(v * getResources().getDisplayMetrics().density);
    }

    private TextView text(String s, int sp) {
        TextView t = new TextView(this);
        t.setText(s);
        t.setTextSize(sp);
        t.setTextColor(Color.parseColor("#1D2320"));
        t.setPadding(0, dp(6), 0, dp(6));
        return t;
    }

    private Button button(String label, boolean primary) {
        Button b = new Button(this);
        b.setText(label);
        b.setTextSize(18);
        b.setAllCaps(false);
        if (primary) {
            b.setBackgroundColor(Color.parseColor("#146C43"));
            b.setTextColor(Color.WHITE);
        }
        b.setGravity(Gravity.CENTER);
        return b;
    }

    private LinearLayout.LayoutParams matchWrap(int top) {
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        lp.topMargin = top;
        return lp;
    }
}
