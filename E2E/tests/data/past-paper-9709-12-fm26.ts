// Cambridge International AS & A Level Mathematics 9709/12, Paper 1 Pure Mathematics 1, February/March 2026 —
// the question paper and mark scheme as the import reads them (the readings the mock AI returns), and what the
// student journey types, with the marks it expects. The PDFs themselves are Cambridge's and stay out of the
// repository: set E2E_PAST_PAPER_DIR to a folder with qp.pdf and ms.pdf to upload the real documents; without it the
// spec uploads generated TEST DATA PDFs with the same cover lines. Answers checked against the published mark scheme.

export const paper = { code: "9709/12", session: "February/March", year: 2026, totalMarks: 75 };

type Part = { label: string; text: string; marks: number; page: number; kind?: "ShortAnswer" | "OpenText"; usesFigure?: boolean };
type Question = { number: number; stem: string | null; figure: { page: number; box: number[]; description: string } | null; parts: Part[] };

const q = (number: number, stem: string | null, parts: Part[], figure: Question["figure"] = null): Question =>
  ({ number, stem, figure, parts: parts.map(p => ({ kind: "ShortAnswer", needsDrawing: false, ...p })) });

export const paperReply = {
  questions: [
    q(1, null, [{ label: "", text: "The equation of a curve is $y = x^{3} - 3x^{2} + 9$. Find the coordinates of the stationary points of the curve and determine their nature.", marks: 5, page: 3 }]),
    q(2, "The diagram shows a triangle $ABC$ with $AB = 12$ cm, $AC = 9$ cm and angle $CAB = 0.8$ radians. An arc with centre $A$ and radius $9$ cm is drawn inside the triangle as shown. The shaded region is bounded by this arc, the line segment $BC$ and part of the line segment $AB$.", [
      { label: "(a)", text: "Find the perimeter of the shaded region. Give your answer correct to 3 significant figures.", marks: 4, page: 4, usesFigure: true },
      { label: "(b)", text: "Find the area of the shaded region. Give your answer correct to 3 significant figures.", marks: 3, page: 4, usesFigure: true }],
      { page: 4, box: [0.08, 0.07, 0.5, 0.27], description: "Triangle ABC with the arc of radius 9 cm about A and the shaded region near B" }),
    q(3, "The graph of $y = ax^{2} + bx + c$ has its vertex at $(3, -5)$ and intersects the $y$-axis at $(0, 31)$.", [
      { label: "(a)", text: "Find the values of the constants $a$, $b$ and $c$.", marks: 4, page: 5 },
      { label: "(b)", text: "The graph is translated by the vector $\\begin{pmatrix} -2 \\\\ 7 \\end{pmatrix}$. Find the equation of the translated graph.", marks: 2, page: 5 }]),
    q(4, "The function $f$ is defined by $f(x) = \\frac{2x + 1}{x - 3}$ for $x < 3$.", [
      { label: "(a)", text: "Find an expression for $f^{-1}(x)$.", marks: 3, page: 6 },
      { label: "(b)", text: "Given that $ff(x) \\equiv \\frac{px + q}{r + sx}$, find the possible values of the integers $p$, $q$, $r$ and $s$.", marks: 3, page: 6 }]),
    q(5, null, [
      { label: "(a)", text: "Prove the identity $\\frac{1}{1 - \\sin\\theta} + \\frac{1}{1 + \\sin\\theta} \\equiv \\frac{2}{\\cos^{2}\\theta}$.", marks: 3, page: 7, kind: "OpenText" },
      { label: "(b)", text: "Hence, solve the equation $\\frac{3}{1 - \\sin\\theta} + \\frac{3}{1 + \\sin\\theta} = 12$ for $0° \\le \\theta \\le 360°$.", marks: 4, page: 7 }]),
    q(6, "The equation of a circle is $x^{2} + y^{2} = \\frac{45}{4}$.", [
      { label: "(a)", text: "State the centre and radius of the circle.", marks: 2, page: 8 },
      { label: "(b)", text: "The line $x + y = \\frac{3}{2}$ intersects the circle at the points $A$ and $B$. Find the exact distance $AB$.", marks: 6, page: 8 }]),
    q(7, "The equation of a curve, $C$, is such that $\\frac{dy}{dx} = \\frac{(x - 3)^{2}}{\\sqrt{x}}$. The curve passes through the point $(4, 7)$.", [
      { label: "(a)", text: "Find $y$ in terms of $x$.", marks: 5, page: 9 },
      { label: "(b)", text: "The equation of a different curve, $D$, is also such that $\\frac{dy}{dx} = \\frac{(x - 3)^{2}}{\\sqrt{x}}$. This curve instead passes through the point $(4, k)$. Describe, in terms of $k$, the transformation that maps curve $C$ onto curve $D$.", marks: 2, page: 9 }]),
    q(8, null, [
      { label: "(a)", text: "Find the complete expansion of $(3 - 2x)^{4}$.", marks: 3, page: 10 },
      { label: "(b)", text: "Use your answer to 8(a) to find $(3 - 2\\sqrt{2})^{4}$. Give your answer in the form $p + q\\sqrt{2}$, where $p$ and $q$ are integers to be determined.", marks: 3, page: 10 }]),
    q(9, null, [{ label: "", text: "Solve the equation $x^{\\frac{2}{3}} + (8x)^{\\frac{1}{3}} = 24$.", marks: 4, page: 11 }]),
    q(10, "The 7th term of an arithmetic progression is 77. The sum of the first $n$ terms of the progression is denoted by $S_{n}$. It is given that $S_{11} = 880$.", [
      { label: "(a)", text: "Find the 20th term of the progression.", marks: 4, page: 12 },
      { label: "(b)", text: "Find the smallest number of terms, $N$, such that $S_{N} < 50$.", marks: 4, page: 13 }]),
    q(11, "The diagram shows the curve with equation $y = -x^{3} + 9x^{2} - 15x - 3$ and a straight line. The straight line passes through the two stationary points of the curve.", [
      { label: "(a)", text: "Show that the equation of the straight line is $y = 8x - 18$.", marks: 5, page: 14, usesFigure: true, kind: "OpenText" },
      { label: "(b)", text: "Verify that the curve also meets the straight line when $x = 3$.", marks: 1, page: 15, kind: "OpenText" },
      { label: "(c)", text: "The shaded region is bounded by the curve and the straight line. Find the area of the shaded region.", marks: 5, page: 15, usesFigure: true }],
      { page: 14, box: [0.08, 0.07, 0.62, 0.36], description: "The cubic curve, the line through its stationary points, and the shaded region between them" })
  ] as Question[]
};

// One method row and one final row per subpart (marks add up to the paper's), the final answer as printed.
const rows: [string, string, string, number, string, number][] = [
  // [part, method, method codes, method marks, final answer, final marks]
  ["1", "$\\frac{dy}{dx} = 3x^{2} - 6x = 0 \\Rightarrow x = 0$ or $2$", "B1 M1", 2, "$(0, 9)$ maximum, $(2, 5)$ minimum", 3],
  ["2(a)", "Arc $= 9 \\times 0.8 = 7.2$; $BC^{2} = 9^{2} + 12^{2} - 2 \\times 9 \\times 12\\cos 0.8$", "B1 M1", 2, "$18.8$", 2],
  ["2(b)", "Triangle $= 0.5 \\times 9 \\times 12\\sin 0.8 = 38.74$; sector $= 0.5 \\times 9^{2} \\times 0.8$", "M1 M1", 2, "$6.34$", 1],
  ["3(a)", "$y = a(x - 3)^{2} - 5$; $x = 0$: $9a - 5 = 31$", "M1 M1", 2, "$a = 4$, $b = -24$, $c = 31$", 2],
  ["3(b)", "$y = 4(x + 2 - 3)^{2} - 5 + 7$", "M1", 1, "$y = 4x^{2} - 8x + 6$", 1],
  ["4(a)", "$y(x - 3) = 2x + 1 \\Rightarrow x = \\frac{3y + 1}{y - 2}$", "M1 M1", 2, "$f^{-1}(x) = \\frac{3x + 1}{x - 2}$", 1],
  ["4(b)", "$ff(x) = \\frac{2\\frac{2x + 1}{x - 3} + 1}{\\frac{2x + 1}{x - 3} - 3}$", "M1 A1", 2, "$p = 5, q = -1, r = 10, s = -1$ or $p = -5, q = 1, r = -10, s = 1$", 1],
  ["5(a)", "$\\frac{1 + \\sin\\theta + 1 - \\sin\\theta}{1 - \\sin^{2}\\theta}$", "M1 M1", 2, "$\\frac{2}{\\cos^{2}\\theta}$", 1],
  ["5(b)", "$\\frac{6}{\\cos^{2}\\theta} = 12 \\Rightarrow \\cos\\theta = \\pm\\frac{1}{\\sqrt{2}}$", "M1 A1", 2, "$\\theta = 45°, 135°, 225°, 315°$", 2],
  ["6(a)", "Centre $(0, 0)$", "B1", 1, "radius $\\frac{3\\sqrt{5}}{2}$", 1],
  ["6(b)", "$x^{2} + (\\frac{3}{2} - x)^{2} = \\frac{45}{4} \\Rightarrow 2x^{2} - 3x - 9 = 0$, $x = 3$ or $-\\frac{3}{2}$", "M1 A1 A1 M1", 4, "$AB = \\frac{9\\sqrt{2}}{2}$", 2],
  ["7(a)", "$\\frac{dy}{dx} = x^{\\frac{3}{2}} - 6x^{\\frac{1}{2}} + 9x^{-\\frac{1}{2}}$; integrate, then $(4, 7)$", "M1 A1 M1", 3, "$y = \\frac{2}{5}x^{\\frac{5}{2}} - 4x^{\\frac{3}{2}} + 18x^{\\frac{1}{2}} - \\frac{49}{5}$", 2],
  ["7(b)", "Translation", "B1", 1, "Translation by $\\begin{pmatrix} 0 \\\\ k - 7 \\end{pmatrix}$", 1],
  ["8(a)", "Binomial coefficients 1, 4, 6, 4, 1 with powers of 3 and $-2x$", "B1 B1", 2, "$81 - 216x + 216x^{2} - 96x^{3} + 16x^{4}$", 1],
  ["8(b)", "Substitute $x = \\sqrt{2}$ into 8(a)", "M1 A1", 2, "$577 - 408\\sqrt{2}$", 1],
  ["9", "Let $u = x^{\\frac{1}{3}}$: $u^{2} + 2u - 24 = 0$, $u = 4$ or $-6$", "M1 A1", 2, "$x = 64$, $x = -216$", 2],
  ["10(a)", "$a + 6d = 77$, $\\frac{11}{2}(2a + 10d) = 880 \\Rightarrow d = -3$, $a = 95$", "B1 M1 A1", 3, "$38$", 1],
  ["10(b)", "$\\frac{N}{2}(190 - 3(N - 1)) < 50 \\Rightarrow 3N^{2} - 193N + 100 > 0$", "M1 A1 M1", 3, "$N = 64$", 1],
  ["11(a)", "$\\frac{dy}{dx} = -3x^{2} + 18x - 15 = 0 \\Rightarrow x = 1, 5$; points $(1, -10)$ and $(5, 22)$", "M1 A1 A1 M1", 4, "$y = 8x - 18$", 1],
  ["11(b)", "$x = 3$: curve $y = 6$ and line $y = 6$", "B1", 1, "Both give $y = 6$", 0],
  ["11(c)", "$\\int_{3}^{5} (-x^{3} + 9x^{2} - 23x + 15)\\,dx$", "M1 A1 M1", 3, "$4$", 2]
];
export const schemeReply = {
  rows: rows.flatMap(([part, method, codes, marks, final, finalMarks]) => {
    const page = 9 + Math.floor(rows.findIndex(r => r[0] === part) / 2);
    const list = [{ question: part, appliesTo: [part], answer: method, codes, marks, final: finalMarks === 0, page }];
    if (finalMarks > 0) list.push({ question: part, appliesTo: [part], answer: final, codes: finalMarks === 1 ? "A1" : "A1 A1", marks: finalMarks, final: true, page });
    return list;
  })
};

/** Every subpart in paper order, with its marks: 21 subparts, 75 marks. */
export const parts = paperReply.questions.flatMap(x => x.parts.map(p => ({ number: `${x.number}${p.label}`, marks: p.marks, text: p.text })));

// ── What the main student answers ─────────────────────────────────────────────────────────────────────────────
// keys: what is typed into the answer box (→ = right arrow, to leave a power, root or fraction; "sqrt" makes a root).
// marks: what the marking gives (the mock AI's rules below, or the teacher for the written proofs).
// kind: correct | equivalent (a correct answer in another form) | partial | wrong | blank | teacher (marked by hand).
export type Planned = { part: string; keys?: string[]; work?: string[]; marks: number; kind: "correct" | "equivalent" | "partial" | "wrong" | "blank" | "teacher" };
export const mainStudent: Planned[] = [
  { part: "1", keys: ["(0,9) max, (2,5) min"], marks: 5, kind: "correct" },
  { part: "2(a)", keys: ["18.8"], marks: 4, kind: "correct" },
  { part: "2(b)", keys: ["6.34"], marks: 3, kind: "correct" },
  { part: "3(a)", keys: ["a=4,b=-24,c=31"], marks: 4, kind: "correct" },
  { part: "3(b)", keys: ["y=4(x-1)^2", "→", "+2"], marks: 2, kind: "equivalent" },
  { part: "4(a)", keys: ["(3x+1)/(x-2)"], marks: 3, kind: "correct" },
  { part: "4(b)", keys: ["p=5,q=-1,r=10,s=-1"], marks: 2, kind: "partial" },
  { part: "5(a)", work: ["1/(1 − sin θ) + 1/(1 + sin θ) = (1 + sin θ + 1 − sin θ)/(1 − sin²θ)", "= 2/(1 − sin²θ) = 2/cos²θ since 1 − sin²θ = cos²θ"], marks: 3, kind: "teacher" },
  { part: "5(b)", keys: ["45,135,225,315"], marks: 4, kind: "correct" },
  { part: "6(a)", keys: ["(0,0), r=3sqrt5", "→", "/2"], marks: 2, kind: "correct" },
  { part: "6(b)", keys: ["9"], marks: 0, kind: "wrong" },
  { part: "7(a)", keys: ["y=0.4x^2.5", "→", "-4x^1.5", "→", "+18x^0.5", "→", "-9.8"], marks: 5, kind: "equivalent" },
  { part: "7(b)", keys: ["translation (0,k-7)"], marks: 2, kind: "correct" },
  { part: "8(a)", keys: ["81-216x+216x^2", "→", "-96x^3", "→", "+16x^4"], marks: 3, kind: "correct" },
  { part: "8(b)", keys: ["577-408sqrt2"], marks: 3, kind: "correct" },
  { part: "9", keys: ["x=64,x=-216"], marks: 4, kind: "correct" },
  { part: "10(a)", keys: ["38"], marks: 4, kind: "correct" },
  { part: "10(b)", marks: 0, kind: "blank" },
  { part: "11(a)", work: ["dy/dx = −3x² + 18x − 15 = 0, so x² − 6x + 5 = 0 and x = 1 or x = 5", "Stationary points (1, −10) and (5, 22)", "Gradient = (22 + 10)/(5 − 1) = 8, so y + 10 = 8(x − 1), y = 8x − 18"], marks: 5, kind: "teacher" },
  { part: "11(b)", work: ["At x = 3 the curve gives −27 + 81 − 45 − 3 = 6 and the line gives 8 × 3 − 18 = 6, so they meet at (3, 6)"], marks: 1, kind: "teacher" },
  { part: "11(c)", keys: ["4"], marks: 5, kind: "correct" }
];
export const expectedTotal = mainStudent.reduce((s, a) => s + a.marks, 0);   // 64 of 75

/** The mock AI marks a typed answer by what it contains (first matching rule). */
export const answerRules = [
  { match: "\\(0,9\\)[\\s\\S]*max", correct: true, marks: 5, feedback: "Both stationary points and their nature." },
  { match: "18\\.8", correct: true, marks: 4, feedback: "Correct perimeter." },
  { match: "6\\.34", correct: true, marks: 3, feedback: "Correct area." },
  { match: "a=4[\\s\\S]*b=-24[\\s\\S]*c=31", correct: true, marks: 4, feedback: "All three constants." },
  { match: "4\\\\left\\(x-1\\\\right\\)\\^\\{?2\\}?\\+2|4\\(x-1\\)\\^\\{?2\\}?\\+2", correct: true, marks: 2, feedback: "Equivalent to y = 4x² − 8x + 6." },
  { match: "frac\\{\\(?3x\\+1\\)?\\}\\{\\(?x-2\\)?\\}", correct: true, marks: 3, feedback: "Correct inverse." },
  { match: "p=5", correct: false, marks: 2, feedback: "Correct ff(x); the second set of values (p = −5, q = 1, r = −10, s = 1) is missing." },
  { match: "45[\\s\\S]*135[\\s\\S]*225[\\s\\S]*315", correct: true, marks: 4, feedback: "All four angles." },
  { match: "\\(0,0\\)", correct: true, marks: 2, feedback: "Centre and radius." },
  { match: "9\\.8|49", correct: true, marks: 5, feedback: "Correct curve (0.4 = 2/5 and 9.8 = 49/5)." },
  { match: "k-7", correct: true, marks: 2, feedback: "Translation by (0, k − 7)." },
  { match: "81-216x\\+216x", correct: true, marks: 3, feedback: "Full expansion." },
  { match: "577-408", correct: true, marks: 3, feedback: "Correct." },
  { match: "64[\\s\\S]*-216", correct: true, marks: 4, feedback: "Both solutions." },
  { match: "^38$", correct: true, marks: 4, feedback: "Correct 20th term." },
  { match: "^4$", correct: true, marks: 5, feedback: "Correct area." }
];

/** Strings only the answer key / mark scheme contain: the student must not see them before handing in. */
export const secrets = ["577 - 408", "\\frac{9\\sqrt{2}}{2}", "N = 64", "-\\frac{49}{5}", "a = 4$, $b = -24"];

// ── The drawing check: 9709/12 has no "sketch" question, so the sketch pad is checked with one synthetic
// TEST DATA question (not from a Cambridge paper), imported and answered with the same steps. ─────────────────────
export const sketchPaper = { code: "9709/13", session: "October/November", year: 2026 };
export const sketchPaperReply = {
  questions: [{
    number: 1, stem: null, figure: null,
    parts: [{ label: "", text: "TEST DATA: Sketch the graph of $y = 4x^{2} - 8x + 6$ for $0 \le x \le 2$, showing its vertex.", marks: 3, page: 1, kind: "OpenText", needsDrawing: true }]
  }]
};
export const sketchSchemeReply = {
  rows: [
    { question: "1", appliesTo: ["1"], answer: "U-shaped parabola with vertex at $(1, 2)$ and $y$-intercept $6$", codes: "B1 B1 B1", marks: 3, final: true, page: 1 }
  ]
};
