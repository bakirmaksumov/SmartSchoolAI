"""Builds Data/AMath/<book>/examples/<chapter>.json from raw/ and copies the figures to wwwroot/amath/examples/<book>/.

    python build.py ps1 3
"""
import json, re, shutil, sys
from pathlib import Path

sys.stdout.reconfigure(encoding="utf-8")
W = Path(__file__).resolve().parent                     # scripts/amath-examples: index.json, raw/, figs/
ROOT = W.parent.parent
TITLES = {"pm1": "Pure Mathematics 1 Coursebook (Cambridge University Press, 2018)",
          "pm23": "Pure Mathematics 2 & 3 Coursebook (Cambridge University Press, 2018)",
          "ps1": "Probability & Statistics 1 Coursebook (Cambridge University Press, 2018)",
          "ps2": "Probability & Statistics 2 Coursebook (Cambridge University Press, 2018)"}
OFFSET = 12  # pdf page - printed page, the same in the four books

book, chapter = sys.argv[1], int(sys.argv[2])
course = json.loads((ROOT / "Data/AMath/course.json").read_text(encoding="utf-8"))
ch = next(c for b in course["books"] if b["key"] == book for c in b["chapters"] if c["number"] == chapter)
content = ch["content"]                                   # e.g. ps1/variation.json
lesson = json.loads((ROOT / "Data/AMath" / content).read_text(encoding="utf-8"))
sections = [s["id"] for s in lesson["sections"]]
index = [o for o in json.loads((W / "index.json").read_text(encoding="utf-8"))
         if o["book"] == book and o["example"].split(".")[0] == str(chapter)]
fig_dir = ROOT / "wwwroot/amath/examples" / book
fig_dir.mkdir(parents=True, exist_ok=True)
overrides = json.loads((W / "sections.json").read_text(encoding="utf-8")) if (W / "sections.json").exists() else {}


def block(b, problems):
    out = {}
    if b.get("part"): out["part"] = b["part"]
    if "text" in b:
        text = re.sub(r"\s*\n\s*", " ", b["text"].strip())   # a printed line break inside a paragraph
        # A label at the start of a line of working ("Variance = …") is words, not maths: outside $…$, so it is translated.
        text = re.sub(r"^\$\\text\{([A-Za-z][^{}$]*?)\s*\}\s*", lambda m: m.group(1) + " $", text)
        if "**" in text: problems.append("** in text: " + text[:60])
        out["text"] = text
    elif "table" in b:
        out["rows"] = [[str(c).strip() for c in r] for r in b["table"]]
        out["head"] = b.get("head", "none")
    elif "figure" in b:
        f = b["figure"]["file"]
        if (W / "figs" / f).exists(): shutil.copyfile(W / "figs" / f, fig_dir / f)     # figs/ is not kept in git
        elif not (fig_dir / f).exists(): problems.append("figure missing: " + f)
        out["image"] = f"/amath/examples/{book}/{f}"
        out["alt"] = b.get("alt", "").strip() or "Diagram"
    else:
        problems.append("unknown block " + json.dumps(b)[:80])
    if b.get("note"): out["note"] = b["note"].strip()
    if b.get("gap"): out["gap"] = True
    return out


# The transcription keeps the printed lines, so a sentence of prose can run over several text blocks: those are joined
# into one block (a translation needs the whole sentence). A line of working ($= …$, $+ …$) stays on its own line.
LINK = (r"(the|of|a|an|to|and|or|at|then|that|is|are|be|in|for|with|on|by|than|as|so|from|if|which|between|when|there"
        r"|this|would|will|must|not|was|were|has|have|can|its|their|his|her|it|we|you|but|where|whereas|correction"
        r"|proportion|value)")


def continues(p, c):
    a, b = p.get("text"), c.get("text")
    if a is None or b is None or c.get("part") or c.get("gap") or (p.get("note") and c.get("note")): return False
    a, b = a.rstrip(), b.lstrip()
    if re.search(r"[.?!:]$", a) or (a.endswith("$") and not re.match(r"[a-z]", b)): return False
    if re.match(r"\$\s*[=+\-−<>]|\$\\(approx|leqslant|geqslant)", b): return False
    if a.endswith("$,") and b.startswith("$"): return False              # two lines of working
    return bool(re.match(r"[a-z‘(]", b) or re.search(r"(?i)\b" + LINK + r"$", a) or a.endswith(",")
                or re.match(r"\$[^$]*\$[.,;]?\s+[A-Za-z0-9]", b))       # a formula and then words: still the sentence


def joined(blocks):
    out = []
    for b in blocks:
        if out and continues(out[-1], b):
            prev = out[-1]
            prev["text"] = prev["text"].rstrip() + " " + b["text"].lstrip()
            if b.get("note"): prev["note"] = b["note"]
        else:
            out.append(b)
    return out


examples, problems = [], []
for o in sorted(index, key=lambda o: int(o["example"].split(".")[1])):
    raw = json.loads((W / "raw" / f"{book}-{o['example'].replace('.', '-')}.json").read_text(encoding="utf-8"))
    if raw.get("id") != o["example"]: problems.append(f"{o['example']}: id {raw.get('id')}")
    section = overrides.get(f"{book}-{o['example']}", o["section"])
    if section not in sections: problems.append(f"{o['example']}: section {section} not in {sections}")
    examples.append({
        "id": o["example"], "section": section,
        "source": {"printed": [raw["pages"][0] - OFFSET], "pdf": [raw["pages"][0]]},
        "problem": joined([block(b, problems) for b in raw["problem"]]),
        "answer": joined([block(b, problems) for b in raw["answer"]]),
    })

doc = {
    "chapter": lesson["key"], "version": 1,
    "source": {"book": book, "bookTitle": TITLES[book], "chapter": chapter, "reproduction": "book"},
    "notes": "The coursebook's worked examples as printed (used with the school's permission): transcribed from the page "
             "images, then read line by line against the pages. Figures are cropped from the pages.",
    "examples": examples,
}
out = ROOT / "Data/AMath" / book / "examples" / Path(content).name
out.parent.mkdir(parents=True, exist_ok=True)
out.write_text(json.dumps(doc, ensure_ascii=False, indent=1) + "\n", encoding="utf-8", newline="\n")
print(out.relative_to(ROOT), len(examples), "examples;", {s: sum(e["section"] == s for e in examples) for s in sections})
for p in problems: print("  !", p)
