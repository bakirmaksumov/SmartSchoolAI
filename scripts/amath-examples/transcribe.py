"""Transcribe the coursebooks' worked examples from page images (OpenRouter, Gemini), one example per call.

    python transcribe.py ps1 3            # every worked example of PS1 chapter 3
    python transcribe.py ps1 3 --only 3.12

Writes raw/<book>-<id>.json (the model's answer) and crops figures to figs/<book>-<id>-<n>.png.
"""
import argparse, base64, json, os, re, subprocess, sys, urllib.request
from concurrent.futures import ThreadPoolExecutor
import pymupdf

sys.stdout.reconfigure(encoding="utf-8")
W = os.path.dirname(os.path.abspath(__file__)).replace("\\", "/") + "/"   # scripts/amath-examples/
ROOT = os.path.dirname(os.path.dirname(W.rstrip("/")))
BOOKS_DIR = os.environ.get("AMATH_BOOKS")                        # the folder with the four coursebook PDFs
BOOKS = {"pm1": "Pure_Math_1_CourseBook", "pm23": "Pure_Math_2&3_CourseBook_2018",
         "ps1": "Prob_and_Stat_1_CourseBook", "ps2": "Prob_and_Stat_2_CourseBook"}

PROMPT = r"""You transcribe one worked example from a printed mathematics coursebook (Cambridge International AS & A Level
Mathematics, 2018) into JSON, exactly as printed. The school has permission to reproduce it.

You get page images in order. Transcribe ONLY the worked example named by the user: from its heading
"WORKED EXAMPLE n.m" to the end of its box. It may continue onto the next page image; then continue there.
Ignore everything outside that box (running text, other examples, page numbers, headers).

Return one JSON object only (not a list):
{
 "id": "3.12",
 "complete": true,                 // false if the box continues beyond the last page image you were given
 "problem": [ BLOCK, ... ],        // the question, before the word "Answer"
 "answer":  [ LINE, ... ]          // everything after "Answer", top to bottom
}
BLOCK is one of:
 {"text": "a paragraph, with every piece of mathematics in $...$"}
     add "part": "a" (or "b", "ii", ...) when the paragraph starts with a printed sub-part label; leave the label out
     of "text". One block per sub-part. No markdown: no ** or _, no line breaks inside "text".
 {"table": [["cell", "cell", ...], ...], "head": "row" | "col" | "none"}
     head "col" = the first column is the shaded heading column; "row" = the first row is the heading row.
     Cells may contain $...$.
 {"figure": {"page": 0, "box": [x0, y0, x1, y1]}, "alt": "short description of the figure"}
     a diagram, graph, tree diagram, histogram, Venn diagram, etc. that is a picture in the book; page = index of the
     page image (0 = first); box = its bounding box in thousandths of that image's width and height (0..1000).
     Make the box generous enough to include the whole figure with its labels, but nothing else.
LINE is a BLOCK with optional extra fields:
 "note": "the explanation printed in the shaded side box next to this line (with $...$ for maths)"
     put the note on the line it is printed beside (where the dotted leader points); a line has at most one note.
 "gap": true   on a line that starts a new group, after a visible vertical gap in the answer.
A line of working that is an equation chain on several printed lines starting with "=" is ONE "text" per printed
line, e.g. {"text": "$= \dfrac{4290 + 3099}{20} - \left(\dfrac{180 + 174}{20}\right)^2$"}.
Words in the working (so, and, or, where, since, hence, therefore, P(...)...) stay outside $...$ unless they are
inside a formula (\text{...}).

LaTeX rules (rendered with KaTeX): \dfrac for built-up fractions, \Sigma for the summation sign Σ written before a
quantity (e.g. \Sigma x^2, \Sigma(x - 10)^2), \bar{x}, \sqrt{}, \times, \leqslant \geqslant, \approx, \mathrm{Var}(X),
\mathrm{E}(X), \mathrm{P}(A), \mathrm{B}(n, p), \mathrm{N}(\mu, \sigma^2), \mathrm{d}x, \sin \cos \tan \ln \log.
Use a minus sign "-", not an en dash. Degrees: ^\circ. Keep numbers, rounding, units and spacing exactly as printed.
Do not correct, simplify, explain or add anything. Do not invent notes. Text in English exactly as printed."""


def api_key():
    if os.environ.get("OPENROUTER_API_KEY"):
        return os.environ["OPENROUTER_API_KEY"]
    listed = subprocess.run(["dotnet", "user-secrets", "list"], cwd=ROOT, capture_output=True, text=True).stdout
    for line in listed.splitlines():
        if line.startswith("OpenRouter:ApiKey = "):
            return line.split(" = ", 1)[1].strip()
    sys.exit("No OpenRouter key.")


def png(doc, pno, dpi=150):
    return doc[pno - 1].get_pixmap(dpi=dpi).tobytes("png")


def call(key, model, ex_id, images, system=PROMPT, extra=""):
    content = [{"type": "text", "text": f"Transcribe WORKED EXAMPLE {ex_id}.{extra}"}]
    for img in images:
        content.append({"type": "image_url", "image_url": {"url": "data:image/png;base64," + base64.b64encode(img).decode()}})
    body = json.dumps({"model": model, "temperature": 0, "response_format": {"type": "json_object"},
                       "max_tokens": 9000, "reasoning": {"effort": "low"},
                       "messages": [{"role": "system", "content": system}, {"role": "user", "content": content}]}).encode()
    req = urllib.request.Request("https://openrouter.ai/api/v1/chat/completions", body, {
        "Authorization": f"Bearer {key}", "Content-Type": "application/json", "X-Title": "Math materials worked examples"})
    with urllib.request.urlopen(req, timeout=300) as r:
        res = json.load(r)
    text = res["choices"][0]["message"]["content"]
    text = re.sub(r"^```(?:json)?|```$", "", text.strip()).strip()
    try:
        data = json.loads(text)
    except ValueError:
        open(W + f"raw/_bad-{ex_id}.txt", "w", encoding="utf-8").write(text); raise
    if isinstance(data, list) and len(data) == 1:
        data = data[0]
    if not isinstance(data, dict) or not all(isinstance(b, dict) for part in ("problem", "answer") for b in data.get(part, [])):
        open(W + f"raw/_bad-{ex_id}.txt", "w", encoding="utf-8").write(text); raise ValueError("unexpected shape")
    return data, res.get("usage", {})


def crop(doc, pages, out, ex):
    """Crops each figure from its page at 200 dpi into figs/; replaces the box by the file name."""
    n = 0
    for part in ("problem", "answer"):
        for b in ex.get(part, []):
            f = b.get("figure")
            if not isinstance(f, dict): continue
            n += 1
            page = doc[pages[f.get("page", 0)] - 1]
            r = page.rect
            x0, y0, x1, y1 = f["box"]
            clip = pymupdf.Rect(r.x0 + r.width * x0 / 1000, r.y0 + r.height * y0 / 1000, r.x0 + r.width * x1 / 1000, r.y0 + r.height * y1 / 1000)
            name = f"{out}-{n}.png"
            page.get_pixmap(dpi=200, clip=clip).save(W + "figs/" + name)
            b["figure"] = {"file": name, "page": pages[f.get("page", 0)], "box": f["box"]}


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("book"); ap.add_argument("chapter")
    ap.add_argument("--only"); ap.add_argument("--model", default="google/gemini-3.1-pro-preview")
    ap.add_argument("--workers", type=int, default=2)
    a = ap.parse_args()
    os.makedirs(W + "raw", exist_ok=True); os.makedirs(W + "figs", exist_ok=True)
    idx = [o for o in json.load(open(W + "index.json", encoding="utf-8"))
           if o["book"] == a.book and o["example"].split(".")[0] == a.chapter and (not a.only or o["example"] in a.only.split(","))]
    key = api_key()
    if not BOOKS_DIR: sys.exit("Set AMATH_BOOKS to the folder with the coursebook PDFs.")
    doc = pymupdf.open(os.path.join(BOOKS_DIR, BOOKS[a.book] + ".pdf"))
    usage = {"prompt_tokens": 0, "completion_tokens": 0}

    def one(o):
        out = f"{a.book}-{o['example'].replace('.', '-')}"
        pages = [o["pdf"], o["pdf"] + 1]
        for attempt in range(3):
            try:
                ex, u = call(key, a.model, o["example"], [png(doc, p) for p in pages])
                for k in usage: usage[k] += u.get(k, 0)
                if ex.get("complete") is False and len(pages) < 3:
                    pages.append(pages[-1] + 1); continue
                crop(doc, pages, out, ex)
                ex["pages"] = pages
                json.dump(ex, open(W + f"raw/{out}.json", "w", encoding="utf-8"), ensure_ascii=False, indent=1)
                return f"{o['example']}: {len(ex.get('problem', []))} blocks, {len(ex.get('answer', []))} lines, complete={ex.get('complete')}"
            except Exception as e:
                err = e
        return f"{o['example']}: FAILED {err}"

    with ThreadPoolExecutor(a.workers) as pool:
        for line in pool.map(one, idx):
            print(line, flush=True)
    print("tokens", usage)


if __name__ == "__main__":
    main()
