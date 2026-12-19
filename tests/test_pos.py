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
    assert 'ROW_ORDER = ["batch_no", "mrp", "sell_price", "cost_price", "expiry", "qty"]' in html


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
    # code > Enter > Qty 1 with the cursor in Qty > Enter > next item
    assert "q.focus(); q.select();" in html
    assert 'e.target.blur(); focusScan();' in html
    r = c.get("/api/scan", params={"code": "8906002082506"}).json()
    line = r.get("line") or r["item"]  # single batch, or MRP picker when batches differ
    assert {"unit", "net_qty", "gst_rate"} <= line.keys()
    for o in [r["line"]] if "line" in r else r["options"]:
        assert o["price"] <= o["mrp"]


def test_phone_billing_api(c):
    # The Android app reaches only /m and the PIN-protected /api/owner/ API from the shop Wi-Fi.
    phone = TestClient(app, client=("192.168.1.50", 5000))
    pin = {"X-PIN": "1234"}
    assert phone.get("/m").status_code == 200
    assert phone.get("/api/owner/scan", params={"code": "8906002082506"}).status_code == 401
    assert phone.get("/api/owner/info", headers=pin).json()["phone_billing"] is True
    # two MRPs in stock -> picker, same as the counter
    r = phone.get("/api/owner/scan", params={"code": "8906038500180"}, headers=pin).json()
    assert r["status"] == "choose"
    # misread EAN is refused
    assert phone.get("/api/owner/scan", params={"code": "8906038500181"}, headers=pin).status_code == 422
    # scale label (starts with 2) carries the weight
    r = phone.get("/api/owner/scan", params={"code": "2100101005008"}, headers=pin).json()
    assert r["line"]["qty"] == 0.5
    # pick by name search -> by item id
    hit = phone.get("/api/owner/items", params={"q": "Karich"}, headers=pin).json()[0]
    # voice search: words in any order, with the size spoken apart
    said = phone.get("/api/owner/items", params={"q": "flour ragi 500"}, headers=pin).json()
    assert [r["name"] for r in said] == ["Ragi Flour 500g"]
    line = phone.get("/api/owner/scan", params={"item_id": hit["id"]}, headers=pin).json()["line"]
    # never above MRP
    bad = phone.post("/api/owner/sales", json={"lines": [{**line, "price": line["mrp"] + 1}]}, headers=pin)
    assert bad.status_code == 400 and "above MRP" in bad.json()["error"]
    r = phone.post("/api/owner/sales", json={"lines": [line], "payment_mode": "UPI"}, headers=pin).json()
    d = phone.get(f"/api/owner/sales/{r['sale_id']}", headers=pin).json()
    assert d["bill_no"] == r["bill_no"] and d["customer"] == "Phone"
    # the normal billing API stays closed to other devices
    assert phone.post("/api/sales", json={"lines": [line]}).status_code == 403
    # owner can switch phone billing off
    c.post("/api/settings", json={"phone_billing": "0"})
    assert phone.get("/api/owner/scan", params={"code": "8906002082506"}, headers=pin).status_code == 403
    c.post("/api/settings", json={"phone_billing": "1"})


def test_lan_address(c):
    r = c.get("/api/lan-address").json()
    assert r["port"] == 8765 and isinstance(r["ips"], list)


def test_phone_quick_add_new_barcode(c):
    # Scanning a new barcode on the phone: add name, MRP, selling and purchase price in one step.
    phone = TestClient(app, client=("192.168.1.51", 5000))
    pin = {"X-PIN": "1234"}
    code = "8901234567890"
    assert phone.get("/api/owner/scan", params={"code": code}, headers=pin).status_code == 404
    body = {"barcode": code, "name": "Test Biscuit 100g", "plu": "777", "mrp": 30, "sell_price": 28, "cost_price": 24}
    # selling above MRP is refused and leaves nothing behind
    bad = phone.post("/api/owner/items", json={**body, "sell_price": 31}, headers=pin)
    assert bad.status_code == 400 and "above MRP" in bad.json()["error"]
    assert phone.get("/api/owner/scan", params={"code": code}, headers=pin).status_code == 404
    # misread barcode refused
    assert phone.post("/api/owner/items", json={**body, "barcode": "8901234567891"}, headers=pin).status_code == 422
    r = phone.post("/api/owner/items", json=body, headers=pin).json()
    assert r["status"] == "ok" and r["line"]["mrp"] == 30 and r["line"]["price"] == 28
    # now a normal scan finds it, and the same barcode cannot be added twice
    assert phone.get("/api/owner/scan", params={"code": code}, headers=pin).json()["line"]["name"] == "Test Biscuit 100g"
    assert phone.post("/api/owner/items", json=body, headers=pin).status_code == 409
    assert phone.post("/api/owner/items", json=body).status_code == 401
    # the PLU works as a typed code too, and cannot be reused
    assert phone.get("/api/owner/scan", params={"code": "777"}, headers=pin).json()["line"]["name"] == "Test Biscuit 100g"
    dup = phone.post("/api/owner/items", json={**body, "barcode": "8901234567906"}, headers=pin)
    assert dup.status_code == 409 and "PLU" in dup.json()["error"]
