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
python scripts/amath-i18n/export_todo.py --append  # only the new texts, as the next todo/NNN.json, after the last id
```

Use `--append` while done/ holds translations that are not merged yet: without it the ids start again at t00001 and
the old done/ files no longer match `todo/_map.json`.

Without `--update` a text already in the dictionaries is never overwritten, so corrections made by hand stay; with it,
done/ wins (correct the done/ file rather than the dictionary). `check_quality.py` changes nothing: it lists what a
person should read (a flag is not always an error: names, units such as mph, letter puzzles). The unit tests
`AMathTranslationTests` check the dictionaries in every build: every text of Data/AMath translated, formulas, tags and
line breaks kept, no key twice, Uzbek in Latin letters with o‘ / g‘.
`translate_amath.py` does the same with an AI model through OpenRouter (paid).

## Words inside formulas

A formula is kept as it is, but the English words inside its `\text{…}` (for example
`P(\text{critical region} \mid H_0)`) are translated: `formula_text.json` maps each such word or phrase to its Uzbek
and Russian text, and `import_done.py` applies it when it puts a formula back in place of its marker. Add the phrase
there, not to a done/ file, and run `import_done.py --update`; `check_quality.py` compares formulas with the words
inside `\text{}` set aside, so a translated word there is not reported as a changed formula.

## Several meanings

A term with several meanings takes the sense of the task, as in the glossary: range is *qiymatlar sohasi /
множество значений* for a function, *variatsiya kengligi / размах* for data and *oraliq / промежуток* for the values
of a random variable; class is *interval / интервал* for grouped data and *sinf / класс* for a school class; biased is
*nosimmetrik / несимметричный* for a die or coin but *noxolis / смещённый* for a sampling method; reciprocal (1/x) is
*teskari qiymat / обратная величина*, not the inverse function; tangent is *urinma / касательная* for a line and
*tangens / тангенс* for tan x.

## The coursebook's worked examples

`Data/AMath/<book>/examples/<chapter>.json` holds a chapter's worked examples as printed in the coursebook (with the
school's permission); the lesson shows them on a slide "Worked examples from the coursebook" after each section's own
worked example, one at a time. A block is `text` (with `$…$`), `rows` (a table; `head` says which cells are headings)
or `image` (a figure cropped from the page, under `wwwroot/amath/examples/<book>/`), with an optional `part` (a, b …),
`note` (the book's side note) and `gap`. `text`, `note`, `alt` and table cells are translated like every other text.
A label at the start of a line of working is written outside the formula ("Variance $= …$"), so that it is translated.
