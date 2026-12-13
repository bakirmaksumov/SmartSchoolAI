# Translating the Math materials (Uzbek and Russian)

The texts of the Math materials (Data/AMath: chapters, coursebook exercises, exit tests) are shown in Uzbek (Latin)
and Russian from two dictionaries, English text → translation: `Data/I18n/amath/uz.json` and `ru.json`.
A text that has no translation is shown in English.

## The task files

`todo/NNN.json` holds the texts still to translate, about 7,000 characters each:

```json
{
  "glossary": { "discriminant": { "uz": "diskriminant", "ru": "дискриминант" } },
  "texts": { "t00412": "Find the set of values of ⟦0⟧ for which the equation has two distinct roots." }
}
```

The translation of `todo/NNN.json` goes into `done/NNN.json` with the same file name, both languages for each id:

```json
{
  "t00412": {
    "uz": "Tenglama ikkita turli ildizga ega bo‘ladigan ⟦0⟧ ning qiymatlar to‘plamini toping.",
    "ru": "Найдите множество значений ⟦0⟧, при которых уравнение имеет два различных корня."
  }
}
```

`todo/_map.json` (the English originals with their formulas) is for the import script only: do not translate it.

## Rules

1. **Markers** `⟦0⟧`, `⟦1⟧` … stand for formulas. Each one must appear exactly once, unchanged, where the grammar of the
   language puts it. Never add, drop or renumber a marker.
2. **Glossary:** the terms in the file's `glossary` are the terms of the Uzbek and Russian school textbooks
   (kitob.uz). Use them exactly. A term with several meanings (range, tangent) is used in the sense of the text.
3. **Tasks** speak to the student as school textbooks do: Russian "Найдите", "Вычислите", "Докажите", "Решите",
   "Покажите, что"; Uzbek "Toping", "Hisoblang", "Isbotlang", "Yeching", "Ko‘rsating". "Evaluate" means compute.
4. **Keep** numbers, variable names, units (cm, kg, m²), part labels (a), (b)(i), [4], HTML tags (`<b>`, `<br>`),
   `**bold**`, "• " bullets and line breaks (`\n`).
5. **Abbreviations** AP and GP are written out: арифметическая / геометрическая прогрессия,
   arifmetik / geometrik progressiya.
6. **Short texts** (labels, table headings, answer choices) stay short and natural.
7. **Uzbek:** Latin alphabet; o‘ and g‘ are written with ‘ (U+2018), never with ' ; the glottal stop with ’ (ma’lumot);
   a suffix after a marker is written after a space ("⟦0⟧ ning", "⟦1⟧ ga"); natural literary Uzbek, not word for word.
8. **Russian:** standard school terminology, natural word order.
9. Translate the meaning exactly; add nothing, explain nothing. Proper names (Cambridge, coursebook titles) stay.

## Checking and merging

```
python scripts/amath-i18n/import_done.py --check   # lists every refused translation (markers changed, o' …)
python scripts/amath-i18n/import_done.py           # merges the good ones into Data/I18n/amath/
python scripts/amath-i18n/import_done.py --update  # also replaces a dictionary text that done/ now says differently
python scripts/amath-i18n/check_quality.py         # mechanical checks of done/: formulas, numbers, markup, English left, letters
python scripts/amath-i18n/check_quality.py --dicts # the same for the merged dictionaries, and texts with no translation
python scripts/amath-i18n/export_todo.py           # the task files again, for what is still missing
```

Without `--update` a text already in the dictionaries is never overwritten, so corrections made by hand stay; with it,
done/ wins (correct the done/ file rather than the dictionary). `check_quality.py` changes nothing: it lists what a
person should read (a flag is not always an error: names, units such as mph, letter puzzles). The unit tests
`AMathTranslationTests` check the dictionaries in every build: every text of Data/AMath translated, formulas, tags and
line breaks kept, no key twice, Uzbek in Latin letters with o‘ / g‘.
`translate_amath.py` does the same with an AI model through OpenRouter (paid).
