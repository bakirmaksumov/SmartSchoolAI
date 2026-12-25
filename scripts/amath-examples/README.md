# The coursebooks' worked examples in the Math materials

The four Cambridge coursebooks (Pure Mathematics 1, Pure Mathematics 2 & 3, Probability & Statistics 1 and 2, Cambridge
University Press 2018) have 445 worked examples ("WORKED EXAMPLE 3.12"). The school may reproduce them. Each lesson
chapter shows its examples on a slide "Worked examples from the coursebook" in every section that has some, one
example at a time, laid out as in the book (see `wwwroot/amath/lesson.js`, `bookExample`).

The PDFs are not in the repository. Set `AMATH_BOOKS` to the folder that holds them:
`Pure_Math_1_CourseBook.pdf`, `Pure_Math_2&3_CourseBook_2018.pdf`, `Prob_and_Stat_1_CourseBook.pdf`,
`Prob_and_Stat_2_CourseBook.pdf`. The PDF page is the printed page + 12 in all four books.

## Files

| file | what it is |
|---|---|
| `index.json` | every worked example: `book`, `example` ("3.12"), `pdf` (page where it starts), `section` ("3.3") |
| `raw/<book>-<chapter>-<n>.json` | one example as transcribed from the page (format below) |
| `figs/` | figures cropped from the pages by `transcribe.py` or `crop.py` (not in git; `build.py` copies them to `wwwroot`) |
| `crop.py <book> [<chapter>-<n>]` | crops the figures of `raw/` files again from the PDFs into `figs/` (after a box was corrected) |
| `transcribe.py` | sends the page images of each example to a model (OpenRouter, paid) and writes `raw/` and `figs/` |
| `build.py <book> <chapter>` | writes `Data/AMath/<book>/examples/<chapter>.json` from `raw/`, figures to `wwwroot/amath/examples/<book>/` |
| `index.py` | rebuilds `index.json` from the books' text (`pdftotext -layout`; `AMATH_BOOKS_TEXT` = their folder) |
| `sections.json` | optional: `{"ps2-2.5": "2.3"}` when an example's section in `index.json` is wrong |

Done: ps1 chapter 3 (15 examples) and Probability & Statistics 2, all six chapters (50 examples). Still to do: pm1,
pm23 and the rest of ps1. The task for an assistant that
transcribes from page images is in `TASK.md`.

## The raw format (one file per example)

```json
{
 "id": "3.12",
 "complete": true,
 "pages": [88, 89],
 "problem": [
  {"text": "Eight values of $x$ are summarised by the totals $\\Sigma(x - 10)^2 = 1490$ and $\\Sigma(x - 10) = 100$."},
  {"text": "the standard deviation", "part": "a"},
  {"table": [["$x - 1$", "$0$", "$1$"], ["No. girls ($f$)", "$2$", "$4$"]], "head": "col"},
  {"figure": {"file": "ps1-3-4-1.png", "page": 69, "box": [115, 680, 310, 725]}, "alt": "stem-and-leaf diagram"}
 ],
 "answer": [
  {"text": "$\\bar{x} = \\dfrac{100}{8} + 10 = 22.5$, so $\\Sigma x = 8 \\times 22.5 = 180$.", "note": "We find the totals $\\Sigma x$ and $\\Sigma x^2$."},
  {"text": "$\\mathrm{Var}(y) = \\dfrac{5139}{12} - \\left(\\dfrac{234}{12}\\right)^2 = 48$.", "gap": true},
  {"text": "$= 56.16$"}
 ]
}
```

* `problem`: the question, before "Answer". `answer`: everything after it, top to bottom, one printed line per entry.
* A block is `text` (maths in `$…$`, KaTeX), `table` (`head`: `col` = first column shaded, `row` = first row shaded,
  `none`) or `figure` (a picture in the book: `page` = PDF page, `box` = its box in thousandths of the page width and
  height; the PNG is cropped from it). An optional `erase` list of boxes (same units) paints parts of the page white
  before cropping, for a note's dotted leader that runs into the figure.
* `part`: the printed sub-part label (a, b, ii …), left out of `text`. `note`: the book's shaded side note printed
  beside that line. `gap`: a visible gap before the line.
* One printed line per entry is fine for prose too: `build.py` joins the lines of one sentence into one block (a line
  that does not end a sentence, followed by one that goes on with it), so that the sentence is translated whole; a
  line of working (`$= …$`, `$+ …$`) stays on its own line.
* Exactly as printed: no corrections, no extra words, English (≈ where the book prints ≈). `\dfrac`, `\Sigma`, `\bar{x}`, `\mathrm{Var}`,
  `\mathrm{P}`, `\leqslant`, `\geqslant`, `\times`; a minus sign "-", not a dash. No markdown, no line breaks in `text`
  (a note may have `\n` between its paragraphs).

## After transcribing a chapter

1. Read every example against its page (numbers, signs, fractions, notes beside the right line).
2. `python scripts/amath-examples/build.py ps1 4` → `Data/AMath/ps1/examples/<chapter>.json`.
3. Translate the new texts: `python scripts/amath-i18n/export_todo.py --append`, write `done/NNN.json`,
   `python scripts/amath-i18n/import_done.py` (see `scripts/amath-i18n/README.md`). Words inside `\text{}` go into
   `scripts/amath-i18n/formula_text.json`; a line that is only a formula is not translated, so a label such as
   "P(Type I error)" is written before the `$…$`, not inside it.
4. Tests: `dotnet test SmartSchoolAI.Tests` (`AMathCourseTests.BookExamples_*`, `AMathTranslationTests`) and
   `npm test -- --project=display amath-book-examples-display amath-i18n-display` in `E2E` (add the chapter to
   `chapters` in `amath-book-examples-display.spec.ts`).
