package com.vsv.bill;

import android.content.Context;
import android.content.SharedPreferences;

import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.text.SimpleDateFormat;
import java.util.Date;
import java.util.Locale;
import java.util.UUID;

/**
 * What the phone keeps so it can bill with no PC in reach:
 * - catalog.json: items, barcodes (text) and live batch prices, as the PC last sent them (/api/sync/catalog).
 * - queue.json: bills and new items made on the phone and not yet saved on the PC, plus the last synced bills.
 * Files are written to a temp file first and renamed, so a phone switched off mid-write keeps the old copy.
 */
final class Store {
    private static final int KEEP_DONE = 60;
    private final File dir;
    private final SharedPreferences prefs;
    private JSONObject queue;

    Store(Context ctx, SharedPreferences prefs) {
        this.dir = ctx.getFilesDir();
        this.prefs = prefs;
    }

    static String now() {
        return new SimpleDateFormat("yyyy-MM-dd HH:mm:ss", Locale.US).format(new Date());
    }

    // ------------------------------------------------------------------ catalog
    synchronized String catalogText() {
        String s = read("catalog.json");
        return s == null ? "{}" : s;
    }

    synchronized boolean hasCatalog() {
        return new File(dir, "catalog.json").exists();
    }

    synchronized void saveCatalog(String json) throws IOException {
        write("catalog.json", json);
        prefs.edit().putString("catalog_at", now()).apply();
    }

    // ------------------------------------------------------------------ queue
    private JSONObject q() {
        if (queue != null) return queue;
        try {
            String s = read("queue.json");
            queue = s == null ? new JSONObject() : new JSONObject(s);
        } catch (JSONException e) {
            queue = new JSONObject();
        }
        try {
            if (!queue.has("bills")) queue.put("bills", new JSONArray());
            if (!queue.has("items")) queue.put("items", new JSONArray());
            if (!queue.has("done")) queue.put("done", new JSONArray());
        } catch (JSONException ignored) {
        }
        return queue;
    }

    private void saveQueue() throws IOException {
        write("queue.json", q().toString());
    }

    synchronized String queueText() {
        return q().toString();
    }

    /** A bill made on the phone: gets its id, phone bill number (M0001 ...) and time, and joins the queue. */
    synchronized JSONObject addBill(JSONObject bill) throws JSONException, IOException {
        int seq = prefs.getInt("bill_seq", 0) + 1;
        prefs.edit().putInt("bill_seq", seq).apply();
        bill.put("uid", UUID.randomUUID().toString());
        bill.put("ref", String.format(Locale.US, "M%04d", seq));
        bill.put("ts", now());
        q().getJSONArray("bills").put(bill);
        saveQueue();
        return bill;
    }

    synchronized JSONObject addItem(JSONObject item) throws JSONException, IOException {
        item.put("uid", UUID.randomUUID().toString());
        item.put("ts", now());
        q().getJSONArray("items").put(item);
        saveQueue();
        return item;
    }

    synchronized int pendingBills() {
        return q().optJSONArray("bills").length();
    }

    synchronized int pendingItems() {
        return q().optJSONArray("items").length();
    }

    synchronized int failed() {
        int n = 0;
        for (String k : new String[]{"bills", "items"}) {
            JSONArray a = q().optJSONArray(k);
            for (int i = 0; i < a.length(); i++) if (a.optJSONObject(i).has("error")) n++;
        }
        return n;
    }

    /** What to send to the PC: {"items":[...], "bills":[...]} (a copy). */
    synchronized JSONObject pushBody() throws JSONException {
        JSONObject b = new JSONObject();
        b.put("items", new JSONArray(q().getJSONArray("items").toString()));
        b.put("bills", new JSONArray(q().getJSONArray("bills").toString()));
        return b;
    }

    /** Takes the PC's answer: saved entries leave the queue, refused ones keep the PC's reason. */
    synchronized void applyPush(JSONObject answer) throws JSONException, IOException {
        JSONArray items = answer.optJSONArray("items");
        if (items != null) for (int i = 0; i < items.length(); i++) {
            JSONObject r = items.getJSONObject(i);
            settle(q().getJSONArray("items"), r, null);
        }
        JSONArray bills = answer.optJSONArray("bills");
        if (bills != null) for (int i = 0; i < bills.length(); i++) {
            JSONObject r = bills.getJSONObject(i);
            settle(q().getJSONArray("bills"), r, q().getJSONArray("done"));
        }
        JSONArray done = q().getJSONArray("done");
        while (done.length() > KEEP_DONE) done.remove(0);
        saveQueue();
    }

    private static void settle(JSONArray list, JSONObject r, JSONArray done) throws JSONException {
        String uid = r.optString("uid");
        for (int i = 0; i < list.length(); i++) {
            JSONObject e = list.getJSONObject(i);
            if (!uid.equals(e.optString("uid"))) continue;
            if (r.optBoolean("ok")) {
                list.remove(i);
                if (done != null) {
                    JSONObject d = new JSONObject();
                    d.put("ref", e.optString("ref"));
                    d.put("ts", e.optString("ts"));
                    d.put("bill_no", r.optString("bill_no"));
                    d.put("total", r.optDouble("total", e.optDouble("total", 0)));
                    d.put("payment_mode", e.optString("payment_mode"));
                    done.put(d);
                }
            } else {
                e.put("error", r.optString("error", "Refused by the PC"));
            }
            return;
        }
    }

    /** The owner throws away a queued bill or item the PC keeps refusing. */
    synchronized boolean remove(String uid) throws JSONException, IOException {
        for (String k : new String[]{"bills", "items"}) {
            JSONArray a = q().getJSONArray(k);
            for (int i = 0; i < a.length(); i++)
                if (uid.equals(a.getJSONObject(i).optString("uid"))) {
                    a.remove(i);
                    saveQueue();
                    return true;
                }
        }
        return false;
    }

    // ------------------------------------------------------------------ files
    private String read(String name) {
        File f = new File(dir, name);
        if (!f.exists()) return null;
        try (FileInputStream in = new FileInputStream(f)) {
            byte[] buf = new byte[(int) f.length()];
            int off = 0;
            while (off < buf.length) {
                int n = in.read(buf, off, buf.length - off);
                if (n < 0) break;
                off += n;
            }
            return new String(buf, 0, off, StandardCharsets.UTF_8);
        } catch (IOException e) {
            return null;
        }
    }

    private void write(String name, String text) throws IOException {
        File tmp = new File(dir, name + ".tmp");
        try (FileOutputStream out = new FileOutputStream(tmp)) {
            out.write(text.getBytes(StandardCharsets.UTF_8));
            out.getFD().sync();
        }
        File f = new File(dir, name);
        if (!tmp.renameTo(f)) throw new IOException("Could not save " + name);
    }
}
