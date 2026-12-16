import os
import tempfile

import pytest

os.environ["POS_DATA_DIR"] = tempfile.mkdtemp()

from fastapi.testclient import TestClient  # noqa: E402

from app import seed  # noqa: E402
from app.barcode import is_valid_gtin, parse_scale_barcode  # noqa: E402
from app.main import app  # noqa: E402


@pytest.fixture(scope="module")
def c():
    with TestClient(app) as client:
        seed.run()
        yield client


def test_barcodes():
    assert is_valid_gtin("8906038500180")
    assert not is_valid_gtin("8906038500181")
    assert parse_scale_barcode("2100101005008") == {"plu": "101", "grams": 500}
    assert parse_scale_barcode("8906038500180") is None


def test_single_batch_scan(c):
    r = c.get("/api/scan", params={"code": "8906002082506"}).json()
    assert r["status"] == "ok" and r["line"]["price"] == 50 and r["line"]["name"].startswith("Ragi")


def test_two_mrps_show_picker(c):
    r = c.get("/api/scan", params={"code": "8906038500180"}).json()
    assert r["status"] == "choose"
    assert sorted(o["mrp"] for o in r["options"]) == [91, 95]


def test_scale_label(c):
    r = c.get("/api/scan", params={"code": "2100101005008"}).json()
    assert r["line"]["qty"] == 0.5 and r["line"]["price"] == 160


def test_unknown_code(c):
    r = c.get("/api/scan", params={"code": "8901234567890"})
    assert r.status_code == 404


def test_price_above_mrp_rejected(c):
    r = c.post("/api/purchases", json={"lines": [{"item_id": 2, "mrp": 50, "sell_price": 55, "qty": 1}]})
    assert r.status_code == 400 and "above MRP" in r.json()["error"]


def test_sale_reduces_stock_and_receipt(c):
    line = c.get("/api/scan", params={"code": "8906002082506"}).json()["line"]
    before = c.get("/api/items/2").json()["stock"]
    r = c.post("/api/sales", json={"lines": [{**line, "qty": 3}], "payment_mode": "CASH", "tendered": 200}).json()
    assert r["total"] == 150
    assert c.get("/api/items/2").json()["stock"] == before - 3
    d = c.get(f"/api/sales/{r['sale_id']}").json()
    g = d["gst"][0]
    assert g["rate"] == 5 and abs(g["taxable"] + g["cgst"] + g["sgst"] - 150) < 0.02
    html = c.get(f"/receipt/{r['sale_id']}?autoprint=0").text
    assert "TOTAL" in html and r["bill_no"] in html
    # cancel returns stock
    c.post(f"/api/sales/{r['sale_id']}/cancel", json={})
    assert c.get("/api/items/2").json()["stock"] == before


def test_purchase_typing_does_not_redraw_rows(c):
    # Redrawing the rows while typing threw the cursor out of the MRP box after
    # one digit. Typing must only update values; Enter moves to the next box.
    html = c.get("/purchase").text
    js = html[html.index('$("#lines").oninput'):html.index('$("#lines").onchange')]
    assert "render(" not in js


def test_purchase_screen_has_no_cost_and_qty_flow(c):
    # Cost column removed; code > Enter adds the row with Qty 1 and the cursor
    # in Qty; Enter in Qty goes back to the scan box.
    html = c.get("/purchase").text
    assert "Cost (per unit)" not in html and 'data-f="cost_price"' not in html
    assert "qty: 1, okQty: 1 }" in html
    assert 'focusBox(i, lines[i].mrp > 0 ? "qty" : "mrp")' in html
    assert '$("#scan").focus(); return;' in html


def test_purchase_without_cost_values_stock_at_selling_price(c):
    r = c.post("/api/purchases", json={"lines": [{"item_id": 2, "mrp": 60, "sell_price": 58, "qty": 2}]}).json()
    assert r["total"] == 116
    b = [x for x in c.get("/api/items/2").json()["batches"] if x["mrp"] == 60][0]
    assert b["cost_price"] == 58
    # stock and the batch MRP picker are unaffected
    assert c.get("/api/scan", params={"code": "8906002082506"}).json()["status"] == "choose"


def test_new_mrp_batch_then_fifo(c):
    # New stock of Sakthi ragi at a higher MRP -> both prices live -> picker
    c.post("/api/purchases", json={"supplier": "X", "lines": [{"item_id": 2, "mrp": 55, "sell_price": 55, "qty": 10}]})
    r = c.get("/api/scan", params={"code": "8906002082506"}).json()
    assert r["status"] == "choose" and r["options"][0]["mrp"] == 50  # oldest first


def test_rounding_and_discount(c):
    line = c.get("/api/scan", params={"code": "8908001921879"}).json()["line"]  # Rs 40
    r = c.post("/api/sales", json={"lines": [{**line, "qty": 1}], "discount": 0.6}).json()
    assert r["total"] == 39


def test_owner_pin_and_lan_guard(c):
    assert c.get("/api/owner/dashboard").status_code == 401
    d = c.get("/api/owner/dashboard", headers={"X-PIN": "1234"}).json()
    assert d["today"]["bills"] >= 1
    phone = TestClient(app, client=("192.168.1.50", 5000))
    assert phone.get("/api/sales").status_code == 403
    assert phone.get("/owner").status_code == 200


def test_alerts(c):
    a = c.get("/api/reports/alerts").json()
    names = [x["name"] for x in a["expiring"]]
    assert any("Asafoetida" in n for n in names)  # seeded to expire in 20 days
    assert any("Maggi" in x["name"] for x in a["low_stock"])


def test_misread_barcode(c):
    r = c.get("/api/scan", params={"code": "8906038500181"})
    assert r.status_code == 422 and "scan again" in r.json()["error"]


def test_billing_item_table(c):
    html = c.get("/").text
    for col in ["S.No", "Item name", "Unit", "MRP", "Rate", "Qty", "Disc", "GST %", "Amount"]:
        assert col in html
    assert "Net amount" in html
    r = c.get("/api/scan", params={"code": "8906002082506"}).json()
    line = r.get("line") or r["item"]  # single batch, or MRP picker when batches differ
    assert {"unit", "net_qty", "gst_rate"} <= line.keys()
    for o in [r["line"]] if "line" in r else r["options"]:
        assert o["price"] <= o["mrp"]
