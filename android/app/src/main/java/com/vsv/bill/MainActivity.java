package com.vsv.bill;

import android.app.Activity;
import android.content.ActivityNotFoundException;
import android.content.Intent;
import android.content.Context;
import android.content.SharedPreferences;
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
import android.speech.RecognizerIntent;
import android.os.Vibrator;
import android.text.InputType;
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

import com.google.mlkit.vision.barcode.common.Barcode;
import com.google.mlkit.vision.codescanner.GmsBarcodeScanner;
import com.google.mlkit.vision.codescanner.GmsBarcodeScannerOptions;
import com.google.mlkit.vision.codescanner.GmsBarcodeScanning;

import org.json.JSONObject;

import java.io.InputStream;
import java.net.Inet4Address;
import java.net.HttpURLConnection;
import java.net.URL;
import java.util.ArrayList;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.concurrent.atomic.AtomicInteger;

/**
 * VSV Bill: the shop's billing screen on an Android phone.
 *
 * The phone does not keep its own data. It opens the phone billing page (/m) of the
 * Grocery POS running on the shop PC over the shop Wi-Fi, so items, batch MRPs, stock
 * and bills all stay in the one PC database. The app adds what a web page cannot do
 * well: the camera barcode scanner, a beep, and remembering the PC address.
 */
public class MainActivity extends Activity {
    static final int PORT = 8765;
    static final String PREFS = "vsv";
    static final String KEY_SERVER = "server";

    private final Handler ui = new Handler(Looper.getMainLooper());
    private final ExecutorService io = Executors.newCachedThreadPool();
    private FrameLayout root;
    private WebView web;
    private ToneGenerator tone;

    @Override
    protected void onCreate(Bundle state) {
        super.onCreate(state);
        getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        root = new FrameLayout(this);
        // Android 15 draws apps under the status and navigation bars: keep content clear of them.
        root.setOnApplyWindowInsetsListener((v, insets) -> {
            v.setPadding(insets.getSystemWindowInsetLeft(), insets.getSystemWindowInsetTop(),
                    insets.getSystemWindowInsetRight(), insets.getSystemWindowInsetBottom());
            return insets;
        });
        root.setBackgroundColor(Color.parseColor("#0F5132"));
        setContentView(root);
        // Android 13+ (and always on Android 16) delivers Back here instead of onBackPressed().
        if (Build.VERSION.SDK_INT >= 33) {
            getOnBackInvokedDispatcher().registerOnBackInvokedCallback(
                    OnBackInvokedDispatcher.PRIORITY_DEFAULT, this::handleBack);
        }
        String server = prefs().getString(KEY_SERVER, "");
        if (server.isEmpty()) showSetup(null);
        else showWeb(server);
    }

    private SharedPreferences prefs() {
        return getSharedPreferences(PREFS, MODE_PRIVATE);
    }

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
        box.addView(text("Connect to the shop PC", 18));
        box.addView(text("1. Connect this phone to the shop Wi-Fi.\n"
                + "2. On the shop PC open Grocery POS → Settings. It shows the PC address, like 192.168.1.10:8765.\n"
                + "3. Type that address below and tap Connect, or tap Find PC.", 15));

        TextView status = text(message == null ? "" : message, 15);
        status.setTextColor(Color.parseColor("#B42318"));

        EditText addr = new EditText(this);
        addr.setHint("192.168.1.10:8765");
        addr.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_URI);
        addr.setTextSize(22);
        addr.setSingleLine(true);
        addr.setText(prefs().getString(KEY_SERVER, ""));
        box.addView(addr, matchWrap(dp(14)));

        ProgressBar spin = new ProgressBar(this);
        spin.setVisibility(View.GONE);

        Button connect = button("Connect", true);
        Button find = button("Find PC on Wi-Fi", false);
        box.addView(connect, matchWrap(dp(10)));
        box.addView(find, matchWrap(dp(8)));
        box.addView(spin, matchWrap(dp(10)));
        box.addView(status, matchWrap(dp(8)));

        connect.setOnClickListener(v -> {
            String server = normalise(addr.getText().toString());
            if (server.isEmpty()) {
                status.setText("Type the PC address first.");
                return;
            }
            status.setText("Checking " + server + " …");
            spin.setVisibility(View.VISIBLE);
            io.execute(() -> {
                boolean ok = isPos(server, 3000);
                ui.post(() -> {
                    spin.setVisibility(View.GONE);
                    if (ok) {
                        prefs().edit().putString(KEY_SERVER, server).apply();
                        showWeb(server);
                    } else {
                        status.setText("No Grocery POS at " + server + ". Is the PC on, the POS open, and the phone on the shop Wi-Fi?");
                    }
                });
            });
        });

        find.setOnClickListener(v -> {
            String prefix = wifiPrefix();
            if (prefix == null) {
                status.setText("This phone is not on Wi-Fi. Connect to the shop Wi-Fi first.");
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
                    status.setText("Found the shop PC at " + found + ". Tap Connect.");
                } else {
                    status.setTextColor(Color.parseColor("#B42318"));
                    status.setText("Could not find it. Check the POS is open on the PC, then type the address from PC Settings.");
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

    /** True when the address answers like Grocery POS (GET /api/version). */
    static boolean isPos(String server, int timeoutMs) {
        HttpURLConnection c = null;
        try {
            c = (HttpURLConnection) new URL("http://" + server + "/api/version").openConnection();
            c.setConnectTimeout(timeoutMs);
            c.setReadTimeout(timeoutMs);
            if (c.getResponseCode() != 200) return false;
            try (InputStream in = c.getInputStream()) {
                byte[] buf = new byte[512];
                int n = in.read(buf);
                return n > 0 && new String(buf, 0, n).contains("version");
            }
        } catch (Exception e) {
            return false;
        } finally {
            if (c != null) c.disconnect();
        }
    }

    /** "192.168.1." for the phone's Wi-Fi network, or null when not on Wi-Fi/LAN. */
    private String wifiPrefix() {
        ConnectivityManager cm = (ConnectivityManager) getSystemService(Context.CONNECTIVITY_SERVICE);
        Network n = cm.getActiveNetwork();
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

    /** Try every address .1 to .254 on port 8765 at the same time; report the first POS found. */
    private void scanSubnet(String prefix, Found cb) {
        ExecutorService pool = Executors.newFixedThreadPool(48);
        AtomicBoolean reported = new AtomicBoolean(false);
        AtomicInteger left = new AtomicInteger(254);
        for (int i = 1; i <= 254; i++) {
            String server = prefix + i + ":" + PORT;
            pool.execute(() -> {
                boolean ok = !reported.get() && isPos(server, 700);
                if (ok && reported.compareAndSet(false, true)) ui.post(() -> cb.done(server));
                if (left.decrementAndGet() == 0 && reported.compareAndSet(false, true)) ui.post(() -> cb.done(null));
            });
        }
        pool.shutdown();
    }

    // ------------------------------------------------------------------ billing screen
    @SuppressWarnings("SetJavaScriptEnabled")
    private void showWeb(String server) {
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
                // Stay inside the app for the shop PC; nothing else should open.
                return !server.equals(req.getUrl().getAuthority());
            }

            @Override
            public void onReceivedError(WebView view, WebResourceRequest req, WebResourceError err) {
                if (req.isForMainFrame()) showOffline(server);
            }
        });
        root.addView(web, new ViewGroup.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
        web.loadUrl("http://" + server + "/m");
    }

    private void showOffline(String server) {
        String html = "<html><head><meta name=viewport content='width=device-width,initial-scale=1'></head>"
                + "<body style='font-family:sans-serif;background:#eef1ec;padding:24px;text-align:center'>"
                + "<h2 style='color:#0f5132'>Cannot reach the shop PC</h2>"
                + "<p>Address: <b>" + server + "</b></p>"
                + "<p style='text-align:left'>1. Check this phone is on the shop Wi-Fi.<br>"
                + "2. Check the shop PC is on and Grocery POS is open.<br>3. Tap Try again.</p>"
                + "<button style='font-size:20px;padding:14px;width:100%;background:#146c43;color:#fff;border:0;border-radius:8px' "
                + "onclick='VSVAndroid.retry()'>Try again</button><br><br>"
                + "<button style='font-size:16px;padding:12px;width:100%' onclick='VSVAndroid.changeServer()'>Change PC address</button>"
                + "</body></html>";
        web.loadDataWithBaseURL(null, html, "text/html", "utf-8", null);
    }

    /** Called from the billing page as window.VSVAndroid.* */
    class Bridge {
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

        @JavascriptInterface
        public void retry() {
            ui.post(() -> showWeb(prefs().getString(KEY_SERVER, "")));
        }

        @JavascriptInterface
        public void changeServer() {
            ui.post(() -> showSetup(null));
        }

        @JavascriptInterface
        public String server() {
            return prefs().getString(KEY_SERVER, "");
        }
    }

    private void startScanner() {
        GmsBarcodeScannerOptions opts = new GmsBarcodeScannerOptions.Builder()
                .setBarcodeFormats(Barcode.FORMAT_EAN_13, Barcode.FORMAT_EAN_8, Barcode.FORMAT_UPC_A,
                        Barcode.FORMAT_UPC_E, Barcode.FORMAT_CODE_128, Barcode.FORMAT_CODE_39, Barcode.FORMAT_QR_CODE)
                .enableAutoZoom()
                .build();
        GmsBarcodeScanner scanner = GmsBarcodeScanning.getClient(this, opts);
        scanner.startScan()
                .addOnSuccessListener(code -> {
                    // Barcodes stay text: leading zeros matter. The PC checks the EAN check digit.
                    String raw = code.getRawValue();
                    if (raw != null) js("onNativeScan", raw);
                })
                .addOnFailureListener(e -> js("onNativeScanError",
                        "Scanner not ready: " + e.getMessage() + ". Check Google Play services is updated."));
    }

    private static final int REQ_SPEECH = 41;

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
        if (requestCode != REQ_SPEECH || resultCode != RESULT_OK || data == null) return;
        ArrayList<String> said = data.getStringArrayListExtra(RecognizerIntent.EXTRA_RESULTS);
        if (said != null && !said.isEmpty() && said.get(0) != null) js("onNativeSpeech", said.get(0));
    }

    /** Call window.fn("arg") on the billing page, if the page has it. */
    private void js(String fn, String arg) {
        if (web != null) web.evaluateJavascript("window." + fn + " && window." + fn + "(" + JSONObject.quote(arg) + ")", null);
    }

    /** Back goes back a page in the billing screen; on the first page it leaves the app. */
    private void handleBack() {
        if (web != null && web.canGoBack()) web.goBack();
        else finish();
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
