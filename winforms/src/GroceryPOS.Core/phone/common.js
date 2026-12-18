// Shared helpers for all pages.
const $ = (s, el = document) => el.querySelector(s);
const $$ = (s, el = document) => [...el.querySelectorAll(s)];
const esc = s => String(s ?? "").replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
const money = n => (Number(n) || 0).toLocaleString("en-IN", { minimumFractionDigits: 2, maximumFractionDigits: 2 });
const today = () => new Date().toLocaleDateString("en-CA");

async function api(path, opts = {}) {
  const init = { headers: { "Content-Type": "application/json", ...(opts.headers || {}) }, method: opts.method || "GET" };
  if (opts.body !== undefined) { init.body = JSON.stringify(opts.body); init.method = opts.method || "POST"; }
  const r = await fetch(path, init);
  let data = null;
  try { data = await r.json(); } catch { }
  if (!r.ok) { const e = new Error((data && (data.error || data.detail)) || r.statusText); e.status = r.status; e.data = data; throw e; }
  return data;
}

function toast(msg, err = false) {
  let t = $(".toast");
  if (!t) { t = document.createElement("div"); t.className = "toast"; document.body.append(t); }
  t.textContent = msg; t.classList.toggle("err", err); t.classList.add("show");
  clearTimeout(t._h); t._h = setTimeout(() => t.classList.remove("show"), err ? 4000 : 2200);
  if (err) beep();
}

function beep() {
  try {
    const a = new (window.AudioContext || window.webkitAudioContext)(), o = a.createOscillator();
    o.frequency.value = 330; o.connect(a.destination); o.start(); setTimeout(() => { o.stop(); a.close(); }, 180);
  } catch { }
}

function nav(active) {
  const links = [["/", "Billing", "F1"], ["/purchase", "Purchase"], ["/items", "Items & Stock"], ["/reports", "Reports"], ["/settings", "Settings"]];
  const n = document.createElement("nav");
  n.innerHTML = `<span class="logo">🛒 Grocery POS</span>` +
    links.map(([h, t]) => `<a href="${h}" class="${h === active ? "on" : ""}">${t}</a>`).join("") +
    `<span class="sp"></span><span class="clock"></span>`;
  document.body.prepend(n);
  const c = $(".clock", n), tick = () => c.textContent = new Date().toLocaleString("en-IN", { weekday: "short", day: "2-digit", month: "short", hour: "2-digit", minute: "2-digit" });
  tick(); setInterval(tick, 20000);
}

function modal(html) {
  let bg = $("#modal");
  if (!bg) { bg = document.createElement("div"); bg.id = "modal"; bg.className = "modal-bg"; document.body.append(bg); }
  bg.innerHTML = `<div class="modal">${html}</div>`;
  bg.classList.add("show");
  return bg.firstElementChild;
}
function closeModal() { const bg = $("#modal"); if (bg) { bg.classList.remove("show"); bg.innerHTML = ""; } }

const GST_RATES = [0, 5, 12, 18, 28];

// Item editor used from Billing (quick-add) and Items page.
function itemForm(it = {}, onSaved) {
  const m = modal(`<h2>${it.id ? "Edit item" : "New item"}</h2>
   <div class="grid" style="grid-template-columns:1fr 1fr">
    <label style="grid-column:1/3">Item name * <input id="f_name" value="${esc(it.name)}" placeholder="e.g. Sakthi Ragi Flour 500g"></label>
    <label>Brand <input id="f_brand" value="${esc(it.brand)}"></label>
    <label>HSN code <input id="f_hsn" value="${esc(it.hsn)}"></label>
    <label>Net quantity <input id="f_netqty" type="number" step="any" value="${it.net_qty ?? ""}"></label>
    <label>Unit <select id="f_unit">${["g", "kg", "ml", "l", "pc"].map(u => `<option ${u === (it.unit || "g") ? "selected" : ""}>${u}</option>`).join("")}</select></label>
    <label>GST % (price includes GST) <select id="f_gst">${GST_RATES.map(r => `<option ${r == (it.gst_rate ?? 5) ? "selected" : ""}>${r}</option>`).join("")}</select></label>
    <label>Reorder when stock ≤ <input id="f_reorder" type="number" step="any" value="${it.reorder_level ?? 0}"></label>
    <label>PLU (short code for loose items) <input id="f_plu" value="${esc(it.plu)}"></label>
    <label style="flex-direction:row;align-items:center;gap:8px;margin-top:20px"><input id="f_weight" type="checkbox" ${it.sold_by_weight ? "checked" : ""}> Sold by weight (price per kg)</label>
    <label style="grid-column:1/3">Barcode <input id="f_barcode" value="${esc(it._newBarcode || "")}" placeholder="Scan pack barcode (optional)"></label>
   </div>
   ${(it.barcodes || []).length ? `<p class="small muted">Existing barcodes: ${it.barcodes.map(b => esc(b.barcode) + (b.pack_qty > 1 ? ` (pack of ${b.pack_qty})` : "")).join(", ")}</p>` : ""}
   <div class="row" style="justify-content:flex-end;margin-top:14px"><button onclick="closeModal()">Cancel</button><button class="primary" id="f_save">Save item</button></div>`);
  $("#f_name", m).focus();
  $("#f_save", m).onclick = async () => {
    const body = {
      id: it.id, name: $("#f_name").value, brand: $("#f_brand").value, hsn: $("#f_hsn").value,
      net_qty: parseFloat($("#f_netqty").value) || null, unit: $("#f_unit").value, gst_rate: parseFloat($("#f_gst").value),
      reorder_level: parseFloat($("#f_reorder").value) || 0, plu: $("#f_plu").value, sold_by_weight: $("#f_weight").checked,
      barcodes: $("#f_barcode").value.trim() ? [{ barcode: $("#f_barcode").value.trim(), pack_qty: 1 }] : []
    };
    try { const saved = await api("/api/items", { body }); closeModal(); toast("Item saved"); onSaved && onSaved(saved); }
    catch (e) { toast(e.message, true); }
  };
}
