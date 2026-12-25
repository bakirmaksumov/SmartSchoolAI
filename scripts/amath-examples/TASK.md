# Task for an assistant: transcribe the coursebooks' worked examples

You get one PDF: `<book>-worked-example-pages.pdf` (book = pm1, pm23, ps1 or ps2, as in its file name). It contains
ONLY the pages of that book that have worked examples. Each page is stamped at the top left in red:
"BOOK PDF PAGE N". N is the page number of the full book: use N everywhere ("pages", a figure's "page").
The order of pages in the attached file is NOT the book's numbering.

Before you start, read in this repository (branch `e2e/past-paper-journey`):
`scripts/amath-examples/README.md` (section "The raw format"), `scripts/amath-examples/index.json`, and the finished
examples `scripts/amath-examples/raw/ps1-3-12.json`, `raw/ps1-3-13.json` (a table) and `raw/ps1-3-5.json` (a graph,
sub-parts a/b/c, a note with several lines).

## What to do

Transcribe EVERY worked example of the book listed in `index.json` (entries with that `"book"`), except those already
in `scripts/amath-examples/raw/` (ps1 chapter 3 and all of ps2 are done). One file per example: `raw/<book>-<chapter>-<n>.json`,
e.g. example 4.12 of ps2 → `raw/ps2-4-12.json`:

```json
{"id": "4.12", "complete": true, "pages": [N where the box starts, next N if it continues],
 "problem": [BLOCK, ...], "answer": [LINE, ...]}
```

## Rules

1. Only the box "WORKED EXAMPLE n.m", from its heading to the end of the box; it may continue on the next page.
   Ignore running text, TIP / REWIND / FAST FORWARD / KEY POINT boxes, page headers and the red stamp.
2. `problem` = everything before the word "Answer"; `answer` = everything after it, top to bottom, one entry per
   printed line of working.
3. BLOCK is `{"text": "..."}`, or `{"table": [[cells]], "head": "col" | "row" | "none"}`, or
   `{"figure": {"file": "<book>-<chapter>-<n>-<k>.png", "page": N, "box": [x0, y0, x1, y1]}, "alt": "short description"}`.
   `box` = the figure's rectangle in thousandths (0..1000) of that page's width and height, slightly generous, with
   all its labels and nothing else. A figure only for a real picture (graph, diagram, tree or Venn diagram,
   histogram, box plot, stem-and-leaf diagram); a table is a `table`.
4. Optional fields: `"part": "a"` (the printed sub-part label, left out of `text`); `"note"`: the shaded side note
   printed beside THIS line (where its dotted leader points; at most one per line; `\n` between its paragraphs);
   `"gap": true` (a visible vertical gap before this line).
5. Exactly as printed, in English: no corrections, no simplification, no added words, no markdown, no line breaks
   inside `text`. Keep every number, rounding, unit and sign.
6. Maths in `$...$` for KaTeX: `\dfrac{}{}` for built-up fractions, `\Sigma`, `\bar{x}`, `\sqrt{}`, `\times`,
   `\leqslant`, `\geqslant`, `\approx`, `\mathrm{Var}(X)`, `\mathrm{E}(X)`, `\mathrm{P}(A)`, `\mathrm{B}(n, p)`,
   `\mathrm{N}(\mu, \sigma^2)`, `\mathrm{Po}(\lambda)`, `\mathrm{d}x`, `\dfrac{\mathrm{d}y}{\mathrm{d}x}`, `\int`,
   `^\circ`, `\sin \cos \tan \ln`; a minus sign "-", never an en dash. Words of the working (so, and, where, hence,
   therefore) stay outside `$...$`. A label at the start of a line goes outside the formula: `Variance $= ...$`,
   not `$\text{Variance} = ...$`; the same for words inside P( ): `P(Type I error) $= ...$`. A dollar amount: `$\$24$`.
   Copy each relation sign as printed: `\approx` where the book prints ≈ (often before a normal approximation),
   not `=`; this was the most frequent slip in ps2.
7. Read the page IMAGES, not only the PDF's text layer: the text layer loses Σ, fractions, powers and roots.
8. Check each example before writing it: the numbers against the page, every `$` paired, every note on the line it
   is printed beside, nothing from outside the box, every example of the chapter present.

## How to deliver

Go chapter by chapter in `index.json` order. After each chapter, put all files done so far into ONE downloadable ZIP,
`<book>-worked-examples.zip`, with the folder `raw/` inside (replace the ZIP each time). Report the chapter, the
examples done (e.g. 4.1–4.16) and anything uncertain (example, page N, what). Then go on with the next chapter
without waiting, to the end of the book. If you have to stop, say which example is next; continue when the user
writes "continue".
