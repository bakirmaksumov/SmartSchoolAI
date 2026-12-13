"""
Checks the translations in scripts/amath-i18n/done/NNN.json and merges the good ones into Data/I18n/amath/{uz,ru}.json.
A translation is refused when a formula marker is missing, repeated or invented, or (Uzbek) when it uses ' instead of ‘.
Texts already in the dictionaries are kept (a correction by hand is never overwritten).

  python scripts/amath-i18n/import_done.py            # check and merge; lists every refused text
  python scripts/amath-i18n/import_done.py --check    # check only
"""
import json, re, sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).parent))
import translate_amath as t  # noqa: E402

HERE = Path(__file__).parent
sys.stdout.reconfigure(encoding="utf-8")


def main():
    check_only = "--check" in sys.argv
    mapping = json.loads((HERE / "todo" / "_map.json").read_text(encoding="utf-8"))
    dicts = {lang: json.loads((t.OUT / f"{lang}.json").read_text(encoding="utf-8")) if (t.OUT / f"{lang}.json").exists() else {}
             for lang in ("uz", "ru")}
    added, refused = {"uz": 0, "ru": 0}, []
    for f in sorted((HERE / "done").glob("*.json")):
        todo_file = HERE / "todo" / f.name
        expected = json.loads(todo_file.read_text(encoding="utf-8"))["texts"] if todo_file.exists() else {}
        try:
            got = json.loads(f.read_text(encoding="utf-8"))
        except json.JSONDecodeError as e:
            refused.append(f"{f.name}: not valid JSON ({e})"); continue
        for key in expected:
            if key not in got:
                refused.append(f"{f.name} {key}: missing")
        for key, pair in got.items():
            if key not in mapping:
                refused.append(f"{f.name} {key}: unknown id"); continue
            english = mapping[key]
            _, parts = t.mask(english)
            for lang in ("uz", "ru"):
                text = pair.get(lang) if isinstance(pair, dict) else None
                if not isinstance(text, str) or not text.strip():
                    refused.append(f"{f.name} {key} {lang}: empty"); continue
                if lang == "uz" and re.search(r"[OoGg]'", text):
                    refused.append(f"{f.name} {key} uz: o' / g' must be written o‘ / g‘"); continue
                back = t.unmask(text, parts)
                if back is None:
                    refused.append(f"{f.name} {key} {lang}: formula markers changed"); continue
                if english not in dicts[lang]:
                    dicts[lang][english] = t.uzbek_letters(back) if lang == "uz" else back
                    added[lang] += 1
    for line in refused:
        print("REFUSED", line)
    if not check_only:
        for lang, d in dicts.items():
            (t.OUT / f"{lang}.json").write_text(json.dumps(dict(sorted(d.items())), ensure_ascii=False, indent=1) + "\n", encoding="utf-8")
    print(f"{'checked' if check_only else 'merged'}: uz +{added['uz']}, ru +{added['ru']}; refused {len(refused)}")


if __name__ == "__main__":
    main()
