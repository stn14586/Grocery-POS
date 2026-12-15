"""Barcode helpers: EAN/UPC validation and weighing-scale barcode parsing."""


def ean_check_digit(body: str) -> int:
    """Check digit for a GTIN body (all digits except the last)."""
    total = 0
    # Weights alternate 3,1,3,1... starting from the rightmost body digit.
    for i, ch in enumerate(reversed(body)):
        total += int(ch) * (3 if i % 2 == 0 else 1)
    return (10 - total % 10) % 10


def is_valid_gtin(code: str) -> bool:
    """True for a valid EAN-8, UPC-A (12), EAN-13 or GTIN-14."""
    if not code.isdigit() or len(code) not in (8, 12, 13, 14):
        return False
    return ean_check_digit(code[:-1]) == int(code[-1])


def parse_scale_barcode(code: str, prefixes=("21", "22", "23", "24", "25", "26", "27", "28", "29")):
    """Parse an in-store weighing-scale label.

    Format (most Indian label scales, e.g. Essae): PP CCCCC WWWWW K
      PP     = prefix 21-29 (store-internal range)
      CCCCC  = PLU / item code
      WWWWW  = weight in grams
      K      = EAN check digit
    Returns {"plu": str, "grams": int} or None if not a scale barcode.
    """
    if len(code) != 13 or not code.isdigit() or code[:2] not in prefixes:
        return None
    if not is_valid_gtin(code):
        return None
    return {"plu": code[2:7].lstrip("0") or "0", "grams": int(code[7:12])}


def normalise(code: str) -> str:
    """Trim scanner noise; keep leading zeros (store as text, never int)."""
    return "".join(ch for ch in code.strip() if ch.isalnum())
