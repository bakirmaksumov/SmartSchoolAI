# Worked examples of the four coursebooks: example number -> book, pdf page, section (last section heading before it).
import json, re, sys, collections
sys.stdout.reconfigure(encoding="utf-8")
import os
HERE = os.path.dirname(os.path.abspath(__file__))
W = HERE.replace("\\", "/") + "/"
TEXT = os.environ.get("AMATH_BOOKS_TEXT", W)          # pdftotext -layout output of each book: <name>.txt
BOOKS = {"pm1": "Pure_Math_1_CourseBook", "pm23": "Pure_Math_2&3_CourseBook_2018",
         "ps1": "Prob_and_Stat_1_CourseBook", "ps2": "Prob_and_Stat_2_CourseBook"}
course = json.load(open(os.path.join(HERE, "..", "..", "Data", "AMath", "course.json"), encoding="utf-8"))
known = {b["key"]: [re.sub(r"\s+", " ", x) for c in b["chapters"] for x in c["sections"]] for b in course["books"]}
out = []
for book, name in BOOKS.items():
    pages = open(os.path.join(TEXT, name + ".txt"), encoding="utf-8", errors="replace").read().split("\f")
    sec = None
    for pno, page in enumerate(pages, 1):
        for line in page.splitlines():
            flat = re.sub(r"\s+", " ", line.strip())
            # a long heading wraps onto a second line, so its first line is only the start of the title
            hit = next((k for k in known[book] if pno >= 15 and (flat.lower().startswith(k.lower())
                        or (len(flat) >= 25 and k.lower().startswith(flat.lower())))), None)
            if hit:
                sec = hit.split(" ")[0]
            m = re.search(r"WORKED EXAMPLE (\d{1,2}\.\d{1,2})", line)
            if m:
                ex = m.group(1)
                if pno < 15: continue          # the sample pages of "How to use this book"
                s = sec if sec and sec.split(".")[0] == ex.split(".")[0] else ex.split(".")[0] + ".1"
                out.append({"book": book, "example": ex, "pdf": pno, "section": s})
json.dump(out, open(W + "index.json", "w", encoding="utf-8"), indent=1)
c = collections.Counter((o["book"], o["section"] is None) for o in out)
print(len(out), c)
for o in out:
    if o["section"] is None: print("no section", o)
dup = collections.Counter((o["book"], o["example"]) for o in out)
print("dups", [k for k, v in dup.items() if v > 1][:10])
