/* ═══════════════════════════════════════════════════════════════════════════
   math-text.js – readable text for AI-written maths.

   AI replies and OCR transcriptions arrive as prose with LaTeX mixed in
   ("$y_{1,2} = \pm 2$", "\frac{1}{2}", "\left(x-2\right)^2"). This module shows
   them as readable text ("y₁,₂ = ± 2", "1/2", "(x − 2)²") and renders markdown
   prose safely, building DOM nodes only — never HTML strings — so untrusted
   model output cannot inject markup.

   Notation it cannot convert reliably (\int, \begin{cases}, \overline, unknown
   commands…) is NOT guessed at: the original expression is kept, in data-latex
   and in the returned string, and shown formatted through KaTeX when available.

   Public API (window.MathText):
     toReadable(latex)   -> { text, ok }          one expression, no delimiters
     inline(str)         -> { text, hasComplex }  plain string, delimiters removed
     renderInto(el, str)                          markdown + maths into el (replaces content)
     typeset(el)                                  KaTeX for the complex spans left in el
   ═══════════════════════════════════════════════════════════════════════════ */
(function (global) {
  'use strict';

  // ── Symbol tables ─────────────────────────────────────────────────────────
  var SYMBOLS = {
    pm: '±', mp: '∓', times: '×', div: '÷', cdot: '·', ast: '∗',
    le: '≤', leq: '≤', ge: '≥', geq: '≥', ne: '≠', neq: '≠', approx: '≈', equiv: '≡', sim: '∼',
    infty: '∞', pi: 'π', theta: 'θ', alpha: 'α', beta: 'β', gamma: 'γ', delta: 'δ', Delta: 'Δ',
    lambda: 'λ', mu: 'μ', sigma: 'σ', Sigma: 'Σ', omega: 'ω', Omega: 'Ω', phi: 'φ', epsilon: 'ε', rho: 'ρ', tau: 'τ',
    rightarrow: '→', to: '→', leftarrow: '←', Rightarrow: '⇒', Leftarrow: '⇐', Leftrightarrow: '⇔', leftrightarrow: '↔',
    circ: '°', degree: '°', angle: '∠', triangle: '△', parallel: '∥', perp: '⊥',
    'in': '∈', notin: '∉', subset: '⊂', subseteq: '⊆', cup: '∪', cap: '∩', forall: '∀', exists: '∃', emptyset: '∅',
    ldots: '…', dots: '…', cdots: '…',
    lbrack: '[', rbrack: ']', lbrace: '{', rbrace: '}', lparen: '(', rparen: ')', langle: '⟨', rangle: '⟩',
    vert: '|', lvert: '|', rvert: '|'
  };
  var SPACES = { quad: '  ', qquad: '    ', ',': ' ', ';': ' ', ':': ' ', ' ': ' ', '!': '' };
  var FUNCTIONS = { sin: 1, cos: 1, tan: 1, cot: 1, sec: 1, csc: 1, log: 1, ln: 1, exp: 1, min: 1, max: 1, lim: 1, arcsin: 1, arccos: 1, arctan: 1 };
  var TEXT_WRAPPERS = { text: 1, textbf: 1, textit: 1, mathrm: 1, mathbf: 1, mathit: 1, operatorname: 1, boldsymbol: 1, mathbb: 1 };
  var IGNORED = { left: 1, right: 1, displaystyle: 1, textstyle: 1, big: 1, Big: 1, bigg: 1, Bigg: 1 };

  var SUP = { '0': '⁰', '1': '¹', '2': '²', '3': '³', '4': '⁴', '5': '⁵', '6': '⁶', '7': '⁷', '8': '⁸', '9': '⁹',
              '+': '⁺', '−': '⁻', '-': '⁻', '=': '⁼', '(': '⁽', ')': '⁾', 'n': 'ⁿ', 'i': 'ⁱ' };
  var SUB = { '0': '₀', '1': '₁', '2': '₂', '3': '₃', '4': '₄', '5': '₅', '6': '₆', '7': '₇', '8': '₈', '9': '₉',
              '+': '₊', '−': '₋', '-': '₋', '=': '₌', '(': '₍', ')': '₎', ',': ',' };

  function has(obj, key) { return Object.prototype.hasOwnProperty.call(obj, key); }

  function mapAll(str, table) {
    var out = '';
    for (var i = 0; i < str.length; i++) {
      if (!has(table, str[i])) return null;
      out += table[str[i]];
    }
    return out;
  }

  // ── LaTeX → readable text ─────────────────────────────────────────────────
  // A small recursive-descent converter. `ok` turns false the moment something
  // is met that has no faithful plain-text form; the caller then keeps the original.
  function convert(src) {
    var i = 0, ok = true;

    function skipSpaces() { while (i < src.length && /\s/.test(src[i])) i++; }

    // One argument: a {group}, a \command, or a single character.
    function readArgSource() {
      skipSpaces();
      if (i >= src.length) return '';
      if (src[i] === '{') {
        var depth = 0, start = i + 1;
        for (; i < src.length; i++) {
          if (src[i] === '\\') { i++; continue; }
          if (src[i] === '{') depth++;
          else if (src[i] === '}') { depth--; if (depth === 0) { i++; return src.slice(start, i - 1); } }
        }
        ok = false;                       // unbalanced braces
        return src.slice(start);
      }
      if (src[i] === '\\') {
        var m = /^\\([A-Za-z]+|[\s\S])/.exec(src.slice(i));
        i += m[0].length;
        return m[0];
      }
      return src[i++];
    }

    function sub(text) {                  // convert a fragment with a fresh parser
      var r = convert(text);
      if (!r.ok) ok = false;
      return r.text;
    }

    function rawText(text) {              // \text{…}: content verbatim, spaces kept
      return text.replace(/\\([{}%$&#_])/g, '$1').replace(/\\ /g, ' ');
    }

    // "(x − 2)²" is already one unit; only an unbracketed compound needs wrapping.
    function isBracketed(s) {
      if (s[0] !== '(') return false;
      var depth = 0;
      for (var k = 0; k < s.length; k++) {
        if (s[k] === '(') depth++;
        else if (s[k] === ')') { depth--; if (depth === 0) return /^[⁰¹²³⁴⁵⁶⁷⁸⁹⁺⁻ⁿⁱ]*$/.test(s.slice(k + 1)); }
      }
      return false;
    }
    function needsParens(s) { return !isBracketed(s) && /[\s+−*/×·÷=,]/.test(s.replace(/^−/, '')); }
    function wrap(s) { return needsParens(s) ? '(' + s + ')' : s; }

    function script(kind) {               // after ^ or _
      var arg = sub(readArgSource());
      if (kind === '^') {
        if (/^[°∘]$/.test(arg)) return '°';                    // 360^\circ → 360°
        if (/^['′]+$/.test(arg)) return arg;                   // f^{\prime}, f^' → f′
        if (/^(st|nd|rd|th)$/.test(arg)) return arg;           // 10^{\text{th}} → 10th
      }
      var mapped = mapAll(arg, kind === '^' ? SUP : SUB);
      if (mapped !== null && arg !== '') return mapped;
      return kind + (arg.length > 1 ? '(' + arg + ')' : arg);
    }

    var out = '';
    var BINARY_AFTER = /[^\s(\[{=+−,;<>±∓×·÷/|]$/;   // previous char that makes +/−/= binary
    var skipSpace = false;

    while (i < src.length) {
      var c = src[i];

      if (c === '\\') {
        var m = /^\\([A-Za-z]+|[\s\S])/.exec(src.slice(i));
        var name = m[1];
        i += m[0].length;
        skipSpace = false;

        if (name === 'pm' || name === 'mp') {            // "y = ±2" as a sign, "a ± b" as an operator
          var before = out.replace(/ +$/, '');
          out = (before !== '' && BINARY_AFTER.test(before)) ? before + ' ' + SYMBOLS[name] + ' ' : out + SYMBOLS[name];
          skipSpace = true;
          continue;
        }
        if (has(SPACES, name)) { out += SPACES[name]; continue; }
        if (has(SYMBOLS, name)) { out += SYMBOLS[name]; continue; }
        if (has(IGNORED, name)) {
          if (name === 'left' || name === 'right') {     // "\left." is an invisible delimiter
            skipSpaces();
            if (src[i] === '.') i++;
          }
          continue;
        }
        if (has(FUNCTIONS, name)) { out += name; continue; }
        if (has(TEXT_WRAPPERS, name)) { out += rawText(readArgSource()); continue; }
        if (name === 'frac' || name === 'dfrac' || name === 'tfrac') {
          var num = sub(readArgSource());
          var den = sub(readArgSource());
          var fraction = wrap(num) + '/' + wrap(den);
          // A function's argument keeps its brackets: "cos⁻¹(10/15)", not "cos⁻¹10/15".
          var afterFunction = /(sin|cos|tan|cot|sec|csc|log|ln|exp|arcsin|arccos|arctan)[⁰¹²³⁴⁵⁶⁷⁸⁹⁻]*\s*$/.test(out);
          out += afterFunction && !isBracketed(fraction) ? '(' + fraction + ')' : fraction;
          continue;
        }
        if (name === 'sqrt') {
          var index = '';
          skipSpaces();
          if (src[i] === '[') {
            var close = src.indexOf(']', i);
            if (close < 0) { ok = false; } else { index = src.slice(i + 1, close); i = close + 1; }
          }
          var radicand = sub(readArgSource());
          var root = index ? (mapAll(index, SUP) || ('(' + index + ')')) + '√' : '√';
          out += root + (/^[\w.²³]+$/.test(radicand) ? radicand : '(' + radicand + ')');
          continue;
        }
        if (/^[{}%$&#_]$/.test(name)) { out += name; continue; }          // \{ \} \% \$ …

        ok = false;                                                      // \int, \begin, \overline, unknown…
        out += '\\' + name;
        continue;
      }

      if (c === '{') { out += sub(readArgSource()); continue; }
      if (c === '}') { i++; continue; }
      if (c === '^' || c === '_') { i++; skipSpace = false; out += script(c); continue; }
      if (c === '~') { out += ' '; i++; continue; }

      if (/\s/.test(c)) {
        i++;
        if (!skipSpace && out !== '' && !/\s$/.test(out)) out += ' ';
        continue;
      }

      if (c === '+' || c === '-' || c === '−' || c === '=' || c === '<' || c === '>') {
        var op = c === '-' ? '−' : c;
        i++;
        var prev = out.replace(/ +$/, '');
        // A sign ("-2", "(-2", "= -2") hugs its number; anything after an operand is binary.
        var isBinary = c === '=' || c === '<' || c === '>' || (prev !== '' && BINARY_AFTER.test(prev));
        if (isBinary) { out = prev + ' ' + op + ' '; }
        else          { out += op; }
        skipSpace = true;
        continue;
      }

      skipSpace = false;
      out += c;
      i++;
    }

    return { text: out.replace(/^ +| +$/g, ''), ok: ok };
  }

  // ── Splitting prose from maths ────────────────────────────────────────────
  // $…$ is only maths when it looks like it: the opener is followed by a
  // non-space, the closer is preceded by one and not followed by a digit
  // ("costs $5 and $6" stays prose), and it sits in one paragraph and is short.
  // This is what stops a stray "$" from turning a whole sentence into maths.
  function findInlineClose(t, from) {
    if (from >= t.length || /\s/.test(t[from])) return -1;
    var limit = Math.min(t.length, from + 400);
    for (var j = from; j < limit; j++) {
      var ch = t[j];
      if (ch === '\\') { j++; continue; }
      if (ch === '\n' && t[j + 1] === '\n') return -1;
      if (ch === '$') {
        // A space before the closing $ means a price ("$5 and $10"), except after "=": mark schemes write "$y = $".
        if ((/\s/.test(t[j - 1]) && !/=\s*$/.test(t.slice(from, j))) || /\d/.test(t[j + 1] || '')) return -1;
        return j;
      }
    }
    return -1;
  }

  function segment(text) {
    var segs = [], buf = '', i = 0, n = text.length;
    function flush() { if (buf) { segs.push({ type: 'text', value: buf }); buf = ''; } }
    function math(value, display, raw) { flush(); segs.push({ type: 'math', value: value, display: display, raw: raw }); }

    while (i < n) {
      var c = text[i], next = text[i + 1], end;
      if (c === '\\' && next === '(' && (end = text.indexOf('\\)', i + 2)) > 0) {
        math(text.slice(i + 2, end), false, text.slice(i, end + 2)); i = end + 2; continue;
      }
      if (c === '\\' && next === '[' && (end = text.indexOf('\\]', i + 2)) > 0) {
        math(text.slice(i + 2, end), true, text.slice(i, end + 2)); i = end + 2; continue;
      }
      if (c === '\\' && next === '$') { buf += '$'; i += 2; continue; }
      if (c === '$' && next === '$' && (end = text.indexOf('$$', i + 2)) > i + 1) {
        math(text.slice(i + 2, end), true, text.slice(i, end + 2)); i = end + 2; continue;
      }
      if (c === '$' && (end = findInlineClose(text, i + 1)) > i) {
        math(text.slice(i + 1, end), false, text.slice(i, end + 1)); i = end + 1; continue;
      }
      buf += c; i++;
    }
    flush();
    return segs;
  }

  // Maths the model forgot to delimit ("\left(x-2\right)^2+3" in a sentence).
  var BARE = /[^\s$]*\\[A-Za-z]+[^\s$]*/g;
  function convertBare(prose) {
    return caretPowers(prose.replace(BARE, function (token) {
      var tail = /[.,;:!?]+$/.exec(token);
      var core = tail ? token.slice(0, token.length - tail[0].length) : token;
      var r = convert(core);
      return r.ok ? r.text + (tail ? tail[0] : '') : token;
    }));
  }

  // Powers typed on a keyboard, as students write their working ("2x^2+3", "(x+1)^2", "x^{10}", "e^(n+1)", "x^-1"):
  // shown as superscripts. A power that has no superscript form ("x^(1/2)", "2^x") is left as typed.
  var CARET = /\^\s*(\{[^{}\n]{1,20}\}|\([^()\n]{1,20}\)|[−-]?\d+(?:\.\d+)?)/g;
  function caretPowers(text) {
    if (text.indexOf('^') < 0) return text;
    return text.replace(CARET, function (all, exp) {
      var inner = exp[0] === '{' || exp[0] === '(' ? exp.slice(1, -1) : exp;   // the brackets only group the power
      var mapped = mapAll(inner.replace(/\s+/g, ''), SUP);
      return mapped === null ? all : mapped;
    });
  }

  /** Plain-string form: delimiters removed, simple maths readable, complex maths left as written. */
  function inline(str) {
    var hasComplex = false;
    var text = segment(String(str == null ? '' : str)).map(function (s) {
      if (s.type === 'text') return convertBare(s.value);
      var r = convert(s.value);
      if (r.ok) return r.text;
      hasComplex = true;
      return s.raw;                      // keep the original, delimiters included
    }).join('');
    return { text: text, hasComplex: hasComplex };
  }

  // ── Markdown prose → DOM (no innerHTML) ──────────────────────────────────
  var PH_OPEN = '', PH_CLOSE = '';

  function el(tag, className) {
    var e = document.createElement(tag);
    if (className) e.className = className;
    return e;
  }

  function mathNode(seg) {
    var r = convert(seg.value);
    var span = el('span', r.ok ? 'math-text' : 'math-text math-complex');
    if (r.ok) {
      span.textContent = r.text;
    } else {
      span.setAttribute('data-latex', seg.value);
      span.setAttribute('data-display', seg.display ? '1' : '0');
      span.setAttribute('title', window.t ? window.t('Complex notation, shown formatted') : 'Complex notation, shown formatted');
      span.textContent = seg.raw;        // KaTeX replaces this; the original stays if it cannot
    }
    return span;
  }

  // **bold**, *italic*, `code` over text whose maths is already replaced by placeholders.
  function inlineNodes(text, mathSegs, parent) {
    var re = /\*\*(?=\S)([\s\S]+?)\*\*|\*(?=[^\s*])([^*\n]+?)\*|`([^`\n]+)`/g;
    var last = 0, m;
    var placeholder = new RegExp(PH_OPEN + '(\\d+)' + PH_CLOSE);
    function plain(s) {
      var parts = s.split(placeholder);
      for (var k = 0; k < parts.length; k++) {
        if (k % 2 === 0) { if (parts[k]) parent.appendChild(document.createTextNode(convertBare(parts[k]))); }
        else parent.appendChild(mathNode(mathSegs[parseInt(parts[k], 10)]));
      }
    }
    while ((m = re.exec(text)) !== null) {
      plain(text.slice(last, m.index));
      var node;
      if (m[1] !== undefined)      { node = el('strong'); inlineNodes(m[1], mathSegs, node); }
      else if (m[2] !== undefined) { node = el('em');     inlineNodes(m[2], mathSegs, node); }
      else                         { node = el('code');   node.textContent = m[3]; }
      parent.appendChild(node);
      last = m.index + m[0].length;
    }
    plain(text.slice(last));
  }

  function lineNodes(line, parent) {
    var mathSegs = [];
    var withPlaceholders = segment(line).map(function (s) {
      if (s.type === 'text') return s.value;
      mathSegs.push(s);
      return PH_OPEN + (mathSegs.length - 1) + PH_CLOSE;
    }).join('');
    inlineNodes(withPlaceholders, mathSegs, parent);
  }

  function renderInto(target, str) {
    while (target.firstChild) target.removeChild(target.firstChild);
    var text = String(str == null ? '' : str).replace(/\r\n?/g, '\n');
    // Display maths ($$…$$) may span lines; keep each block on one logical line.
    text = text.replace(/\$\$([\s\S]+?)\$\$/g, function (all, body) { return '$$' + body.replace(/\n+/g, ' ') + '$$'; });

    var para = null, list = null, listTag = '';
    function endList() { list = null; listTag = ''; }

    text.split('\n').forEach(function (line) {
      if (!line.trim()) { para = null; endList(); return; }

      var heading = /^\s{0,3}#{1,6}\s+(.*)$/.exec(line);
      var bullet  = /^\s*[-*•]\s+(.*)$/.exec(line);
      var number  = /^\s*(\d+)[.)]\s+(.*)$/.exec(line);

      if (heading) {
        para = null; endList();
        var h = el('p', 'math-heading'), strong = el('strong');
        lineNodes(heading[1], strong);
        h.appendChild(strong);
        target.appendChild(h);
      } else if (bullet || number) {
        para = null;
        var tag = bullet ? 'ul' : 'ol';
        if (!list || listTag !== tag) { list = el(tag); listTag = tag; target.appendChild(list); }
        var li = el('li');
        lineNodes(bullet ? bullet[1] : number[2], li);
        list.appendChild(li);
      } else {
        endList();
        if (!para) { para = el('p'); target.appendChild(para); }
        else para.appendChild(el('br'));
        lineNodes(line, para);
      }
    });
  }

  /** One line of text with maths, in place (no paragraphs): for answers and steps shown inside a line. */
  function inlineInto(target, str) {
    while (target.firstChild) target.removeChild(target.firstChild);
    lineNodes(String(str == null ? '' : str).replace(/\s*\r?\n\s*/g, ' '), target);
  }

  /**
   * Matrices and column vectors as a model often writes them: the row break "\\" arrives as a single "\" (lost to
   * JSON escaping), so "\begin{pmatrix} 0 \ -2 \end{pmatrix}" would show as one row. Inside a matrix a lone
   * backslash before a space is a row break; a trailing one is dropped.
   */
  function fixMatrices(latex) {
    return String(latex).replace(/\\begin\{([pbvBV]?matrix)\}([\s\S]*?)\\end\{\1\}/g, function (all, env, body) {
      var rows = body.replace(/(^|[^\\])\\(?=\s)/g, '$1\\\\').replace(/\\\\\s*$/, '');
      return '\\begin{' + env + '}' + rows + '\\end{' + env + '}';
    });
  }

  /**
   * Cambridge mark schemes list the elements of a "B2,1,0" mark in braces: "{Stretch} {factor 3} {in y-direction}".
   * In criteria text (outside maths) each brace group is shown as its own small label instead of bare braces.
   */
  function markElements(root) {
    if (!root || typeof document === 'undefined') return;
    var walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT, {
      acceptNode: function (n) {
        // Skip maths spans and labels inside the root (the root itself may carry the math-text class).
        var inside = n.parentNode && n.parentNode.closest ? n.parentNode.closest('.math-text, .katex, .ms-element') : null;
        return inside && inside !== root ? NodeFilter.FILTER_REJECT : NodeFilter.FILTER_ACCEPT;
      }
    });
    var nodes = [];
    while (walker.nextNode()) if (/\{[^{}$\\]+\}/.test(walker.currentNode.nodeValue)) nodes.push(walker.currentNode);
    nodes.forEach(function (node) {
      var frag = document.createDocumentFragment();
      var parts = node.nodeValue.split(/(\{[^{}$\\]+\})/);
      parts.forEach(function (p) {
        var m = /^\{([^{}$\\]+)\}$/.exec(p);
        if (m) {
          var s = el('span', 'ms-element');
          s.textContent = m[1].trim();
          s.title = window.t ? window.t('One element of the mark') : 'One element of the mark';
          frag.appendChild(s);
        } else if (p) frag.appendChild(document.createTextNode(p));
      });
      node.parentNode.replaceChild(frag, node);
    });
  }

  /** KaTeX for the spans convert() could not handle. A no-op when KaTeX is not loaded. */
  function typeset(root) {
    if (!root || !global.katex) return;
    root.querySelectorAll('.math-complex').forEach(function (node) {
      try {
        global.katex.render(fixMatrices(node.getAttribute('data-latex') || ''), node, {
          throwOnError: false, displayMode: node.getAttribute('data-display') === '1'
        });
      } catch (e) { /* keep the original source text */ }
    });
  }

  global.MathText = { toReadable: convert, inline: inline, renderInto: renderInto, inlineInto: inlineInto, typeset: typeset,
                      markElements: markElements, fixMatrices: fixMatrices };
})(typeof window !== 'undefined' ? window : globalThis);
