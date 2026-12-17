# Grocery POS

Offline barcode billing for a single-counter grocery store: EAN scanning with batch-wise MRP,
purchase entry with expiry, GST thermal receipts with UPI QR, stock & expiry alerts,
and a PIN-protected owner view for the phone.

**Stack:** Python · FastAPI · SQLite · plain HTML/JS. Ships as a Windows installer built by GitHub Actions.

```bash
pip install -r requirements.txt
python run.py --demo      # http://localhost:8765
pytest -q
```

- [Requirements](docs/REQUIREMENTS.md)
- [Developer guide: cloud testing, installer, shop setup](docs/GUIDE.md)
- [VSV Bill Android app](docs/ANDROID.md)
