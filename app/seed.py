"""Demo data using real barcodes from the shop's shelves. Run: python -m app.seed"""
from datetime import date, timedelta

from . import db, services as S

DEMO = [
    # name, brand, net_qty, unit, hsn, gst, barcodes [(code, pack)], mrp, sell, cost, expiry_days, qty, reorder
    ("Samba Wheat Rava 500g", "Apoorva", 500, "g", "1103", 5, [("8906038500180", 1)], 91, 85, 72, 400, 24, 6),
    ("Ragi Flour 500g", "Sakthi", 500, "g", "1102", 5, [("8906002082506", 1)], 50, 50, 42, 60, 30, 8),
    ("Bombay Rava 500g", "Naga", 500, "g", "1103", 5, [("8906011830068", 1)], 52.5, 52, 45, 32, 20, 6),
    ("Hamam Soap 100g", "HUL", 100, "g", "3401", 18, [("8909106059160", 1)], 42, 40, 34, 800, 48, 12),
    ("Karich Murich 140g", "Sri Sai", 140, "g", "1905", 12, [("8908001921879", 1)], 40, 40, 33, 100, 15, 5),
    ("Maggi Noodles 560g", "Nestle", 560, "g", "1902", 12, [("8901058023800", 1)], 120, 118, 102, 180, 2, 4),
    ("Asafoetida Powder 50g", "Super Fine", 50, "g", "0910", 5, [("8908001393102", 1)], 85, 85, 70, 20, 10, 3),
]
LOOSE = [
    # name, plu, gst, price per kg, cost per kg, stock kg
    ("Toor Dal (loose)", "101", 0, 160, 138, 40),
    ("Sugar (loose)", "102", 5, 46, 41, 100),
    ("Raw Rice Ponni (loose)", "103", 0, 62, 54, 200),
]


def run():
    con = db.connect()
    db.init(con)
    if con.execute("SELECT COUNT(*) FROM items").fetchone()[0]:
        print("Items already exist - skipping demo data")
        return
    lines = []
    for name, brand, nq, unit, hsn, gst, codes, mrp, sp, cost, exp, qty, rl in DEMO:
        it = S.save_item(con, {"name": name, "brand": brand, "net_qty": nq, "unit": unit, "hsn": hsn,
                               "gst_rate": gst, "reorder_level": rl,
                               "barcodes": [{"barcode": c, "pack_qty": p} for c, p in codes]})
        lines.append({"item_id": it["id"], "mrp": mrp, "sell_price": sp, "cost_price": cost, "qty": qty,
                      "expiry": (date.today() + timedelta(days=exp)).isoformat(), "batch_no": "DEMO1"})
    for name, plu, gst, pkg, ckg, stock in LOOSE:
        it = S.save_item(con, {"name": name, "plu": plu, "gst_rate": gst, "unit": "kg", "net_qty": 1,
                               "sold_by_weight": 1, "reorder_level": 10})
        lines.append({"item_id": it["id"], "mrp": pkg, "sell_price": pkg, "cost_price": ckg, "qty": stock})
    S.save_purchase(con, {"supplier": "Demo Distributor", "invoice_no": "DEMO-001", "lines": lines})
    # A second, newer batch of rava at a higher MRP: shows the MRP picker on scan.
    S.save_purchase(con, {"supplier": "Demo Distributor", "invoice_no": "DEMO-002", "lines": [
        {"item_id": 1, "mrp": 95, "sell_price": 90, "cost_price": 76, "qty": 24, "batch_no": "SS11",
         "expiry": (date.today() + timedelta(days=450)).isoformat()}]})
    print("Demo data loaded:", len(lines), "items")
    con.close()


if __name__ == "__main__":
    run()
