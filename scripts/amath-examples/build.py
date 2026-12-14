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


examples, problems = [], []
for o in sorted(index, key=lambda o: int(o["example"].split(".")[1])):
    raw = json.loads((W / "raw" / f"{book}-{o['example'].replace('.', '-')}.json").read_text(encoding="utf-8"))
    if raw.get("id") != o["example"]: problems.append(f"{o['example']}: id {raw.get('id')}")
    section = overrides.get(f"{book}-{o['example']}", o["section"])
    if section not in sections: problems.append(f"{o['example']}: section {section} not in {sections}")
    examples.append({
        "id": o["example"], "section": section,
        "source": {"printed": [raw["pages"][0] - OFFSET], "pdf": [raw["pages"][0]]},
        "problem": [block(b, problems) for b in raw["problem"]],
        "answer": [block(b, problems) for b in raw["answer"]],
    })

doc = {
    "chapter": lesson["key"], "version": 1,
    "source": {"book": book, "bookTitle": TITLES[book], "chapter": chapter, "reproduction": "book"},
    "notes": "The coursebook's worked examples as printed (used with the school's permission): transcribed from the page "
             "images by google/gemini-3.1-pro-preview, then read against the pages. Figures are cropped from the pages.",
    "examples": examples,
}
out = ROOT / "Data/AMath" / book / "examples" / Path(content).name
out.parent.mkdir(parents=True, exist_ok=True)
out.write_text(json.dumps(doc, ensure_ascii=False, indent=1) + "\n", encoding="utf-8", newline="\n")
print(out.relative_to(ROOT), len(examples), "examples;", {s: sum(e["section"] == s for e in examples) for s in sections})
for p in problems: print("  !", p)
