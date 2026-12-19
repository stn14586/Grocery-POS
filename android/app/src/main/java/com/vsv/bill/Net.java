package com.vsv.bill;

import android.content.Context;
import android.net.ConnectivityManager;
import android.net.Network;
import android.net.NetworkCapabilities;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.nio.charset.StandardCharsets;

/**
 * Plain http to the shop PC. The PC's hotspot (192.168.137.1) has no internet, so Android may send traffic over
 * mobile data instead; every request is sent on the Wi-Fi network itself when the phone has one.
 */
final class Net {
    static final class HttpError extends IOException {
        final int code;

        HttpError(int code, String msg) {
            super(msg);
            this.code = code;
        }
    }

    private final ConnectivityManager cm;

    Net(Context ctx) {
        cm = (ConnectivityManager) ctx.getSystemService(Context.CONNECTIVITY_SERVICE);
    }

    /** The Wi-Fi (or wired) network, or null. */
    Network lan() {
        if (cm == null) return null;
        for (Network n : cm.getAllNetworks()) {
            NetworkCapabilities c = cm.getNetworkCapabilities(n);
            if (c != null && (c.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) || c.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET)))
                return n;
        }
        return null;
    }

    private HttpURLConnection open(String url, int timeoutMs) throws IOException {
        URL u = new URL(url);
        Network n = lan();
        HttpURLConnection c = (HttpURLConnection) (n != null ? n.openConnection(u) : u.openConnection());
        c.setConnectTimeout(timeoutMs);
        c.setReadTimeout(timeoutMs < 5000 ? timeoutMs : 30000);   // short = "is the PC there?", long = sync
        c.setUseCaches(false);
        return c;
    }

    /** GET or POST (body != null) with the owner PIN; returns the reply text or throws HttpError with the PC's message. */
    String call(String server, String path, String pin, String body, int timeoutMs) throws IOException {
        HttpURLConnection c = open("http://" + server + path, timeoutMs);
        try {
            c.setRequestProperty("X-PIN", pin == null ? "" : pin);
            c.setRequestProperty("Accept", "application/json");
            c.setRequestProperty("X-App-Protocol", String.valueOf(Compat.APP_PROTOCOL));   // the PC refuses an app that is too old
            if (body != null) {
                byte[] b = body.getBytes(StandardCharsets.UTF_8);
                c.setRequestMethod("POST");
                c.setDoOutput(true);
                c.setRequestProperty("Content-Type", "application/json; charset=utf-8");
                c.setFixedLengthStreamingMode(b.length);
                try (OutputStream out = c.getOutputStream()) {
                    out.write(b);
                }
            }
            int code = c.getResponseCode();
            InputStream in = code < 400 ? c.getInputStream() : c.getErrorStream();
            String text = in == null ? "" : readAll(in);
            if (code >= 400) {
                String msg = text;
                try {
                    msg = new org.json.JSONObject(text).optString("error", text);
                } catch (Exception ignored) {
                }
                throw new HttpError(code, msg.isEmpty() ? "PC answered " + code : msg);
            }
            return text;
        } finally {
            c.disconnect();
        }
    }

    /** The PC's answer to /api/version, or null when no VSV Bill answers there. */
    org.json.JSONObject version(String server, int timeoutMs) {
        try {
            org.json.JSONObject v = new org.json.JSONObject(call(server, "/api/version", "", null, timeoutMs));
            return v.has("version") ? v : null;
        } catch (Exception e) {
            return null;
        }
    }

    /** Compat.OK, UPDATE_APP or UPDATE_PC for a PC that answered version(). A PC from before the check sends no numbers. */
    static String compat(org.json.JSONObject v) {
        return Compat.check(v.optInt("sync_protocol", 1), v.optInt("min_phone_protocol", 1));
    }

    /** True when the address answers like the shop PC (GET /api/version). */
    boolean isPos(String server, int timeoutMs) {
        try {
            return call(server, "/api/version", "", null, timeoutMs).contains("version");
        } catch (IOException e) {
            return false;
        }
    }

    private static String readAll(InputStream in) throws IOException {
        try (InputStream s = in) {
            ByteArrayOutputStream out = new ByteArrayOutputStream();
            byte[] buf = new byte[16384];
            int n;
            while ((n = s.read(buf)) > 0) out.write(buf, 0, n);
            return out.toString("UTF-8");
        }
    }
}
