"""
Translates the texts of the Math materials (Data/AMath: chapters, coursebook exercises, exit tests) into Uzbek (Latin)
and Russian with the mathematics glossary (Data/I18n/math-glossary.json), into Data/I18n/amath/{uz,ru}.json:
one dictionary per language, English text -> translation, which the teachers can read and correct by hand.
The server (Services/I18n/MaterialText.cs) swaps the texts in when a page is shown; what the marking compares
(ids, kinds, answer keys, values) is never translated.

  python scripts/amath-i18n/translate_amath.py --stats          # what would be sent, nothing is sent
  python scripts/amath-i18n/translate_amath.py uz ru            # translate what is not translated yet
  python scripts/amath-i18n/translate_amath.py ru --only pm1/series.json

The OpenRouter key is read from the app's user secrets (dotnet user-secrets), or OPENROUTER_API_KEY.
Texts already in the dictionary are kept, so a correction by hand is never overwritten; delete an entry to redo it.
Maths is masked before sending (KaTeX HTML, $...$, \\(...\\)) and must come back unchanged, or the text is skipped.
"""
import argparse, json, os, re, subprocess, sys, threading, urllib.request
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
DATA = ROOT / "Data" / "AMath"
OUT = ROOT / "Data" / "I18n" / "amath"
GLOSSARY = ROOT / "Data" / "I18n" / "math-glossary.json"

# Keep in step with MaterialText.Keys (Services/I18n/MaterialText.cs).
KEYS = {
    "title", "summary", "lead", "goals", "alt", "caption", "vocab", "warmupBrief", "prompt", "hint", "solution",
    "ideas", "rule", "problem", "steps", "work", "fix", "formulas", "text", "intro", "stem", "answer", "options",
    "question", "label", "labels", "placeholder", "sections", "criteria", "xLabel", "yLabel", "suffix", "exercise",
    "error", "responses", "topic", "brief", "figure", "task", "action", "concept", "worked", "forms", "retry",
    "success", "order", "note", "unit", "rows", "papers",
}
SKIP_FILES = {"answers-index.json"}

sys.stdout.reconfigure(encoding="utf-8")


def strings(node, key=None):
    if isinstance(node, dict):
        for k, v in node.items():
            yield from strings(v, k)
    elif isinstance(node, list):
        for v in node:
            yield from strings(v, key)
    elif isinstance(node, str) and key in KEYS:
        yield node


def katex_spans(text):
    """(start, end) of each <span class="katex">…</span>, nested spans included."""
    out, i = [], 0
    while (s := text.find('<span class="katex', i)) >= 0:
        depth, j = 0, s
        for m in re.finditer(r"<span\b|</span>", text[s:]):
            depth += 1 if m.group(0) == "<span" else -1
            if depth == 0:
                j = s + m.end()
                break
        else:
            return out
        out.append((s, j))
        i = j
    return out


MATH = re.compile(r"\$\$.+?\$\$|(?<!\\)\$.+?(?<!\\)\$|\\\(.+?\\\)|\\\[.+?\\\]", re.S)


def mask(text):
    parts = []

    def keep(m):
        parts.append(m)
        return f"⟦{len(parts) - 1}⟧"

    out, last = [], 0
    for s, e in katex_spans(text):
        out.append(text[last:s]); out.append(keep(text[s:e])); last = e
    out.append(text[last:])
    masked = MATH.sub(lambda m: keep(m.group(0)), "".join(out))
    return masked, parts


def unmask(text, parts):
    found = re.findall(r"⟦(\d+)⟧", text)
    if sorted(map(int, found)) != list(range(len(parts))):
        return None
    return re.sub(r"⟦(\d+)⟧", lambda m: parts[int(m.group(1))], text)


def worth(text):
    masked, _ = mask(text)
    plain = re.sub(r"<[^>]+>|⟦\d+⟧", " ", masked)
    if re.fullmatch(r"\s*\(?[ivx]+\)?\s*", plain):  # roman part labels
        return False
    return re.search(r"[A-Za-z]{2,}", plain) is not None


def uzbek_letters(text):
    text = re.sub(r"([OoGg])[ʻ'’`‘]", "\\1‘", text)
    return re.sub(r"(?<=[A-Za-z])[ʼ'](?=[A-Za-z])", "’", text)


PROMPT = """You are a translator of mathematics teaching materials (Cambridge International AS & A Level Mathematics 9709)
for school students in Uzbekistan. Translate each English text into the target language.

Rules:
- Use the GLOSSARY for every term it lists, exactly as given (the standard terms of Uzbek and Russian school
  mathematics). For other terms use the usual terms of school mathematics textbooks of Uzbekistan.
- Markers like ⟦0⟧, ⟦1⟧ stand for formulas: keep every marker exactly once, unchanged, where the grammar of the
  target language puts it. Never add, drop or renumber markers.
- Keep numbers, variable names, units (cm, kg, m²), part labels like (a), (b)(i), [4], HTML tags and line breaks.
- Keep the meaning, tone and instructions exactly; add nothing, explain nothing. Short labels stay short
  ("Radius =" -> "Радиус =").
- Tasks speak to the student as school textbooks do: Russian polite imperative ("Найдите", "Вычислите", "Докажите",
  "Решите", "Покажите, что"), Uzbek imperative ("Toping", "Hisoblang", "Isbotlang", "Yeching", "Ko‘rsating").
  "Evaluate" means compute the value: "Вычислите" / "Hisoblang".
- Write abbreviations out in full the first time in a text: AP -> арифметическая прогрессия / arifmetik progressiya,
  GP -> геометрическая прогрессия / geometrik progressiya.
- Some texts are short labels, table headings or answer choices: translate them as such, natural and short.
- Uzbek: the Latin alphabet, o‘ and g‘ written with ‘ (U+2018); a suffix after a marker is written after a space
  ("⟦0⟧ ning", "⟦1⟧ ga"); natural literary Uzbek of school textbooks, not word-for-word English.
  Russian: standard school terminology, natural Russian word order.

Return JSON only: {"t": ["translation of text 1", "translation of text 2", …]} — one string per text, same order."""


def api_key():
    if os.environ.get("OPENROUTER_API_KEY"):
        return os.environ["OPENROUTER_API_KEY"]
    listed = subprocess.run(["dotnet", "user-secrets", "list"], cwd=ROOT, capture_output=True, text=True).stdout
    for line in listed.splitlines():
        if line.startswith("OpenRouter:ApiKey = "):
            return line.split(" = ", 1)[1].strip()
    sys.exit("No OpenRouter key: set OPENROUTER_API_KEY or the app's user secret OpenRouter:ApiKey.")


class Glossary:
    def __init__(self):
        terms = json.loads(GLOSSARY.read_text(encoding="utf-8"))["terms"]
        self.items = []
        for t in terms:
            en = re.sub(r"\s*\(.*?\)", "", t["en"]).strip()
            if len(en) > 1:
                pattern = r"(?<![^\W\d_])" + re.escape(en).replace(r"\ ", r"[\s-]+") + r"(s|es)?(?![^\W\d_])"
                self.items.append((t, re.compile(pattern, re.I)))

    def lines(self, texts, lang):
        all_text = "\n".join(texts)
        seen, out = set(), []
        for t, p in sorted(self.items, key=lambda x: -len(x[0]["en"])):
            if t["en"] not in seen and p.search(all_text):
                seen.add(t["en"]); out.append(f'{t["en"]} = {t[lang]}')
        return "\n".join(out) or "(none)"


def ask(key, model, lang, glossary, texts):
    name = "Russian" if lang == "ru" else "Uzbek (Latin script)"
    user = (f"Target language: {name}\n\nGLOSSARY (English = {name}):\n{glossary.lines(texts, lang)}\n\n"
            f"TEXTS (JSON):\n{json.dumps({'texts': texts}, ensure_ascii=False)}")
    body = json.dumps({
        "model": model, "temperature": 0.1, "response_format": {"type": "json_object"},
        "messages": [{"role": "system", "content": PROMPT}, {"role": "user", "content": user}],
    }).encode()
    req = urllib.request.Request("https://openrouter.ai/api/v1/chat/completions", body, {
        "Authorization": f"Bearer {key}", "Content-Type": "application/json", "X-Title": "Math materials translation"})
    with urllib.request.urlopen(req, timeout=180) as r:
        content = json.load(r)["choices"][0]["message"]["content"]
    content = re.sub(r"^```(?:json)?|```$", "", content.strip()).strip()
    out = json.loads(content)["t"]
    if len(out) != len(texts):
        raise ValueError(f"{len(out)} translations for {len(texts)} texts")
    return out


def batches(items, max_chars=5000, max_count=40):
    batch, size = [], 0
    for it in items:
        if batch and (size + len(it) > max_chars or len(batch) >= max_count):
            yield batch; batch, size = [], 0
        batch.append(it); size += len(it)
    if batch:
        yield batch


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("langs", nargs="*", choices=["uz", "ru"])
    ap.add_argument("--stats", action="store_true")
    ap.add_argument("--only", help="one file under Data/AMath, e.g. pm1/series.json")
    ap.add_argument("--model", default="google/gemini-3.1-pro-preview")
    ap.add_argument("--workers", type=int, default=6)
    ap.add_argument("--out", help="another folder for the dictionaries, to compare models")
    args = ap.parse_args()

    files = [DATA / args.only] if args.only else sorted(p for p in DATA.rglob("*.json") if p.name not in SKIP_FILES)
    texts = []
    for f in files:
        for s in strings(json.loads(f.read_text(encoding="utf-8"))):
            if s not in texts and worth(s):
                texts.append(s)
    masked_chars = sum(len(re.sub(r"⟦\d+⟧", "", mask(t)[0])) for t in texts)
    print(f"{len(files)} files, {len(texts)} texts, {masked_chars} characters of text to translate")
    if args.stats or not args.langs:
        return

    key, glossary = api_key(), Glossary()
    (Path(args.out) if args.out else OUT).mkdir(parents=True, exist_ok=True)
    for lang in args.langs:
        path = (Path(args.out) if args.out else OUT) / f"{lang}.json"
        done = json.loads(path.read_text(encoding="utf-8")) if path.exists() else {}
        todo = [t for t in texts if t not in done]
        print(f"{lang}: {len(done)} already translated, {len(todo)} to go")
        lock, failed = threading.Lock(), []

        def save():
            path.write_text(json.dumps(dict(sorted(done.items())), ensure_ascii=False, indent=1) + "\n", encoding="utf-8")

        def run(batch):
            masked = [mask(t) for t in batch]
            try:
                got = ask(key, args.model, lang, glossary, [m for m, _ in masked])
            except Exception as e:  # noqa: BLE001 - reported, the batch is retried on the next run
                with lock:
                    failed.extend(batch); print(f"  batch of {len(batch)} failed: {e}")
                return
            with lock:
                for src, (_, parts), tr in zip(batch, masked, got):
                    back = unmask(tr, parts) if isinstance(tr, str) and tr.strip() else None
                    if back is None:
                        failed.append(src); continue
                    done[src] = uzbek_letters(back) if lang == "uz" else back
                save()
                print(f"  {lang}: {len(done)} texts", end="\r", flush=True)

        with ThreadPoolExecutor(args.workers) as pool:
            list(pool.map(run, batches(todo)))
        save()
        print(f"\n{lang}: {len(done)} translated, {len(failed)} not (run again to retry)")


if __name__ == "__main__":
    main()
