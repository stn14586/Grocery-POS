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

-- ---------------------------------------------------------------- added by the WinForms app
-- Only new tables: the web app ignores them, so both can open the same pos.db.

CREATE TABLE IF NOT EXISTS customers (
    id      INTEGER PRIMARY KEY,
    name    TEXT NOT NULL,
    mobile  TEXT,
    created TEXT NOT NULL DEFAULT (datetime('now','localtime'))
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_customers_name ON customers(name COLLATE NOCASE);

-- One row per payment mode on a bill (split payment). A bill made by the web app has none:
-- then sales.payment_mode / sales.total say how it was paid.
CREATE TABLE IF NOT EXISTS sale_payments (
    id          INTEGER PRIMARY KEY,
    sale_id     INTEGER NOT NULL REFERENCES sales(id),
    mode        TEXT NOT NULL,                 -- CASH / UPI / CARD / CREDIT
    amount      REAL NOT NULL,
    customer_id INTEGER REFERENCES customers(id)   -- set on CREDIT rows
);
CREATE INDEX IF NOT EXISTS ix_sale_payments_sale ON sale_payments(sale_id);

-- Every edit, cancel and duplicate print of a bill.
CREATE TABLE IF NOT EXISTS sale_log (
    id      INTEGER PRIMARY KEY,
    sale_id INTEGER NOT NULL REFERENCES sales(id),
    ts      TEXT NOT NULL DEFAULT (datetime('now','localtime')),
    action  TEXT NOT NULL,                     -- EDIT / CANCEL / PRINT / REPRINT
    note    TEXT
);
CREATE INDEX IF NOT EXISTS ix_sale_log_sale ON sale_log(sale_id);

-- How a purchase was paid (vvmbill asks Credit / Cash / UPI when it is saved) and its note.
-- A purchase made by the web app has no row here.
CREATE TABLE IF NOT EXISTS purchase_info (
    purchase_id INTEGER PRIMARY KEY REFERENCES purchases(id),
    pay_mode    TEXT NOT NULL,                 -- CREDIT / CASH / UPI
    note        TEXT
);

-- Money a credit customer pays back (vvmbill's customer collection). less = written off (owner PIN).
-- What a customer owes = CREDIT parts of their bills (not cancelled) - amount - less.
CREATE TABLE IF NOT EXISTS customer_payments (
    id          INTEGER PRIMARY KEY,
    customer_id INTEGER NOT NULL REFERENCES customers(id),
    ts          TEXT NOT NULL DEFAULT (datetime('now','localtime')),
    mode        TEXT NOT NULL,                 -- CASH (into the drawer) / UPI
    amount      REAL NOT NULL DEFAULT 0,
    less        REAL NOT NULL DEFAULT 0,
    note        TEXT
);
CREATE INDEX IF NOT EXISTS ix_customer_payments_cust ON customer_payments(customer_id);

-- Every price or stock correction made in Items & stock (MRP, selling price, qty, expiry, live).
CREATE TABLE IF NOT EXISTS batch_changes (
    id        INTEGER PRIMARY KEY,
    batch_id  INTEGER NOT NULL REFERENCES batches(id),
    ts        TEXT NOT NULL DEFAULT (datetime('now','localtime')),
    field     TEXT NOT NULL,                 -- mrp / sell_price / qty / expiry / active
    old_value TEXT,
    new_value TEXT,
    note      TEXT
);
CREATE INDEX IF NOT EXISTS ix_batch_changes_batch ON batch_changes(batch_id);

-- Shop expenses (vvmbill's F3). A head is what it was for (Tea & snacks, Electricity ...).
CREATE TABLE IF NOT EXISTS expense_heads (
    id     INTEGER PRIMARY KEY,
    name   TEXT NOT NULL,
    active INTEGER NOT NULL DEFAULT 1
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_expense_heads_name ON expense_heads(name COLLATE NOCASE);

CREATE TABLE IF NOT EXISTS expenses (
    id       INTEGER PRIMARY KEY,
    ts       TEXT NOT NULL DEFAULT (datetime('now','localtime')),
    head_id  INTEGER NOT NULL REFERENCES expense_heads(id),
    amount   REAL NOT NULL,
    mode     TEXT NOT NULL,                  -- CASH (out of the drawer) / UPI
    note     TEXT,
    deleted  INTEGER NOT NULL DEFAULT 0      -- 1 = deleted; the row stays for the log
);
CREATE INDEX IF NOT EXISTS ix_expenses_ts ON expenses(ts);

-- The expense as it was before each change or delete.
CREATE TABLE IF NOT EXISTS expense_log (
    id         INTEGER PRIMARY KEY,
    expense_id INTEGER NOT NULL REFERENCES expenses(id),
    ts         TEXT NOT NULL DEFAULT (datetime('now','localtime')),
    action     TEXT NOT NULL,                -- EDIT / DELETE
    before     TEXT NOT NULL
);

-- Bills and new items the VSV Bill phone app made offline, by the phone's own id (uid), so a sync that is
-- sent twice (the reply was lost on the Wi-Fi) never saves the same bill or item twice.
CREATE TABLE IF NOT EXISTS phone_sync (
    uid    TEXT PRIMARY KEY,
    kind   TEXT NOT NULL,                  -- BILL / ITEM
    pc_id  INTEGER NOT NULL,               -- sales.id or items.id
    ts     TEXT NOT NULL DEFAULT (datetime('now','localtime')),
    note   TEXT
);
