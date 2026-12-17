"""SQLite storage. One file, lives in the data folder, backed up daily."""
import os
import shutil
import sqlite3
import sys
from datetime import date
from pathlib import Path

SCHEMA = """
PRAGMA foreign_keys = ON;

CREATE TABLE IF NOT EXISTS settings (
    key   TEXT PRIMARY KEY,
    value TEXT
);

CREATE TABLE IF NOT EXISTS items (
    id             INTEGER PRIMARY KEY,
    name           TEXT NOT NULL,
    brand          TEXT,
    net_qty        REAL,              -- e.g. 500
    unit           TEXT DEFAULT 'g',  -- g, kg, ml, l, pc
    hsn            TEXT,
    gst_rate       REAL DEFAULT 5,    -- percent, prices are GST-inclusive
    plu            TEXT UNIQUE,       -- short code for loose / no-barcode items
    sold_by_weight INTEGER DEFAULT 0, -- 1 = price is per kg
    reorder_level  REAL DEFAULT 0,
    active         INTEGER DEFAULT 1
);

-- One item can have many barcodes (single pack, multipack, old/new artwork).
CREATE TABLE IF NOT EXISTS barcodes (
    barcode   TEXT PRIMARY KEY,      -- TEXT: keeps leading zeros
    item_id   INTEGER NOT NULL REFERENCES items(id),
    pack_qty  REAL NOT NULL DEFAULT 1  -- 4 = this code is a 4-pack of the item
);

-- Price lives on the batch. Same barcode can have several live batches
-- (old stock at Rs 91, new stock at Rs 95) until the old one sells out.
CREATE TABLE IF NOT EXISTS batches (
    id          INTEGER PRIMARY KEY,
    item_id     INTEGER NOT NULL REFERENCES items(id),
    batch_no    TEXT,
    mrp         REAL NOT NULL,
    sell_price  REAL NOT NULL,       -- must be <= MRP
    cost_price  REAL DEFAULT 0,
    expiry      TEXT,                -- YYYY-MM-DD, nullable
    qty         REAL NOT NULL DEFAULT 0,  -- in item units (packs, or kg if by weight)
    received_on TEXT NOT NULL,
    active      INTEGER NOT NULL DEFAULT 1
);
CREATE INDEX IF NOT EXISTS ix_batches_item ON batches(item_id, active);

CREATE TABLE IF NOT EXISTS suppliers (
    id     INTEGER PRIMARY KEY,
    name   TEXT NOT NULL UNIQUE,
    gstin  TEXT,
    phone  TEXT
);

CREATE TABLE IF NOT EXISTS purchases (
    id          INTEGER PRIMARY KEY,
    supplier_id INTEGER REFERENCES suppliers(id),
    invoice_no  TEXT,
    pdate       TEXT NOT NULL,
    total       REAL NOT NULL DEFAULT 0,
    created_at  TEXT NOT NULL DEFAULT (datetime('now','localtime'))
);

CREATE TABLE IF NOT EXISTS purchase_lines (
    id          INTEGER PRIMARY KEY,
    purchase_id INTEGER NOT NULL REFERENCES purchases(id),
    batch_id    INTEGER NOT NULL REFERENCES batches(id),
    qty         REAL NOT NULL,
    cost_price  REAL NOT NULL
);

CREATE TABLE IF NOT EXISTS sales (
    id           INTEGER PRIMARY KEY,
    bill_no      TEXT NOT NULL UNIQUE,
    ts           TEXT NOT NULL DEFAULT (datetime('now','localtime')),
    item_count   INTEGER NOT NULL,
    gross        REAL NOT NULL,       -- sum of line totals
    discount     REAL NOT NULL DEFAULT 0,
    round_off    REAL NOT NULL DEFAULT 0,
    total        REAL NOT NULL,       -- amount payable
    payment_mode TEXT NOT NULL DEFAULT 'CASH',  -- CASH / UPI / CARD
    tendered     REAL,
    customer     TEXT,
    cancelled    INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS ix_sales_ts ON sales(ts);

CREATE TABLE IF NOT EXISTS sale_lines (
    id        INTEGER PRIMARY KEY,
    sale_id   INTEGER NOT NULL REFERENCES sales(id),
    item_id   INTEGER NOT NULL REFERENCES items(id),
    batch_id  INTEGER REFERENCES batches(id),
    name      TEXT NOT NULL,
    qty       REAL NOT NULL,
    stock_qty REAL NOT NULL,          -- qty taken from batch (qty x pack_qty)
    mrp       REAL NOT NULL,
    price     REAL NOT NULL,
    gst_rate  REAL NOT NULL,
    hsn       TEXT,
    line_total REAL NOT NULL
);
"""

DEFAULT_SETTINGS = {
    "shop_name": "My Grocery Store",
    "shop_address": "Main Road, Pudukkottai",
    "shop_phone": "",
    "shop_gstin": "",
    "upi_id": "",                # e.g. shopname@okaxis -> QR on receipt
    "receipt_width_mm": "80",    # 58 or 80
    "receipt_footer": "Thank you! Visit again.",
    "owner_pin": "1234",
    "bill_prefix": "B",
    "expiry_alert_days": "30",
    "allow_negative_stock": "1",
    "lan_owner_only": "1",       # other PCs/phones may only open the owner page
    "phone_billing": "1",        # Android app may make bills (needs the owner PIN)
}


def base_dir() -> Path:
    """Folder holding static files (works inside a PyInstaller bundle)."""
    if getattr(sys, "frozen", False):
        return Path(sys._MEIPASS)  # type: ignore[attr-defined]
    return Path(__file__).resolve().parent.parent


def data_dir() -> Path:
    env = os.environ.get("POS_DATA_DIR")
    if env:
        d = Path(env)
    elif os.name == "nt":
        d = Path(os.environ.get("LOCALAPPDATA", Path.home())) / "GroceryPOS"
    else:
        d = base_dir() / "data"
    d.mkdir(parents=True, exist_ok=True)
    return d


def db_path() -> Path:
    return data_dir() / "pos.db"


def connect(path: Path | None = None) -> sqlite3.Connection:
    con = sqlite3.connect(path or db_path(), check_same_thread=False, timeout=10)
    con.row_factory = sqlite3.Row
    con.execute("PRAGMA foreign_keys = ON")
    con.execute("PRAGMA journal_mode = WAL")
    return con


def init(con: sqlite3.Connection) -> None:
    con.executescript(SCHEMA)
    for k, v in DEFAULT_SETTINGS.items():
        con.execute("INSERT OR IGNORE INTO settings(key, value) VALUES (?, ?)", (k, v))
    con.commit()


def daily_backup(keep: int = 30) -> Path | None:
    """Copy the DB to backups/pos-YYYY-MM-DD.db once a day; keep the last N."""
    src = db_path()
    if not src.exists():
        return None
    bdir = data_dir() / "backups"
    bdir.mkdir(exist_ok=True)
    dest = bdir / f"pos-{date.today().isoformat()}.db"
    if not dest.exists():
        src_con = sqlite3.connect(src)
        dst_con = sqlite3.connect(dest)
        src_con.backup(dst_con)  # safe online backup, even with WAL
        dst_con.close()
        src_con.close()
    old = sorted(bdir.glob("pos-*.db"))[:-keep]
    for f in old:
        shutil.os.remove(f)
    return dest
