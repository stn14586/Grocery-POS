"""Business logic: scanning, billing, purchase entry (GRN), stock, reports."""
import sqlite3
from datetime import date, datetime, timedelta

from .barcode import is_valid_gtin, normalise, parse_scale_barcode


class POSError(Exception):
    def __init__(self, message: str, status: int = 400):
        super().__init__(message)
        self.status = status


def settings(con) -> dict:
    return {r["key"]: r["value"] for r in con.execute("SELECT key, value FROM settings")}


def r2(x: float) -> float:
    return round(x + 1e-9, 2)


# ---------------------------------------------------------------- items

def item_row(con, item_id: int) -> dict:
    r = con.execute("SELECT * FROM items WHERE id=?", (item_id,)).fetchone()
    if not r:
        raise POSError("Item not found", 404)
    d = dict(r)
    d["barcodes"] = [dict(b) for b in con.execute(
        "SELECT barcode, pack_qty FROM barcodes WHERE item_id=? ORDER BY pack_qty", (item_id,))]
    d["stock"] = con.execute(
        "SELECT COALESCE(SUM(qty),0) FROM batches WHERE item_id=? AND active=1", (item_id,)).fetchone()[0]
    return d


def save_item(con, data: dict) -> dict:
    fields = ["name", "brand", "net_qty", "unit", "hsn", "gst_rate", "plu",
              "sold_by_weight", "reorder_level"]
    vals = {f: data.get(f) for f in fields}
    if not (vals["name"] or "").strip():
        raise POSError("Item name is required")
    vals["plu"] = (str(vals["plu"]).strip() or None) if vals["plu"] not in (None, "") else None
    vals["sold_by_weight"] = 1 if vals["sold_by_weight"] else 0
    if vals["gst_rate"] is None:
        vals["gst_rate"] = 5
    try:
        if data.get("id"):
            sets = ", ".join(f"{f}=?" for f in fields)
            con.execute(f"UPDATE items SET {sets} WHERE id=?", [vals[f] for f in fields] + [data["id"]])
            item_id = data["id"]
        else:
            cur = con.execute(
                f"INSERT INTO items({', '.join(fields)}) VALUES ({', '.join('?' * len(fields))})",
                [vals[f] for f in fields])
            item_id = cur.lastrowid
        for b in data.get("barcodes") or []:
            add_barcode(con, item_id, b.get("barcode", ""), b.get("pack_qty", 1), commit=False)
    except sqlite3.IntegrityError as e:
        con.rollback()
        raise POSError(f"Duplicate code: {e}") from e
    con.commit()
    return item_row(con, item_id)


def add_barcode(con, item_id: int, code: str, pack_qty: float = 1, commit=True):
    code = normalise(code)
    if not code:
        return
    if code.isdigit() and len(code) in (8, 12, 13, 14) and not is_valid_gtin(code):
        raise POSError(f"Barcode {code} has a wrong check digit - rescan it")
    owner = con.execute("SELECT item_id FROM barcodes WHERE barcode=?", (code,)).fetchone()
    if owner and owner["item_id"] != item_id:
        raise POSError(f"Barcode {code} already belongs to another item")
    con.execute("INSERT OR REPLACE INTO barcodes(barcode, item_id, pack_qty) VALUES (?,?,?)",
                (code, item_id, pack_qty or 1))
    if commit:
        con.commit()


def search_items(con, q: str, limit: int = 20) -> list[dict]:
    """Name/brand search where every word must match somewhere, in any order, so
    "atta aashirvaad" or a spoken "ragi flour 500" still finds "Ragi Flour 500g"."""
    q = (q or "").strip()
    words = q.split() or [""]
    word_sql = " AND ".join("(i.name LIKE ? OR i.brand LIKE ?)" for _ in words)
    word_args = [a for w in words for a in (f"%{w}%", f"%{w}%")]
    rows = con.execute(
        f"""SELECT i.*, (SELECT COALESCE(SUM(qty),0) FROM batches b WHERE b.item_id=i.id AND b.active=1) AS stock,
                  (SELECT sell_price FROM batches b WHERE b.item_id=i.id AND b.active=1
                     ORDER BY received_on DESC, id DESC LIMIT 1) AS price
           FROM items i
           WHERE i.active=1 AND (({word_sql}) OR i.plu = ?
                 OR i.id IN (SELECT item_id FROM barcodes WHERE barcode LIKE ?))
           ORDER BY i.name LIMIT ?""",
        (*word_args, q, f"{q}%", limit)).fetchall()
    return [dict(r) for r in rows]


# ---------------------------------------------------------------- scanning

def _price_options(con, item_id: int) -> list[dict]:
    """Live batches, oldest first, merged where the selling price is identical."""
    rows = con.execute(
        """SELECT id, batch_no, mrp, sell_price, expiry, qty, received_on FROM batches
           WHERE item_id=? AND active=1 ORDER BY received_on, id""", (item_id,)).fetchall()
    in_stock = [r for r in rows if r["qty"] > 0]
    use = in_stock or rows[-1:]  # out of stock: fall back to newest batch
    opts: dict[tuple, dict] = {}
    for r in use:
        key = (r["mrp"], r["sell_price"])
        if key not in opts:  # keep the oldest batch for each price (FIFO)
            opts[key] = {"batch_id": r["id"], "batch_no": r["batch_no"], "mrp": r["mrp"],
                         "price": r["sell_price"], "expiry": r["expiry"], "stock": 0}
        opts[key]["stock"] += r["qty"]
    return list(opts.values())


def scan(con, raw: str) -> dict:
    """Resolve a scanned/typed code to a bill line.

    Returns {"status": "ok", "line": {...}}            -> add straight to bill
         or {"status": "choose", "item": .., "options": [...]} -> show MRP picker
         or raises POSError(404) for unknown codes       -> offer quick-add
    """
    code = normalise(raw)
    if not code:
        raise POSError("Empty code")

    qty, pack = 1.0, 1.0
    scale = parse_scale_barcode(code)
    if scale:
        item = con.execute("SELECT * FROM items WHERE plu=? AND active=1", (scale["plu"],)).fetchone()
        if not item:
            raise POSError(f"Scale label PLU {scale['plu']} is not set up", 404)
        qty = scale["grams"] / 1000.0
    else:
        b = con.execute("SELECT item_id, pack_qty FROM barcodes WHERE barcode=?", (code,)).fetchone()
        if b:
            item = con.execute("SELECT * FROM items WHERE id=?", (b["item_id"],)).fetchone()
            pack = b["pack_qty"]
        else:
            item = con.execute("SELECT * FROM items WHERE plu=? AND active=1", (code,)).fetchone()
        if not item and code.isdigit() and len(code) in (8, 12, 13, 14) and not is_valid_gtin(code):
            raise POSError(f"Misread barcode {code} (check digit wrong) - scan again", 422)
        if not item:
            raise POSError(f"Unknown code {code}", 404)

    return _bill_line(con, dict(item), qty, pack)


def scan_item(con, item_id: int) -> dict:
    """Same result as scan(), for an item picked from a name search (phone app)."""
    item = con.execute("SELECT * FROM items WHERE id=? AND active=1", (item_id,)).fetchone()
    if not item:
        raise POSError("Item not found", 404)
    return _bill_line(con, dict(item), 1.0, 1.0)


def _bill_line(con, item: dict, qty: float, pack: float) -> dict:
    options = _price_options(con, item["id"])
    if not options:
        raise POSError(f"{item['name']} has no price yet - enter it in Purchase first", 409)
    base = {"item_id": item["id"], "name": item["name"], "gst_rate": item["gst_rate"],
            "hsn": item["hsn"], "qty": qty, "pack_qty": pack,
            "sold_by_weight": item["sold_by_weight"], "unit": item["unit"],
            "net_qty": item["net_qty"]}
    if len(options) == 1:
        o = options[0]
        return {"status": "ok", "line": {**base, "batch_id": o["batch_id"],
                                         "mrp": r2(o["mrp"] * pack), "price": r2(o["price"] * pack)}}
    for o in options:
        o["mrp"] = r2(o["mrp"] * pack)
        o["price"] = r2(o["price"] * pack)
    return {"status": "choose", "item": base, "options": options}


# ---------------------------------------------------------------- purchase (GRN)

def get_or_create_supplier(con, name: str | None) -> int | None:
    name = (name or "").strip()
    if not name:
        return None
    r = con.execute("SELECT id FROM suppliers WHERE name=?", (name,)).fetchone()
    if r:
        return r["id"]
    return con.execute("INSERT INTO suppliers(name) VALUES (?)", (name,)).lastrowid


def save_purchase(con, data: dict) -> dict:
    """lines: [{item_id, batch_no, mrp, sell_price, cost_price, expiry, qty}]"""
    lines = data.get("lines") or []
    if not lines:
        raise POSError("Add at least one item")
    today = date.today().isoformat()
    try:
        sup = get_or_create_supplier(con, data.get("supplier"))
        pid = con.execute(
            "INSERT INTO purchases(supplier_id, invoice_no, pdate) VALUES (?,?,?)",
            (sup, data.get("invoice_no"), data.get("pdate") or today)).lastrowid
        total = 0.0
        for ln in lines:
            mrp = float(ln["mrp"])
            sp = float(ln.get("sell_price") or mrp)
            if sp > mrp + 1e-9:
                raise POSError(f"Selling price {sp} is above MRP {mrp} - not allowed")
            qty = float(ln["qty"])
            cost = float(ln.get("cost_price") or 0)
            item_id = int(ln["item_id"])
            # Same item + MRP + price + expiry already live? top it up instead of a new batch.
            ex = con.execute(
                """SELECT id FROM batches WHERE item_id=? AND active=1 AND mrp=? AND sell_price=?
                   AND COALESCE(expiry,'')=COALESCE(?, '') AND COALESCE(batch_no,'')=COALESCE(?, '')""",
                (item_id, mrp, sp, ln.get("expiry") or None, ln.get("batch_no") or None)).fetchone()
            if ex:
                bid = ex["id"]
                con.execute("UPDATE batches SET qty=qty+?, cost_price=? WHERE id=?", (qty, cost, bid))
            else:
                bid = con.execute(
                    """INSERT INTO batches(item_id, batch_no, mrp, sell_price, cost_price, expiry, qty, received_on)
                       VALUES (?,?,?,?,?,?,?,?)""",
                    (item_id, ln.get("batch_no") or None, mrp, sp, cost, ln.get("expiry") or None, qty,
                     datetime.now().isoformat(timespec="seconds"))).lastrowid
            con.execute("INSERT INTO purchase_lines(purchase_id, batch_id, qty, cost_price) VALUES (?,?,?,?)",
                        (pid, bid, qty, cost))
            total += qty * cost
        con.execute("UPDATE purchases SET total=? WHERE id=?", (r2(total), pid))
        con.commit()
    except POSError:
        con.rollback()
        raise
    except Exception:
        con.rollback()
        raise
    return {"purchase_id": pid, "total": r2(total)}


def quick_add_item(con, data: dict) -> dict:
    """New barcode scanned at the counter: create the item and its first price in one go.

    data: {barcode, name, plu, mrp, sell_price, cost_price, gst_rate}. PLU is optional. Stock starts at 0;
    the bill takes it negative until the purchase is entered, as for any other item.
    Returns the same bill line as scanning that barcode.
    """
    code = normalise(data.get("barcode", ""))
    if not code:
        raise POSError("Barcode is missing")
    if code.isdigit() and len(code) in (8, 12, 13, 14) and not is_valid_gtin(code):
        raise POSError(f"Misread barcode {code} (check digit wrong) - scan again", 422)
    if con.execute("SELECT 1 FROM barcodes WHERE barcode=?", (code,)).fetchone():
        raise POSError(f"Barcode {code} is already used by another item", 409)
    name = (data.get("name") or "").strip()
    if not name:
        raise POSError("Item name is required")
    try:
        mrp = float(data.get("mrp") or 0)
        sp = float(data.get("sell_price") or mrp)
        cost = float(data.get("cost_price") or 0)
        gst = float(data.get("gst_rate") if data.get("gst_rate") not in (None, "") else 5)
    except (TypeError, ValueError) as e:
        raise POSError("Prices must be numbers") from e
    if mrp <= 0:
        raise POSError("Enter the MRP printed on the pack")
    if sp <= 0 or sp > mrp + 1e-9:
        raise POSError(f"Selling price {sp:g} must be more than 0 and not above MRP {mrp:g}")
    if cost < 0:
        raise POSError("Purchase price cannot be negative")
    plu = str(data.get("plu") or "").strip() or None
    if plu and con.execute("SELECT 1 FROM items WHERE plu=?", (plu,)).fetchone():
        raise POSError(f"PLU {plu} is already used by another item", 409)
    it = save_item(con, {"name": name, "plu": plu, "gst_rate": gst, "unit": "pc",
                         "barcodes": [{"barcode": code, "pack_qty": 1}]})
    try:
        save_purchase(con, {"supplier": "", "invoice_no": "NEW ITEM",
                            "lines": [{"item_id": it["id"], "mrp": mrp, "sell_price": sp,
                                       "cost_price": cost, "qty": 0}]})
    except Exception:
        con.execute("DELETE FROM barcodes WHERE item_id=?", (it["id"],))
        con.execute("DELETE FROM items WHERE id=?", (it["id"],))
        con.commit()
        raise
    return scan(con, code)


def item_batches(con, item_id: int) -> list[dict]:
    return [dict(r) for r in con.execute(
        "SELECT * FROM batches WHERE item_id=? ORDER BY active DESC, received_on DESC", (item_id,))]


def update_batch(con, batch_id: int, data: dict) -> dict:
    b = con.execute("SELECT * FROM batches WHERE id=?", (batch_id,)).fetchone()
    if not b:
        raise POSError("Batch not found", 404)
    mrp = float(data.get("mrp", b["mrp"]))
    sp = float(data.get("sell_price", b["sell_price"]))
    if sp > mrp + 1e-9:
        raise POSError("Selling price cannot be above MRP")
    con.execute("UPDATE batches SET mrp=?, sell_price=?, qty=?, expiry=?, active=? WHERE id=?",
                (mrp, sp, float(data.get("qty", b["qty"])), data.get("expiry", b["expiry"]),
                 int(data.get("active", b["active"])), batch_id))
    con.commit()
    return dict(con.execute("SELECT * FROM batches WHERE id=?", (batch_id,)).fetchone())


# ---------------------------------------------------------------- billing

def gst_split(line_total: float, rate: float) -> tuple[float, float]:
    """Prices are GST-inclusive. Returns (taxable, tax)."""
    taxable = line_total / (1 + rate / 100.0)
    return taxable, line_total - taxable


def next_bill_no(con, prefix: str) -> str:
    r = con.execute("SELECT COALESCE(MAX(id),0)+1 FROM sales").fetchone()[0]
    return f"{prefix}{r:06d}"


def save_sale(con, data: dict) -> dict:
    lines = data.get("lines") or []
    if not lines:
        raise POSError("Bill is empty")
    s = settings(con)
    allow_neg = s.get("allow_negative_stock", "1") == "1"
    try:
        con.execute("BEGIN IMMEDIATE")
        gross = 0.0
        prepared = []
        for ln in lines:
            item = con.execute("SELECT * FROM items WHERE id=?", (int(ln["item_id"]),)).fetchone()
            if not item:
                raise POSError("Item on bill no longer exists")
            qty = float(ln["qty"])
            if qty <= 0:
                raise POSError(f"Quantity for {item['name']} must be more than 0")
            pack = float(ln.get("pack_qty") or 1)
            price = float(ln["price"])
            mrp = float(ln.get("mrp") or price)
            if price > mrp + 1e-9:
                raise POSError(f"{item['name']}: price above MRP")
            stock_qty = qty * pack
            batch_id = ln.get("batch_id")
            if batch_id:
                b = con.execute("SELECT qty FROM batches WHERE id=?", (batch_id,)).fetchone()
                if b and b["qty"] < stock_qty - 1e-9 and not allow_neg:
                    raise POSError(f"Only {b['qty']} of {item['name']} in stock")
            total = r2(qty * price)
            gross += total
            prepared.append((item, ln, qty, stock_qty, mrp, price, batch_id, total))

        discount = r2(float(data.get("discount") or 0))
        if discount < 0 or discount > gross:
            raise POSError("Discount is invalid")
        net = gross - discount
        payable = float(round(net))           # round to nearest rupee
        round_off = r2(payable - net)
        bill_no = next_bill_no(con, s.get("bill_prefix", "B"))
        sid = con.execute(
            """INSERT INTO sales(bill_no, item_count, gross, discount, round_off, total, payment_mode, tendered, customer)
               VALUES (?,?,?,?,?,?,?,?,?)""",
            (bill_no, len(prepared), r2(gross), discount, round_off, payable,
             (data.get("payment_mode") or "CASH").upper(), data.get("tendered"), data.get("customer"))).lastrowid
        for item, ln, qty, stock_qty, mrp, price, batch_id, total in prepared:
            con.execute(
                """INSERT INTO sale_lines(sale_id, item_id, batch_id, name, qty, stock_qty, mrp, price, gst_rate, hsn, line_total)
                   VALUES (?,?,?,?,?,?,?,?,?,?,?)""",
                (sid, item["id"], batch_id, ln.get("name") or item["name"], qty, stock_qty, mrp, price,
                 item["gst_rate"], item["hsn"], total))
            if batch_id:
                con.execute("UPDATE batches SET qty = qty - ? WHERE id=?", (stock_qty, batch_id))
        con.commit()
    except Exception:
        con.rollback()
        raise
    return {"sale_id": sid, "bill_no": bill_no, "total": payable}


def cancel_sale(con, sale_id: int) -> dict:
    s = con.execute("SELECT * FROM sales WHERE id=?", (sale_id,)).fetchone()
    if not s:
        raise POSError("Bill not found", 404)
    if s["cancelled"]:
        raise POSError("Bill already cancelled")
    for ln in con.execute("SELECT batch_id, stock_qty FROM sale_lines WHERE sale_id=?", (sale_id,)):
        if ln["batch_id"]:
            con.execute("UPDATE batches SET qty=qty+? WHERE id=?", (ln["stock_qty"], ln["batch_id"]))
    con.execute("UPDATE sales SET cancelled=1 WHERE id=?", (sale_id,))
    con.commit()
    return {"ok": True}


def sale_detail(con, sale_id: int) -> dict:
    s = con.execute("SELECT * FROM sales WHERE id=?", (sale_id,)).fetchone()
    if not s:
        raise POSError("Bill not found", 404)
    lines = [dict(r) for r in con.execute("SELECT * FROM sale_lines WHERE sale_id=? ORDER BY id", (sale_id,))]
    gst: dict[float, dict] = {}
    for ln in lines:
        taxable, tax = gst_split(ln["line_total"], ln["gst_rate"])
        g = gst.setdefault(ln["gst_rate"], {"rate": ln["gst_rate"], "taxable": 0.0, "cgst": 0.0, "sgst": 0.0})
        g["taxable"] += taxable
        g["cgst"] += tax / 2
        g["sgst"] += tax / 2
    for g in gst.values():
        for k in ("taxable", "cgst", "sgst"):
            g[k] = r2(g[k])
    savings = r2(sum((ln["mrp"] - ln["price"]) * ln["qty"] for ln in lines) + s["discount"])
    return {**dict(s), "lines": lines, "gst": sorted(gst.values(), key=lambda g: g["rate"]),
            "savings": savings}


# ---------------------------------------------------------------- reports

def day_summary(con, day: str) -> dict:
    r = con.execute(
        """SELECT COUNT(*) bills, COALESCE(SUM(total),0) total, COALESCE(SUM(discount),0) discount
           FROM sales WHERE date(ts)=? AND cancelled=0""", (day,)).fetchone()
    modes = {m["payment_mode"]: r2(m["amt"]) for m in con.execute(
        """SELECT payment_mode, SUM(total) amt FROM sales WHERE date(ts)=? AND cancelled=0
           GROUP BY payment_mode""", (day,))}
    profit = con.execute(
        """SELECT COALESCE(SUM(sl.line_total - sl.stock_qty * COALESCE(b.cost_price,0)),0)
           FROM sale_lines sl JOIN sales s ON s.id=sl.sale_id LEFT JOIN batches b ON b.id=sl.batch_id
           WHERE date(s.ts)=? AND s.cancelled=0""", (day,)).fetchone()[0]
    return {"date": day, "bills": r["bills"], "total": r2(r["total"]), "discount": r2(r["discount"]),
            "by_mode": modes, "gross_profit": r2(profit - r["discount"])}


def item_sales(con, start: str, end: str) -> list[dict]:
    return [dict(r) for r in con.execute(
        """SELECT sl.item_id, sl.name, SUM(sl.qty) qty, ROUND(SUM(sl.line_total),2) amount
           FROM sale_lines sl JOIN sales s ON s.id=sl.sale_id
           WHERE date(s.ts) BETWEEN ? AND ? AND s.cancelled=0
           GROUP BY sl.item_id ORDER BY amount DESC""", (start, end))]


def daily_totals(con, days: int = 7) -> list[dict]:
    out = []
    for i in range(days - 1, -1, -1):
        d = (date.today() - timedelta(days=i)).isoformat()
        t = con.execute("SELECT COALESCE(SUM(total),0) FROM sales WHERE date(ts)=? AND cancelled=0",
                        (d,)).fetchone()[0]
        out.append({"date": d, "total": r2(t)})
    return out


def low_stock(con) -> list[dict]:
    return [dict(r) for r in con.execute(
        """SELECT i.id, i.name, i.reorder_level,
                  COALESCE((SELECT SUM(qty) FROM batches b WHERE b.item_id=i.id AND b.active=1),0) stock
           FROM items i WHERE i.active=1 AND i.reorder_level > 0
           AND COALESCE((SELECT SUM(qty) FROM batches b WHERE b.item_id=i.id AND b.active=1),0) <= i.reorder_level
           ORDER BY stock""")]


def expiring(con, days: int) -> list[dict]:
    limit = (date.today() + timedelta(days=days)).isoformat()
    return [dict(r) for r in con.execute(
        """SELECT b.id batch_id, i.name, b.batch_no, b.mrp, b.qty, b.expiry,
                  CAST(julianday(b.expiry) - julianday(date('now','localtime')) AS INTEGER) days_left
           FROM batches b JOIN items i ON i.id=b.item_id
           WHERE b.active=1 AND b.qty > 0 AND b.expiry IS NOT NULL AND b.expiry <= ?
           ORDER BY b.expiry""", (limit,))]


def recent_sales(con, limit: int = 30, day: str | None = None) -> list[dict]:
    if day:
        rows = con.execute("SELECT * FROM sales WHERE date(ts)=? ORDER BY id DESC LIMIT ?", (day, limit))
    else:
        rows = con.execute("SELECT * FROM sales ORDER BY id DESC LIMIT ?", (limit,))
    return [dict(r) for r in rows]


def stock_list(con) -> list[dict]:
    return [dict(r) for r in con.execute(
        """SELECT i.id, i.name, i.brand, i.net_qty, i.unit, i.plu, i.gst_rate, i.reorder_level,
                  COALESCE(SUM(CASE WHEN b.active=1 THEN b.qty END),0) stock,
                  ROUND(COALESCE(SUM(CASE WHEN b.active=1 AND b.qty>0 THEN b.qty*b.cost_price END),0),2) stock_value,
                  (SELECT GROUP_CONCAT(barcode, ' ') FROM barcodes WHERE item_id=i.id) barcodes
           FROM items i LEFT JOIN batches b ON b.item_id=i.id
           WHERE i.active=1 GROUP BY i.id ORDER BY i.name""")]
