from pathlib import Path
root = Path(__file__).resolve().parents[1]
body = (root / "work/cash-out-rubros.js").read_text().strip()
for name in ["cedi-current-inner.html", "cedi-legacy-purchases.html"]:
    path = root / "work" / name
    source = path.read_text()
    start = source.index("const cashOutRubros=")
    end = source.index("function bindCashOutForm(", start)
    path.write_text(source[:start] + body + "\n\n" + source[end:])
