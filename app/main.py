"""FastAPI app: JSON API + static pages + printable receipt."""
import html
import os
import io
from contextlib import asynccontextmanager
from datetime import date

import qrcode
import qrcode.image.svg
from fastapi import Depends, FastAPI, Header, Request
from fastapi.responses import FileResponse, HTMLResponse, JSONResponse, RedirectResponse
from fastapi.staticfiles import StaticFiles

from . import db, services as S
from .services import POSError

VERSION = "0.1.0"

@asynccontextmanager
async def lifespan(_app):
    con = db.connect()
    db.init(con)
    con.close()
    db.daily_backup()
    yield


app = FastAPI(title="Grocery POS", version=VERSION, lifespan=lifespan)
STATIC = db.base_dir() / "static"
LOCAL_HOSTS = {"127.0.0.1", "::1", "localhost", "testclient"}
TRUST_ALL = os.environ.get("POS_TRUST_ALL") == "1"
LAN_ALLOWED = ("/owner", "/m", "/api/owner/", "/static/", "/favicon")


def get_con():
    con = db.connect()
    try:
        yield con
    finally:
        con.close()


@app.exception_handler(POSError)
def _pos_error(_req, exc: POSError):
    return JSONResponse({"error": str(exc)}, status_code=exc.status)


@app.middleware("http")
async def lan_guard(request: Request, call_next):
    """Other devices on the shop Wi-Fi (owner's phone) may only reach the owner view."""
    host = request.client.host if request.client else ""
    if TRUST_ALL:  # cloud test environment (Codespaces) only
        return await call_next(request)
    if host not in LOCAL_HOSTS and not request.url.path.startswith(LAN_ALLOWED):
        con = db.connect()
        try:
            owner_only = S.settings(con).get("lan_owner_only", "1") == "1"
        finally:
            con.close()
        if owner_only:
            if request.url.path == "/":
                return RedirectResponse("/owner")
            return JSONResponse({"error": "Only the owner view is available from other devices"}, 403)
    return await call_next(request)


# ---------------------------------------------------------------- pages
PAGES = {"/": "billing.html", "/purchase": "purchase.html", "/items": "items.html",
         "/reports": "reports.html", "/settings": "settings.html", "/owner": "owner.html",
         "/m": "mobile.html"}

for _path, _file in PAGES.items():
    def _make(f=_file):
        def page():
            return FileResponse(STATIC / f, headers={"Cache-Control": "no-store"})
        return page
    app.get(_path, include_in_schema=False)(_make())

app.mount("/static", StaticFiles(directory=STATIC), name="static")


# ---------------------------------------------------------------- API: master data
@app.get("/api/version")
def version():
    return {"version": VERSION, "data_dir": str(db.data_dir())}


@app.get("/api/lan-address")
def lan_address():
    """This PC's Wi-Fi/LAN IPv4 addresses, to type into the Android app."""
    import socket
    ips = set()
    try:
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s:
            s.connect(("10.255.255.255", 1))  # no packet is sent; picks the LAN interface
            ips.add(s.getsockname()[0])
    except OSError:
        pass
    try:
        ips.update(i[4][0] for i in socket.getaddrinfo(socket.gethostname(), None, socket.AF_INET))
    except OSError:
        pass
    ips = sorted(ip for ip in ips if not ip.startswith("127."))
    return {"ips": ips, "port": 8765}


@app.get("/api/settings")
def get_settings(con=Depends(get_con)):
    s = S.settings(con)
    s.pop("owner_pin", None)
    return s


@app.post("/api/settings")
def save_settings(data: dict, con=Depends(get_con)):
    for k, v in data.items():
        if k in db.DEFAULT_SETTINGS and v is not None and not (k == "owner_pin" and not str(v).strip()):
            con.execute("INSERT OR REPLACE INTO settings(key, value) VALUES (?,?)", (k, str(v)))
    con.commit()
    return {"ok": True}


@app.get("/api/scan")
def scan(code: str, con=Depends(get_con)):
    return S.scan(con, code)


@app.get("/api/items")
def items(q: str = "", con=Depends(get_con)):
    return S.search_items(con, q, limit=50)


@app.get("/api/items/{item_id}")
def item(item_id: int, con=Depends(get_con)):
    d = S.item_row(con, item_id)
    d["batches"] = S.item_batches(con, item_id)
    return d


@app.post("/api/items")
def save_item(data: dict, con=Depends(get_con)):
    return S.save_item(con, data)


@app.post("/api/items/{item_id}/barcodes")
def add_barcode(item_id: int, data: dict, con=Depends(get_con)):
    S.add_barcode(con, item_id, data.get("barcode", ""), float(data.get("pack_qty") or 1))
    return S.item_row(con, item_id)


@app.delete("/api/barcodes/{code}")
def del_barcode(code: str, con=Depends(get_con)):
    con.execute("DELETE FROM barcodes WHERE barcode=?", (code,))
    con.commit()
    return {"ok": True}


@app.post("/api/batches/{batch_id}")
def update_batch(batch_id: int, data: dict, con=Depends(get_con)):
    return S.update_batch(con, batch_id, data)


@app.get("/api/suppliers")
def suppliers(con=Depends(get_con)):
    return [dict(r) for r in con.execute("SELECT * FROM suppliers ORDER BY name")]


@app.post("/api/purchases")
def purchase(data: dict, con=Depends(get_con)):
    return S.save_purchase(con, data)


@app.get("/api/purchases")
def purchases(con=Depends(get_con)):
    return [dict(r) for r in con.execute(
        """SELECT p.*, s.name supplier, (SELECT COUNT(*) FROM purchase_lines WHERE purchase_id=p.id) lines
           FROM purchases p LEFT JOIN suppliers s ON s.id=p.supplier_id ORDER BY p.id DESC LIMIT 50""")]


# ---------------------------------------------------------------- API: sales
@app.post("/api/sales")
def sale(data: dict, con=Depends(get_con)):
    return S.save_sale(con, data)


@app.get("/api/sales")
def sales(day: str | None = None, con=Depends(get_con)):
    return S.recent_sales(con, 200, day)


@app.get("/api/sales/{sale_id}")
def sale_detail(sale_id: int, con=Depends(get_con)):
    return S.sale_detail(con, sale_id)


@app.post("/api/sales/{sale_id}/cancel")
def cancel(sale_id: int, con=Depends(get_con)):
    return S.cancel_sale(con, sale_id)


# ---------------------------------------------------------------- API: reports
@app.get("/api/reports/summary")
def summary(day: str | None = None, con=Depends(get_con)):
    return S.day_summary(con, day or date.today().isoformat())


@app.get("/api/reports/items")
def item_report(start: str, end: str, con=Depends(get_con)):
    return S.item_sales(con, start, end)


@app.get("/api/reports/stock")
def stock(con=Depends(get_con)):
    return S.stock_list(con)


@app.get("/api/reports/alerts")
def alerts(con=Depends(get_con)):
    days = int(S.settings(con).get("expiry_alert_days", "30"))
    return {"low_stock": S.low_stock(con), "expiring": S.expiring(con, days), "days": days}


@app.get("/api/backup")
def backup():
    dest = db.daily_backup()
    path = dest or db.db_path()
    return FileResponse(path, filename=f"grocery-pos-backup-{date.today()}.db")


# ---------------------------------------------------------------- owner (phone) API, PIN protected
def owner_auth(x_pin: str = Header(default=""), con=Depends(get_con)):
    if x_pin != S.settings(con).get("owner_pin"):
        raise POSError("Wrong PIN", 401)
    return con


@app.get("/api/owner/dashboard")
def owner_dashboard(con=Depends(owner_auth)):
    today = date.today().isoformat()
    days = int(S.settings(con).get("expiry_alert_days", "30"))
    return {"today": S.day_summary(con, today), "week": S.daily_totals(con, 7),
            "top_items": S.item_sales(con, today, today)[:10],
            "low_stock": S.low_stock(con), "expiring": S.expiring(con, days),
            "recent": S.recent_sales(con, 15), "shop": S.settings(con).get("shop_name")}


# ---------------------------------------------------------------- phone billing (Android app), PIN protected
# The Android app opens /m from the shop PC over Wi-Fi. Every call carries the owner PIN.
# Prices, the batch MRP picker and stock all come from this PC, so the phone never
# charges above MRP and both counters share one database.
def phone_auth(con=Depends(owner_auth)):
    if S.settings(con).get("phone_billing", "1") != "1":
        raise POSError("Phone billing is turned off in Settings on the shop PC", 403)
    return con


@app.get("/api/owner/info")
def phone_info(con=Depends(owner_auth)):
    cfg = S.settings(con)
    return {"shop": cfg.get("shop_name"), "version": VERSION,
            "phone_billing": cfg.get("phone_billing", "1") == "1", "upi": bool(cfg.get("upi_id"))}


@app.get("/api/owner/scan")
def phone_scan(code: str = "", item_id: int | None = None, con=Depends(phone_auth)):
    return S.scan_item(con, item_id) if item_id else S.scan(con, code)


@app.get("/api/owner/items")
def phone_items(q: str = "", con=Depends(phone_auth)):
    return S.search_items(con, q)


@app.post("/api/owner/items")
def phone_quick_add(data: dict, con=Depends(phone_auth)):
    # New barcode scanned on the phone: name, MRP, selling price, purchase price in one step.
    return S.quick_add_item(con, data)


@app.post("/api/owner/sales")
def phone_sale(data: dict, con=Depends(phone_auth)):
    data = {**data, "customer": data.get("customer") or "Phone"}
    return S.save_sale(con, data)


@app.get("/api/owner/sales/{sale_id}")
def phone_sale_detail(sale_id: int, con=Depends(phone_auth)):
    s = S.sale_detail(con, sale_id)
    cfg = S.settings(con)
    s["shop"] = cfg.get("shop_name")
    s["upi_qr"] = (_upi_qr_svg(cfg["upi_id"], cfg["shop_name"], s["total"], s["bill_no"])
                   if cfg.get("upi_id") and not s["cancelled"] else "")
    return s


# ---------------------------------------------------------------- receipt
def _upi_qr_svg(upi_id: str, name: str, amount: float, bill_no: str) -> str:
    from urllib.parse import quote
    uri = f"upi://pay?pa={quote(upi_id)}&pn={quote(name)}&am={amount:.2f}&cu=INR&tn={quote(bill_no)}"
    img = qrcode.make(uri, image_factory=qrcode.image.svg.SvgPathImage, box_size=6, border=1)
    buf = io.BytesIO()
    img.save(buf)
    svg = buf.getvalue().decode()
    return svg[svg.find("<svg"):]


@app.get("/receipt/{sale_id}", response_class=HTMLResponse)
def receipt(sale_id: int, autoprint: int = 1, con=Depends(get_con)):
    s = S.sale_detail(con, sale_id)
    cfg = S.settings(con)
    e = html.escape
    width = cfg.get("receipt_width_mm", "80")
    rows = "".join(
        f"<tr><td colspan=4>{e(l['name'])}</td></tr>"
        f"<tr class=sub><td>{l['qty']:g}</td><td>{l['mrp']:.2f}</td><td>{l['price']:.2f}</td>"
        f"<td class=r>{l['line_total']:.2f}</td></tr>" for l in s["lines"])
    gst = "".join(
        f"<tr><td>{g['rate']:g}%</td><td class=r>{g['taxable']:.2f}</td><td class=r>{g['cgst']:.2f}</td>"
        f"<td class=r>{g['sgst']:.2f}</td></tr>" for g in s["gst"])
    qr = ""
    if cfg.get("upi_id") and s["payment_mode"] == "UPI" and not s["cancelled"]:
        qr = f"<div class=qr>{_upi_qr_svg(cfg['upi_id'], cfg['shop_name'], s['total'], s['bill_no'])}<div>Scan to pay by UPI</div></div>"
    cancelled = "<h2 class=c>** CANCELLED **</h2>" if s["cancelled"] else ""
    change = ""
    if s["tendered"] and s["payment_mode"] == "CASH" and s["tendered"] >= s["total"]:
        change = f"<tr><td>Cash</td><td class=r>{s['tendered']:.2f}</td></tr><tr><td>Change</td><td class=r>{s['tendered']-s['total']:.2f}</td></tr>"
    return f"""<!doctype html><html><head><meta charset=utf-8><title>{e(s['bill_no'])}</title>
<style>
@page {{ size: {width}mm auto; margin: 0 }}
body {{ width: {int(width)-6}mm; margin: 0 auto; font: 12px/1.35 'Courier New', monospace; color:#000 }}
h1 {{ font-size: 15px; text-align:center; margin: 4px 0 0 }} .ctr {{ text-align:center }}
table {{ width:100%; border-collapse:collapse }} td {{ padding:0 }} .r {{ text-align:right }}
.sub td {{ padding-bottom:2px }} hr {{ border:0; border-top:1px dashed #000; margin:4px 0 }}
.tot td {{ font-size:15px; font-weight:bold }} .qr {{ text-align:center; margin-top:6px }}
.qr svg {{ width: 34mm; height: 34mm }} .c {{ text-align:center }} th {{ text-align:left; font-weight:normal }}
@media screen {{ body {{ padding: 8px; background:#fff; box-shadow:0 0 6px #999; margin-top:12px }} }}
</style></head><body>
<h1>{e(cfg.get('shop_name',''))}</h1>
<div class=ctr>{e(cfg.get('shop_address',''))}<br>{('Ph: '+e(cfg['shop_phone'])) if cfg.get('shop_phone') else ''}
{('<br>GSTIN: '+e(cfg['shop_gstin'])) if cfg.get('shop_gstin') else ''}</div>{cancelled}
<hr><table><tr><td>Bill: {e(s['bill_no'])}</td><td class=r>{e(s['ts'][:16])}</td></tr></table><hr>
<table><tr><th>Qty</th><th>MRP</th><th>Rate</th><th class=r>Amt</th></tr>{rows}</table><hr>
<table><tr><td>Items: {len(s['lines'])}</td><td class=r>{s['gross']:.2f}</td></tr>
{f"<tr><td>Discount</td><td class=r>-{s['discount']:.2f}</td></tr>" if s['discount'] else ''}
{f"<tr><td>Round off</td><td class=r>{s['round_off']:+.2f}</td></tr>" if s['round_off'] else ''}
<tr class=tot><td>TOTAL</td><td class=r>&#8377;{s['total']:.2f}</td></tr>
<tr><td>Paid by</td><td class=r>{e(s['payment_mode'])}</td></tr>{change}</table><hr>
<table><tr><th>GST</th><th class=r>Taxable</th><th class=r>CGST</th><th class=r>SGST</th></tr>{gst}</table>
{f"<hr><div class=ctr><b>You saved &#8377;{s['savings']:.2f}</b></div>" if s['savings'] > 0 else ''}
{qr}<hr><div class=ctr>{e(cfg.get('receipt_footer',''))}</div>
<script>{'window.onload=()=>{window.print();setTimeout(()=>window.close(),500)}' if autoprint else ''}</script>
</body></html>"""
