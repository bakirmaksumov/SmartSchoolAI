"""
Exports the Math-materials texts that are not translated yet into small task files for a translator (a person or a
chat assistant): scripts/amath-i18n/todo/NNN.json. Formulas are already replaced by markers ⟦0⟧, ⟦1⟧ …, and each file
carries the glossary terms it needs. The translations come back as scripts/amath-i18n/done/NNN.json and are checked and
merged by import_done.py. See README.md.

  python scripts/amath-i18n/export_todo.py              # writes todo/ (and todo/_map.json, the English originals)
"""
import json, re, sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).parent))
import translate_amath as t  # noqa: E402

HERE = Path(__file__).parent
TODO = HERE / "todo"
MAX_CHARS = 7000


def main():
    files = sorted(p for p in t.DATA.rglob("*.json") if p.name not in t.SKIP_FILES)
    texts = []
    for f in files:
        for s in t.strings(json.loads(f.read_text(encoding="utf-8"))):
            if s not in texts and t.worth(s):
                texts.append(s)
    done = {lang: json.loads((t.OUT / f"{lang}.json").read_text(encoding="utf-8")) if (t.OUT / f"{lang}.json").exists() else {}
            for lang in ("uz", "ru")}
    todo = [s for s in texts if s not in done["uz"] or s not in done["ru"]]

    TODO.mkdir(exist_ok=True)
    for old in TODO.glob("*.json"):
        old.unlink()
    glossary = t.Glossary()
    mapping, chunk, size, n = {}, {}, 0, 0

    def flush():
        nonlocal chunk, size, n
        if not chunk:
            return
        n += 1
        masked = list(chunk.values())
        terms = {}
        for line_uz, line_ru in zip(glossary.lines(masked, "uz").splitlines(), glossary.lines(masked, "ru").splitlines()):
            if " = " in line_uz:
                en, uz = line_uz.split(" = ", 1)
                terms[en] = {"uz": uz, "ru": line_ru.split(" = ", 1)[1]}
        (TODO / f"{n:03}.json").write_text(json.dumps({"glossary": terms, "texts": chunk}, ensure_ascii=False, indent=1) + "\n", encoding="utf-8")
        chunk, size = {}, 0

    for i, s in enumerate(todo, 1):
        key = f"t{i:05}"
        masked, _ = t.mask(s)
        mapping[key] = s
        if chunk and size + len(masked) > MAX_CHARS:
            flush()
        chunk[key] = masked
        size += len(masked)
    flush()
    (TODO / "_map.json").write_text(json.dumps(mapping, ensure_ascii=False, indent=1) + "\n", encoding="utf-8")
    print(f"{len(todo)} texts to translate in {n} files under {TODO}")


if __name__ == "__main__":
    main()
