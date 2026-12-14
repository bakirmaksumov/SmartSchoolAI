"""
Exports the Math-materials texts that are not translated yet into small task files for a translator (a person or a
chat assistant): scripts/amath-i18n/todo/NNN.json. Formulas are already replaced by markers ⟦0⟧, ⟦1⟧ …, and each file
carries the glossary terms it needs. The translations come back as scripts/amath-i18n/done/NNN.json and are checked and
merged by import_done.py. See README.md.

  python scripts/amath-i18n/export_todo.py              # writes todo/ (and todo/_map.json, the English originals)
  python scripts/amath-i18n/export_todo.py --append     # adds only the new texts, after the last id and file

Without --append the ids start again at t00001: done/ files from an earlier export then no longer match _map.json.
Use --append whenever done/ holds translations that are not merged with --update yet.
"""
import json, re, sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).parent))
import translate_amath as t  # noqa: E402

HERE = Path(__file__).parent
TODO = HERE / "todo"
MAX_CHARS = 7000


def main():
    append = "--append" in sys.argv[1:]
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
    mapping, first, n = {}, 1, 0
    if append:
        mapping = json.loads((TODO / "_map.json").read_text(encoding="utf-8"))
        known = set(mapping.values())
        todo = [s for s in todo if s not in known]                      # already in a task file, waiting for done/
        first = max((int(k[1:]) for k in mapping), default=0) + 1
        n = max((int(p.stem) for p in TODO.glob("[0-9]*.json")), default=0)
    else:
        for old in TODO.glob("*.json"):
            old.unlink()
    glossary = t.Glossary()
    chunk, size = {}, 0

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

    for i, s in enumerate(todo, first):
        key = f"t{i:05}"
        masked, _ = t.mask(s)
        mapping[key] = s
        if chunk and size + len(masked) > MAX_CHARS:
            flush()
        chunk[key] = masked
        size += len(masked)
    flush()
    (TODO / "_map.json").write_text(json.dumps(mapping, ensure_ascii=False, indent=1) + "\n", encoding="utf-8")
    print(f"{len(todo)} texts to translate, up to todo/{n:03}.json under {TODO}")


if __name__ == "__main__":
    main()
