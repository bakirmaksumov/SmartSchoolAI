// Cambridge Mathematics 9709 (A* Math) — shared maths for every chapter page:
//   * AMathMath.parse(text): a typed expression ("3 − 2(x − 1)²", "√(x+2)", "2π") as a function of its letters;
//   * AMathMath.sameNumber / sameSet / sameExpression: how practice answers are checked in the page (exit tests are
//     checked on the server, with the same rules);
//   * AMathMath.tex(element): $…$ and $$…$$ in lesson text typeset with KaTeX (already used across SmartSchoolAI);
//   * AMathMath.plot(spec): a graph drawn from its equations, on true axes with ticks, scale and labels (SVG).
(function () {
  'use strict';

  // ── Expressions ────────────────────────────────────────────────────────────────────────────────────────────────
  const FUNCS = { sqrt: Math.sqrt, ln: Math.log, log: Math.log10, lg: Math.log10, exp: Math.exp, sin: Math.sin, cos: Math.cos, tan: Math.tan,
    sec: x => 1 / Math.cos(x), cosec: x => 1 / Math.sin(x), csc: x => 1 / Math.sin(x), cot: x => 1 / Math.tan(x),
    abs: Math.abs, arcsin: Math.asin, arccos: Math.acos, arctan: Math.atan };
  const FUNC_NAMES = Object.keys(FUNCS).sort((a, b) => b.length - a.length);

  function normalise(raw) {
    return String(raw ?? '').trim()
      .replace(/[−–—]/g, '-').replace(/[×·⋅]/g, '*').replace(/÷/g, '/').replace(/²/g, '^2').replace(/³/g, '^3').replace(/⁴/g, '^4')
      .replace(/(sin|cos|tan)\s*(\^\s*\(?\s*-\s*1\s*\)?|⁻¹)/g, 'arc$1')
      .replace(/½/g, '(1/2)').replace(/π/g, 'pi').replace(/√/g, 'sqrt').replace(/∞/g, 'inf').replace(/\*\*/g, '^').replace(/theta/g, 'θ').replace(/alpha/g, 'α');
  }
  function pow(b, e) {
    if (b < 0 && Math.abs(e - Math.round(e)) > 1e-12) {
      const inv = 1 / e, n = Math.round(inv);
      if (Math.abs(inv - n) < 1e-9 && Math.abs(n % 2) === 1) return -Math.pow(-b, e);
      return NaN;
    }
    return Math.pow(b, e);
  }
  /** A function of the letters ({x: 2}) and the set of letters, or null when the text is not an expression. */
  function parse(raw) {
    const s = normalise(raw);
    if (!s || s.length > 200) return null;
    let i = 0;
    const vars = new Set();
    const peek = () => { while (i < s.length && /\s/.test(s[i])) i++; return s[i] || ''; };
    const fail = () => { throw new Error('parse'); };
    function expr() {
      let left = term();
      for (;;) {
        const c = peek();
        if (c !== '+' && c !== '-') return left;
        i++;
        const right = term(), l = left;
        left = c === '+' ? v => l(v) + right(v) : v => l(v) - right(v);
      }
    }
    function term() {
      let left = unary();
      for (;;) {
        const c = peek();
        if (c === '*' || c === '/') { i++; const r = unary(), l = left; left = c === '*' ? v => l(v) * r(v) : v => l(v) / r(v); }
        else if (/[A-Za-zθα0-9.(|]/.test(c)) { const r = power(), l = left; left = v => l(v) * r(v); }
        else return left;
      }
    }
    function unary() {
      const c = peek();
      if (c === '-') { i++; const u = unary(); return v => -u(v); }
      if (c === '+') { i++; return unary(); }
      return power();
    }
    function power() {
      const b = primary();
      if (peek() === '^') { i++; const e = peek() === '-' ? unary() : power(); return v => pow(b(v), e(v)); }
      return b;
    }
    function primary() {
      const c = peek();
      if (c === '(') { i++; const e = expr(); if (peek() !== ')') fail(); i++; return e; }
      if (c === '|') { i++; const e = expr(); if (peek() !== '|') fail(); i++; return v => Math.abs(e(v)); }
      if (/[0-9.]/.test(c)) {
        const m = /^[0-9]*\.?[0-9]+|^[0-9]+\.?/.exec(s.slice(i)); if (!m) fail();
        i += m[0].length; const n = Number(m[0]); if (!Number.isFinite(n)) fail();
        return () => n;
      }
      if (/[A-Za-zθα]/.test(c)) {
        for (const f of FUNC_NAMES) {
          if (s.startsWith(f, i) && (f === 'sqrt' || !/[A-Za-z]/.test(s[i + f.length] || ''))) {
            i += f.length;
            const arg = peek() === '(' ? primary() : power(), fn = FUNCS[f];
            return v => fn(arg(v));
          }
        }
        if (s.startsWith('pi', i)) { i += 2; return () => Math.PI; }
        if (s.startsWith('inf', i)) { i += 3; return () => Infinity; }
        const name = s[i]; i++;
        if (name === 'e') return () => Math.E;
        vars.add(name);
        return v => (name in v ? v[name] : NaN);
      }
      fail();
    }
    try {
      const f = expr();
      if (peek() !== '') return null;
      return { at: f, vars };
    } catch (e) { return null; }
  }
  const stripLeft = raw => { const s = String(raw ?? ''); const k = s.lastIndexOf('='); return k >= 0 ? s.slice(k + 1) : s; };
  function number(raw) {
    const p = parse(stripLeft(raw));
    if (!p || p.vars.size) return null;
    const v = p.at({});
    return Number.isFinite(v) ? v : null;
  }
  // Equal up to rounding error: 1e-9 for ordinary sizes, 1e-12 relative for large counts (10^10 + 1 ≠ 10^10).
  const close = (a, b) => Math.abs(a - b) <= Math.max(1e-9, 1e-12 * Math.max(Math.abs(a), Math.abs(b)));
  const roundSf = (v, sf) => { if (v === 0) return 0; const k = Math.pow(10, sf - 1 - Math.floor(Math.log10(Math.abs(v)))); return Math.round(v * k) / k; };
  function sameNumber(g, k, rule = {}) {
    if (close(g, k)) return true;
    if (Number.isInteger(rule.dp)) return Math.abs(Number(g.toFixed(rule.dp)) - Number(k.toFixed(rule.dp))) < Math.pow(10, -rule.dp) / 2;
    if (Number.isInteger(rule.sf)) return close(roundSf(g, rule.sf), roundSf(k, rule.sf));
    return false;
  }
  function numbers(raw) {
    const parts = normalise(raw).split(/\s*(?:,|;|\bor\b|\band\b)\s*/).map(p => p.trim()).filter(Boolean);
    const out = [];
    for (const p of parts) { const v = number(p); if (v === null) return null; out.push(v); }
    return out;
  }
  function sameSet(given, keys, rule) {
    if (!given || given.length !== keys.length) return false;
    const left = keys.slice();
    for (const g of given) { const i = left.findIndex(k => sameNumber(g, k, rule)); if (i < 0) return false; left.splice(i, 1); }
    return true;
  }
  const SAMPLES = [0.37, 1.21, 2.53, -0.71, 3.17, 0.83, -1.9, 4.6, 0.11, 6.3, -0.43, -2.65];
  /** plusC: an indefinite integral — a trailing "+ c" is ignored and any constant difference from the key is accepted. */
  function sameExpression(given, key, plusC = false) {
    let text = stripLeft(given);
    if (plusC) text = String(text ?? '').replace(/\s*[+-]\s*[cCkK]\s*$/, '');
    const g = parse(text), k = parse(key);
    if (!g || !k) return false;
    for (const v of g.vars) if (!k.vars.has(v)) return false;
    const vars = [...new Set([...k.vars, ...g.vars])];
    let compared = 0, offset = null;
    for (let i = 0; i < SAMPLES.length; i++) {
      const values = {}; vars.forEach((v, j) => { values[v] = SAMPLES[(i + 3 * j) % SAMPLES.length]; });
      const a = g.at(values), b = k.at(values), aOk = Number.isFinite(a), bOk = Number.isFinite(b);
      if (aOk !== bOk) return false;
      if (!aOk) continue;
      if (plusC && offset === null) offset = a - b;
      const d = plusC ? a - b - offset : a - b;
      if (Math.abs(d) > 1e-7 * Math.max(1, Math.abs(a), Math.abs(b))) return false;
      compared++;
    }
    return compared >= 4;
  }
  /** A practice answer against its key: { kind, value | values, dp, sf }. */
  function check(kind, given, key) {
    if (kind === 'choice') return Number(given) === key.value;
    if (kind === 'numbers') return sameSet(numbers(given), key.values.map(number), key);
    if (kind === 'expression') return (key.values || [key.value]).some(k => sameExpression(given, k, !!key.plusC));
    const g = number(given);
    return g !== null && (key.values || [key.value]).some(k => { const v = number(k);
      return v !== null && (typeof key.tol === 'number' ? Math.abs(g - v) <= key.tol + 1e-9 : sameNumber(g, v, key)); });
  }

  // ── Formulas ───────────────────────────────────────────────────────────────────────────────────────────────────
  function tex(el) {
    if (!el || typeof window.renderMathInElement !== 'function') return;
    window.renderMathInElement(el, {
      delimiters: [{ left: '$$', right: '$$', display: true }, { left: '$', right: '$', display: false }],
      throwOnError: false, ignoredClasses: ['am-no-tex']
    });
  }

  // ── Graphs ─────────────────────────────────────────────────────────────────────────────────────────────────────
  const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  const fmt = n => { const r = Math.round(n * 1000) / 1000; return (Object.is(r, -0) ? 0 : r).toString().replace('-', '−'); };
  /** The geometry of a graph: its window, scale and the mapping between graph and picture coordinates. */
  function frame(spec) {
    if (spec.piTicks && !spec.xStep) spec = { ...spec, xStep: Math.PI / 2 };
    const pad = { l: 44, r: 18, t: 18, b: 34 };
    const x0 = spec.xMin ?? -5, x1 = spec.xMax ?? 5, y0 = spec.yMin ?? -5, y1 = spec.yMax ?? 5;
    let W = spec.width || 520, H = spec.height || 400, narrow = false;
    // One unit is the same length on both axes, as in the book: circles round, perpendiculars square, a sector its true
    // shape. On by default when the window is near square (statistics graphs, 0 to 0.3 against 0 to 10, keep the
    // stretched box); equal: true forces it, equal: false turns it off; a figure with its own width and height keeps them.
    const gw = W - pad.l - pad.r, gh = H - pad.t - pad.b, ratio = (gw / (x1 - x0)) / (gh / (y1 - y0));
    if (!spec.width && !spec.height && spec.equal !== false && (spec.equal || (ratio >= 0.6 && ratio <= 2.2))) {
      const s = Math.min(gw / (x1 - x0), (520 - pad.t - pad.b) / (y1 - y0));
      W = Math.round(pad.l + pad.r + (x1 - x0) * s); H = Math.round(pad.t + pad.b + (y1 - y0) * s);
      narrow = W < 520;
    }
    const X = x => pad.l + (x - x0) / (x1 - x0) * (W - pad.l - pad.r);
    const Y = y => H - pad.b - (y - y0) / (y1 - y0) * (H - pad.t - pad.b);
    const fromX = px => x0 + (px - pad.l) / (W - pad.l - pad.r) * (x1 - x0);
    const fromY = py => y0 + (H - pad.b - py) / (H - pad.t - pad.b) * (y1 - y0);
    return { W, H, narrow, pad, x0, x1, y0, y1, X, Y, fromX, fromY, xStep: spec.xStep || 1, yStep: spec.yStep || 1 };
  }
  function axes(spec, f) {
    let g = '';
    const xs = [], ys = [];
    for (let x = Math.ceil(f.x0 / f.xStep) * f.xStep; x <= f.x1 + 1e-9; x += f.xStep) xs.push(Math.round(x * 1e6) / 1e6);
    for (let y = Math.ceil(f.y0 / f.yStep) * f.yStep; y <= f.y1 + 1e-9; y += f.yStep) ys.push(Math.round(y * 1e6) / 1e6);
    if (spec.grid !== false) {
      for (const x of xs) g += `<line class="am-grid" x1="${f.X(x)}" y1="${f.Y(f.y0)}" x2="${f.X(x)}" y2="${f.Y(f.y1)}"/>`;
      for (const y of ys) g += `<line class="am-grid" x1="${f.X(f.x0)}" y1="${f.Y(y)}" x2="${f.X(f.x1)}" y2="${f.Y(y)}"/>`;
    }
    if (spec.axes === false) return g;
    const ax = Math.min(Math.max(0, f.y0), f.y1), ay = Math.min(Math.max(0, f.x0), f.x1);
    g += `<line class="am-axis" x1="${f.X(f.x0)}" y1="${f.Y(ax)}" x2="${f.X(f.x1)}" y2="${f.Y(ax)}" marker-end="url(#am-arrow)"/>`;
    // yTicks: false — a one-dimensional picture (box plots): no y-axis, ticks or name.
    const yAxis = spec.yTicks !== false;
    if (yAxis) g += `<line class="am-axis" x1="${f.X(ay)}" y1="${f.Y(f.y0)}" x2="${f.X(ay)}" y2="${f.Y(f.y1)}" marker-end="url(#am-arrow)"/>`;
    const every = spec.labelEvery || 1;
    // ticks: false — a sketch "not to scale", as in the book: both axes and O, no numbers (use with grid: false).
    const nums = spec.ticks !== false;
    // piTicks: x in radians, ticks every xStep labelled as multiples of π (π/2, π, 3π/2 …).
    const piLabel = x => { const k = Math.round(x / (Math.PI / 2)); if (!k) return '0'; const sign = k < 0 ? '−' : ''; const a = Math.abs(k);
      return sign + (a % 2 === 0 ? (a / 2 === 1 ? 'π' : (a / 2) + 'π') : (a === 1 ? 'π/2' : a + 'π/2')); };
    if (nums) xs.forEach((x, n) => { if (x !== 0 && n % every === 0) g += `<text class="am-tick" x="${f.X(x)}" y="${f.Y(ax) + 15}" text-anchor="middle">${spec.piTicks ? piLabel(x) : fmt(x)}</text>`; });
    if (yAxis && nums) ys.forEach((y, n) => { if (y !== 0 && n % every === 0) g += `<text class="am-tick" x="${f.X(ay) - 6}" y="${f.Y(y) + 4}" text-anchor="end">${fmt(y)}</text>`; });
    // O only where the axes really cross at the origin (not where a window from 140 or 20 starts).
    if (yAxis && ax === 0 && ay === 0) g += `<text class="am-tick" x="${f.X(ay) - 6}" y="${f.Y(ax) + 15}" text-anchor="end">O</text>`;
    g += `<text class="am-axis-name" x="${f.X(f.x1) - 2}" y="${f.Y(ax) - 8}" text-anchor="end">${esc(spec.xLabel || 'x')}</text>`;
    if (yAxis) g += `<text class="am-axis-name" x="${f.X(ay) + 8}" y="${f.Y(f.y1) + 12}">${esc(spec.yLabel || 'y')}</text>`;
    return g;
  }
  /** Points of a curve y = fn(x) over [a, b], split where it leaves the window or is undefined. */
  function curvePath(fn, a, b, f) {
    const p = parse(fn); if (!p) return '';
    const n = 400; let d = '', pen = false;
    const yLimit = (f.y1 - f.y0) * 4;
    for (let i = 0; i <= n; i++) {
      const x = a + (b - a) * i / n, y = p.at({ x });
      if (!Number.isFinite(y) || y > f.y1 + yLimit || y < f.y0 - yLimit) { pen = false; continue; }
      d += (pen ? 'L' : 'M') + f.X(x).toFixed(1) + ' ' + f.Y(y).toFixed(1) + ' '; pen = true;
    }
    return d;
  }
  function figure(spec, f) {
    // Words go on top of every line (t, drawn last and not clipped), each with a white halo, so no line runs through a label.
    let g = '', t = '';
    // fills: shaded regions [{ points: [[x, y], …] }], under everything else; dashes: dashed segments [x1, y1, x2, y2].
    for (const r of spec.fills || []) g += `<polygon class="am-fill" points="${r.points.map(p => f.X(p[0]).toFixed(1) + ',' + f.Y(p[1]).toFixed(1)).join(' ')}"/>`;
    for (const s of spec.dashes || []) g += `<line class="am-curve am-dashed" x1="${f.X(s[0])}" y1="${f.Y(s[1])}" x2="${f.X(s[2])}" y2="${f.Y(s[3])}"/>`;
    for (const c of spec.curves || []) {
      const d = c.points ? c.points.map((p, i) => (i ? 'L' : 'M') + f.X(p[0]).toFixed(1) + ' ' + f.Y(p[1]).toFixed(1)).join(' ')
                         : curvePath(c.fn, c.from ?? f.x0, c.to ?? f.x1, f);
      g += `<path class="am-curve${c.dashed ? ' am-dashed' : ''}${c.accent ? ' am-accent' : ''}" d="${d}"/>`;
      if (c.label) t += `<text class="am-curve-label" x="${f.X(c.label.x)}" y="${f.Y(c.label.y)}">${esc(c.label.text)}</text>`;
    }
    for (const l of spec.lines || []) {
      if ('x' in l) g += `<line class="am-asymptote" x1="${f.X(l.x)}" y1="${f.Y(f.y0)}" x2="${f.X(l.x)}" y2="${f.Y(f.y1)}"/>`;
      else g += `<line class="am-asymptote" x1="${f.X(f.x0)}" y1="${f.Y(l.y)}" x2="${f.X(f.x1)}" y2="${f.Y(l.y)}"/>`;
      if (l.label) t += `<text class="am-curve-label" x="${('x' in l ? f.X(l.x) + 4 : f.X(f.x1) - 4) + (l.dx || 0)}" y="${('x' in l ? f.Y(f.y1) + 12 : f.Y(l.y) - 5) + (l.dy || 0)}" text-anchor="${'x' in l ? 'start' : 'end'}">${esc(l.label)}</text>`;
    }
    for (const s of spec.segments || []) g += `<line class="am-curve" x1="${f.X(s[0])}" y1="${f.Y(s[1])}" x2="${f.X(s[2])}" y2="${f.Y(s[3])}"/>`;
    for (const p of spec.points || []) {
      g += `<circle class="am-point${p.open ? ' am-open' : ''}" cx="${f.X(p.x)}" cy="${f.Y(p.y)}" r="4.5"/>`;
      if (p.label) t += `<text class="am-point-label" x="${f.X(p.x) + (p.dx ?? 7)}" y="${f.Y(p.y) + (p.dy ?? -7)}">${esc(p.label)}</text>`;
    }
    for (const l of spec.labels || []) t += `<text class="am-point-label" x="${f.X(l.x)}" y="${f.Y(l.y)}" text-anchor="${l.anchor || 'start'}">${esc(l.text)}</text>`;
    return [g, t];
  }
  /** A data table for a question: { head?: [..], rows: [[..]], caption? }. Cells may contain $TeX$; text is escaped. */
  function table(t) {
    if (!t || !Array.isArray(t.rows)) return '';
    const cell = (tag, c) => `<${tag}>${esc(c)}</${tag}>`;
    return `<div class="am-table-wrap"><table class="am-table">${t.caption ? `<caption>${esc(t.caption)}</caption>` : ''}
      ${t.head ? `<thead><tr>${t.head.map(c => cell('th', c)).join('')}</tr></thead>` : ''}
      <tbody>${t.rows.map(r => `<tr>${r.map((c, i) => cell(i === 0 && t.rowHeads ? 'th' : 'td', c)).join('')}</tr>`).join('')}</tbody></table></div>`;
  }
  /** A graph as an SVG string; `inner` adds layers (the drawing editor's). */
  function plot(spec, extra = {}) {
    const f = frame(spec), [lines, words] = figure(spec, f);
    const clip = 'am-clip-' + Math.random().toString(36).slice(2, 8);
    return `<svg class="am-graph${extra.className ? ' ' + extra.className : ''}" viewBox="0 0 ${f.W} ${f.H}"${f.narrow ? ` style="max-width:${(f.W / 5.2).toFixed(1)}%;margin-inline:auto"` : ''} role="img" aria-label="${esc(spec.alt || spec.title || 'Graph')}" ${extra.attrs || ''}>
      <defs><marker id="am-arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="7" markerHeight="7" orient="auto-start-reverse"><path d="M0 0L10 5L0 10z" class="am-arrowhead"/></marker>
      <clipPath id="${clip}"><rect x="${f.pad.l}" y="${f.pad.t}" width="${f.W - f.pad.l - f.pad.r}" height="${f.H - f.pad.t - f.pad.b}"/></clipPath></defs>
      ${spec.title ? `<title>${esc(spec.title)}</title>` : ''}${axes(spec, f)}<g clip-path="url(#${clip})">${lines}</g>${words}${extra.inner || ''}</svg>`;
  }

  // ── Key Points from the coursebook ─────────────────────────────────────────────────────────────────────────────
  /** The chapter's Key Point boxes as printed in the coursebook: [{ n: '4.2', text }], text with $…$ maths, one line per
   *  line, "• " for a bullet and **bold**. Escaped first, so < and > in maths stay text for KaTeX. */
  function keyPoints(list, book) {
    if (!Array.isArray(list) || !list.length) return '';
    const line = l => esc(l).replace(/\*\*(.+?)\*\*/g, '<strong>$1</strong>');
    const body = t => t.split(/\r?\n/).map(l => l.startsWith('• ') ? `<li>${line(l.slice(2))}</li>` : `<p>${line(l)}</p>`).join('')
      .replace(/(<li>.*?<\/li>)+/g, s => `<ul>${s}</ul>`);
    return `<section class="am-keypoints" data-keypoints aria-labelledby="kp-title"><h2 id="kp-title">${window.t ? window.t('Key points from the coursebook') : 'Key points from the coursebook'}</h2>`
      + (book ? `<p class="am-citation">${esc(book)}</p>` : '')
      + list.map(k => `<div class="am-keypoint" data-keypoint="${esc(k.n)}"><div class="am-keypoint-head">${window.t ? window.t('KEY POINT {0}', esc(k.n)) : 'KEY POINT ' + esc(k.n)}</div><div class="am-keypoint-body">${body(k.text)}</div></div>`).join('')
      + '</section>';
  }

  window.AMathMath = { parse, number, numbers, sameNumber, sameSet, sameExpression, check, tex, plot, table, frame, esc, fmt, keyPoints };
})();
