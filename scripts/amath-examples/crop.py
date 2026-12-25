"""Crops the figures of transcribed worked examples from the book's pages into figs/ (for build.py).

    AMATH_BOOKS=<folder with the PDFs> python crop.py ps2            # every raw/ps2-*.json
    AMATH_BOOKS=<folder with the PDFs> python crop.py ps2 1-3        # only raw/ps2-1-3.json

A figure block is {"figure": {"file": "ps2-1-3-1.png", "page": <book PDF page>, "box": [x0, y0, x1, y1]}} with the box
in thousandths of the page. An optional "erase": [[x0, y0, x1, y1], ...] (also in thousandths) paints those parts
of the page white first, e.g. a note's dotted leader that runs into the figure. Needs PyMuPDF (pip install pymupdf).
"""
import glob, json, os, sys
import pymupdf

HERE = os.path.dirname(os.path.abspath(__file__))
BOOKS = {"pm1": "Pure_Math_1_CourseBook", "pm23": "Pure_Math_2&3_CourseBook_2018",
         "ps1": "Prob_and_Stat_1_CourseBook", "ps2": "Prob_and_Stat_2_CourseBook"}

book = sys.argv[1]
only = sys.argv[2] if len(sys.argv) > 2 else None
folder = os.environ.get("AMATH_BOOKS") or sys.exit("Set AMATH_BOOKS to the folder with the coursebook PDFs.")
doc = pymupdf.open(os.path.join(folder, BOOKS[book] + ".pdf"))
os.makedirs(os.path.join(HERE, "figs"), exist_ok=True)
n = 0
for path in sorted(glob.glob(os.path.join(HERE, "raw", f"{book}-{only or '*'}.json"))):
    ex = json.load(open(path, encoding="utf-8"))
    for b in ex.get("problem", []) + ex.get("answer", []):
        f = b.get("figure")
        if not isinstance(f, dict): continue
        page = doc[f["page"] - 1]
        r = page.rect
        for e in f.get("erase", []):
            page.draw_rect(pymupdf.Rect(r.x0 + r.width * e[0] / 1000, r.y0 + r.height * e[1] / 1000,
                                        r.x0 + r.width * e[2] / 1000, r.y0 + r.height * e[3] / 1000),
                           color=None, fill=(1, 1, 1), overlay=True)
        x0, y0, x1, y1 = f["box"]
        clip = pymupdf.Rect(r.x0 + r.width * x0 / 1000, r.y0 + r.height * y0 / 1000,
                            r.x0 + r.width * x1 / 1000, r.y0 + r.height * y1 / 1000)
        page.get_pixmap(dpi=200, clip=clip).save(os.path.join(HERE, "figs", f["file"]))
        n += 1
        print(f"{os.path.basename(path)}: {f['file']} from page {f['page']}")
print(n, "figures")
