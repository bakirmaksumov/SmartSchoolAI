"""
Mechanical checks of the Math materials translations, for a reviewer: lists the texts that look wrong.
It changes nothing. Each check compares a translation with its English original:

  formulas   every $…$ formula is kept unchanged (and no formula is added); words in \text{…} may be translated
  numbers    every number outside the formulas is kept
  markup     HTML tags, **bold**, bullets and line breaks are kept
  english    English words left in the translation (Russian: Latin words outside the formulas; Uzbek: English words)
  letters    Uzbek: no Cyrillic, ‘ for o‘/g‘ (never ' or ʻ); Russian: Cyrillic text
  negation   the original says "not / no / never / cannot", the translation has no negation
  same       the translation is the English text itself

  python scripts/amath-i18n/check_quality.py              # done/ files
  python scripts/amath-i18n/check_quality.py --dicts      # the merged dictionaries Data/I18n/amath/{uz,ru}.json
"""
import json, re, sys
from collections import Counter
from pathlib import Path

sys.path.insert(0, str(Path(__file__).parent))
import translate_amath as t  # noqa: E402

HERE = Path(__file__).parent
sys.stdout.reconfigure(encoding="utf-8")

MATH = re.compile(r"\$\$.+?\$\$|\$(?:\\\$|[^$])+?\$|\\\(.+?\\\)|\\\[.+?\\\]", re.S)
TAGS = re.compile(r"</?[a-zA-Z][^>]*>")
NUMBER = re.compile(r"(?<![\w.])\d+(?:[.,]\d+)?(?![\w])")
ENGLISH_WORDS = set("""the and of to is are be this that with for from find show hence given which where when what
each than then into such their there these those has have was were will would should can cannot not never only
answer question questions value values point points line lines graph area angle angles curve probability mean
distribution sample example exercise worked step steps solution check hint total correct wrong""".split())
# Latin words that may stand in a translation: units, proper names, labels.
ALLOWED = set("""cm mm km kg g mg m s h min ml l rad sin cos tan cot sec cosec csc arg arcsin arccos arctan sinh cosh tanh ln log lim max min dx dy dt iii CAST Var
Cambridge Pearson Hodder AS A Level International Pure Mathematics Probability Statistics Mechanics Coursebook
P1 P2 P3 S1 S2 M1 A1 B1 DM1 AG GPA PDF ft ID x y z n r p q t a b c d e f k OK sd SD Excel GDC""".split())
NEGATION_EN = re.compile(r"\b(not|no|never|cannot|can't|don't|doesn't|isn't|aren't|won't|none|neither|nor)\b", re.I)
NEGATION = {"ru": re.compile(r"\b(не|ни|нет|нельзя|никогда|никак)\b|невозможн|незав|ненул|несовмест|непрер|нечёт|нечет", re.I),
            "uz": re.compile(r"emas|yo‘q|hech|mumkin emas|siz\b|\w+ma[ysd]|\w+mas|\w+may|\w+mag|\w+mang", re.I)}


def outside_math(s):
    return MATH.sub(" ", s)


# Words inside a formula (\text{Time (min)}) are translated (formula_text.json): compared as text, not as maths.
WORDS_IN_TEX = re.compile(r"\\(text|textbf)\{(?:[^{}]*[^\W\d_][^{}]*|[^{}\d]*)\}")


def formulas(s):
    return Counter(WORDS_IN_TEX.sub(r"\\\1{…}", f) for f in MATH.findall(s))


def problems(english, text, lang):
    out = []
    if formulas(english) != formulas(text):
        out.append("formulas")
    en_numbers = Counter(n.replace(",", ".") for n in NUMBER.findall(outside_math(english)))
    tr_numbers = Counter(n.replace(",", ".") for n in NUMBER.findall(outside_math(text)))
    if en_numbers - tr_numbers:
        out.append("numbers " + ",".join(sorted(en_numbers - tr_numbers)))
    for name, pattern in (("tags", TAGS), ("bold", re.compile(r"\*\*")), ("bullets", re.compile(r"•")), ("breaks", re.compile(r"\n"))):
        if len(pattern.findall(english)) != len(pattern.findall(text)):
            out.append("markup " + name)
    plain = TAGS.sub(" ", outside_math(text))
    words = re.findall(r"[A-Za-z][A-Za-z’'‘-]*", plain)
    if lang == "ru":
        latin = [w for w in words if w not in ALLOWED and len(w) > 2 and not re.fullmatch(r"[A-Z]{1,4}\d*", w)]
        if latin:
            out.append("english " + " ".join(latin[:6]))
        if len(latin) >= 2 and not re.search(r"[А-Яа-яЁё]", plain):
            out.append("letters no Cyrillic")
    else:
        leftovers = [w for w in words if w.lower() in ENGLISH_WORDS]
        if leftovers:
            out.append("english " + " ".join(leftovers[:6]))
        if re.search(r"[\u0400-\u04FF]", plain):
            out.append("letters Cyrillic")
        if re.search(r"[OoGg]['ʻ`]", plain):
            out.append("letters o'/g'")
    if NEGATION_EN.search(outside_math(english)) and not NEGATION[lang].search(plain):
        out.append("negation")
    if text.strip() == english.strip() and len([w for w in re.findall(r"[A-Za-z]{3,}", outside_math(english)) if w not in ALLOWED]) >= 2:
        out.append("same")
    return out


def main():
    mapping = json.loads((HERE / "todo" / "_map.json").read_text(encoding="utf-8"))
    rows = []
    if "--dicts" in sys.argv:
        dicts = {lang: json.loads((t.OUT / f"{lang}.json").read_text(encoding="utf-8")) for lang in ("uz", "ru")}
        for key, english in mapping.items():
            for lang in ("uz", "ru"):
                if english not in dicts[lang]:
                    rows.append(("dicts", key, lang, ["missing"], english, ""))
                else:
                    rows.append(("dicts", key, lang, problems(english, dicts[lang][english], lang), english, dicts[lang][english]))
    else:
        for f in sorted((HERE / "done").glob("*.json")):
            for key, pair in json.loads(f.read_text(encoding="utf-8")).items():
                english = mapping[key]
                _, parts = t.mask(english)
                for lang in ("uz", "ru"):
                    text = t.unmask(pair[lang], parts) or pair[lang]
                    rows.append((f.name, key, lang, problems(english, text, lang), english, text))
    flagged = [r for r in rows if r[3]]
    for f, key, lang, found, english, text in flagged:
        print(f"{f} {key} {lang}: {'; '.join(found)}\n  EN: {english[:300]}\n  {lang.upper()}: {text[:300]}")
    kinds = Counter(p.split()[0] for r in flagged for p in r[3])
    print(f"checked {len(rows)} translations; flagged {len(flagged)}: " + ", ".join(f"{k} {n}" for k, n in kinds.most_common()))


if __name__ == "__main__":
    main()
