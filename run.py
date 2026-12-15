"""Start Grocery POS and open it in the browser.

  python run.py            start normally
  python run.py --demo     load demo items first (empty database only)
  python run.py --no-browser
"""
import socket
import sys
import threading
import time
import webbrowser

PORT = 8765
URL = f"http://localhost:{PORT}/"


def port_in_use() -> bool:
    with socket.socket() as s:
        return s.connect_ex(("127.0.0.1", PORT)) == 0


def open_browser():
    time.sleep(1.5)
    # Chrome/Edge in app mode feel like a desktop app (no tabs, no address bar).
    webbrowser.open(URL)


def main():
    # Windowed .exe has no console: send output to a log file instead of crashing.
    if sys.stdout is None or sys.stderr is None:
        from app.db import data_dir
        log = open(data_dir() / "pos.log", "a", buffering=1, encoding="utf-8")
        sys.stdout = sys.stderr = log
    if port_in_use():  # already running: just bring up the window
        webbrowser.open(URL)
        return
    if "--demo" in sys.argv:
        from app import seed
        seed.run()
    import uvicorn
    from app.main import app
    if "--no-browser" not in sys.argv:
        threading.Thread(target=open_browser, daemon=True).start()
    # 0.0.0.0 so the owner's phone on the shop Wi-Fi can open /owner
    uvicorn.run(app, host="0.0.0.0", port=PORT, log_level="warning")


if __name__ == "__main__":
    main()
