// Teachers edit text with formulas without seeing LaTeX.
//
// MathEditor.attach(field) puts a visual editor in place of a <textarea>/<input> whose text holds maths as LaTeX in
// $…$ (question text, shared stem, answer key, marking criteria). The words are typed as usual; every formula is a
// typeset chip: click it (or press Enter on it) to change it in the formula window, or use "Insert equation" to add
// one at the caret. The field keeps the same text as before ("… $x^2 - 2x = 15$ …"), so nothing that reads or saves
// it changes: the editor writes the field's value on every change, and a value the page script sets is shown again.
//
// MathEditor.formula(latex, done) opens the formula window: a MathLive <math-field> (the same editor students answer
// in) with buttons for the usual symbols. done(latex) gets the new formula, '' when it was removed, nothing on Cancel.
(function () {
  'use strict';

  var tr = function (s) { return window.t ? window.t(s) : s; };
  var MATHLIVE = 'https://cdn.jsdelivr.net/npm/mathlive@0.111.4/mathlive.min.js';

  // ── Text ⇄ pieces ────────────────────────────────────────────────────────────────────────────────────────────────
  // The same rule as the pages that show the text (math-text.js): $…$ inline, $$…$$ and \[…\] displayed, \$ a dollar.
  function closeInline(t, from) {
    if (from >= t.length || /\s/.test(t[from])) return -1;
    for (var j = from; j < Math.min(t.length, from + 2000); j++) {
      var ch = t[j];
      if (ch === '\\') { j++; continue; }
      if (ch === '\n' && t[j + 1] === '\n') return -1;
      if (ch === '$') return (/\s/.test(t[j - 1]) && !/=\s*$/.test(t.slice(from, j))) || /\d/.test(t[j + 1] || '') ? -1 : j;
    }
    return -1;
  }
  function pieces(text) {
    var out = [], buf = '', i = 0, end;
    var flush = function () { if (buf) { out.push({ text: buf }); buf = ''; } };
    while (i < text.length) {
      var c = text[i], n = text[i + 1];
      if (c === '$' && n === '$' && (end = text.indexOf('$$', i + 2)) > i + 1) { flush(); out.push({ latex: text.slice(i + 2, end), display: true }); i = end + 2; continue; }
      if (c === '\\' && n === '[' && (end = text.indexOf('\\]', i + 2)) > 0) { flush(); out.push({ latex: text.slice(i + 2, end), display: true }); i = end + 2; continue; }
      if (c === '\\' && n === '(' && (end = text.indexOf('\\)', i + 2)) > 0) { flush(); out.push({ latex: text.slice(i + 2, end) }); i = end + 2; continue; }
      if (c === '$' && (end = closeInline(text, i + 1)) > i) { flush(); out.push({ latex: text.slice(i + 1, end) }); i = end + 1; continue; }
      buf += c; i++;
    }
    flush();
    return out;
  }

  // ── Chips ────────────────────────────────────────────────────────────────────────────────────────────────────────
  function paint(chip) {
    var latex = chip.getAttribute('data-latex') || '';
    chip.textContent = '';
    try {
      if (window.katex) {
        window.katex.render(window.MathText && MathText.fixMatrices ? MathText.fixMatrices(latex) : latex, chip,
          { throwOnError: false, displayMode: false });
        return;
      }
    } catch (e) { /* shown as readable text below */ }
    chip.textContent = window.MathText ? MathText.toReadable(latex).text : latex;
  }
  function chip(latex, display) {
    var c = document.createElement('span');
    c.className = 'mx-chip';
    c.contentEditable = 'false';
    c.tabIndex = 0;
    c.setAttribute('role', 'button');
    c.setAttribute('data-latex', latex);
    if (display) c.setAttribute('data-display', '1');
    c.title = tr('Click to edit');
    paint(c);
    return c;
  }
  function nodesOf(text) {
    var frag = document.createDocumentFragment();
    pieces(text).forEach(function (p) {
      frag.appendChild(p.latex != null ? chip(p.latex, p.display) : document.createTextNode(p.text));
    });
    return frag;
  }
  /** The editor's content as the field's text: words as typed, every chip as $latex$ ($$latex$$ when displayed). */
  function textOf(root) {
    var out = '';
    (function walk(node) {
      node.childNodes.forEach(function (n) {
        if (n.nodeType === 3) { out += n.nodeValue.replace(/ /g, ' '); return; }
        if (n.nodeType !== 1) return;
        if (n.classList.contains('mx-chip') || n.classList.contains('eq-chip')) {
          var l = n.getAttribute('data-latex') || '';
          if (l.trim()) out += n.getAttribute('data-display') === '1' ? '$$' + l + '$$' : '$' + l + '$';
          return;
        }
        if (n.tagName === 'BR') { out += '\n'; return; }
        var block = /^(DIV|P|LI)$/.test(n.tagName);
        if (block && out && !out.endsWith('\n')) out += '\n';
        walk(n);
      });
    })(root);
    return out.replace(/\n$/, '');
  }

  // ── The formula window ───────────────────────────────────────────────────────────────────────────────────────────
  var BUTTONS = [
    ['a⁄b', 'Fraction', '\\frac{#@}{#?}'], ['xⁿ', 'Power', '#@^{#?}'], ['xₙ', 'Subscript', '#@_{#?}'],
    ['√', 'Square root', '\\sqrt{#0}'], ['ⁿ√', 'nth root (custom index)', '\\sqrt[#?]{#0}'], ['|x|', 'Absolute value', '\\left|#0\\right|'],
    ['()', 'Brackets', '\\left(#0\\right)'], ['×', 'Multiply', '\\times'], ['÷', 'Divide', '\\div'], ['±', 'Plus or minus', '\\pm'],
    ['≤', 'Less or equal', '\\leqslant'], ['≥', 'Greater or equal', '\\geqslant'], ['≠', 'Not equal', '\\ne'], ['≈', 'Approximately equal', '\\approx'],
    ['π', 'Pi', '\\pi'], ['θ', 'Theta', '\\theta'], ['°', 'Degree', '^{\\circ}'], ['∞', 'Infinity', '\\infty'], ['Δ', 'Delta', '\\Delta'],
    ['∠', 'Angle', '\\angle'], ['∫', 'Integral', '\\int_{#?}^{#?}'], ['Σ', 'Sum', '\\sum_{#?}^{#?}'],
    ['sin', 'sin', '\\sin'], ['cos', 'cos', '\\cos'], ['tan', 'tan', '\\tan'], ['ln', 'ln', '\\ln'], ['log', 'log', '\\log'],
    ['abc', 'Words in a formula', '\\text{#0}']
  ];
  var modal, field, done, loading;

  function loadMathLive() {
    if (window.customElements && customElements.get('math-field')) return Promise.resolve();
    if (!loading) loading = new Promise(function (ok, fail) {
      var s = document.createElement('script');
      s.src = MATHLIVE; s.integrity = 'sha384-hj519vrYDxB1rjur97NMghN5V5lnd9OiU+oQfErACNlTzHfjseG1isF/qtuWQ8fs'; s.crossOrigin = 'anonymous'; s.onload = function () { customElements.whenDefined('math-field').then(ok); }; s.onerror = fail;
      document.head.appendChild(s);
    });
    return loading;
  }
  function build() {
    modal = document.createElement('div');
    modal.className = 'modal fade mx-modal';
    modal.tabIndex = -1;
    modal.setAttribute('aria-labelledby', 'mxTitle');
    modal.innerHTML =
      '<div class="modal-dialog modal-lg modal-dialog-centered"><div class="modal-content">' +
      '<div class="modal-header py-3"><h6 class="modal-title fw-semibold" id="mxTitle"></h6>' +
      '<button type="button" class="btn-close" data-bs-dismiss="modal"></button></div>' +
      '<div class="modal-body"><p class="small text-muted mb-2" data-help></p>' +
      '<div class="mx-buttons d-flex flex-wrap gap-1 mb-2"></div>' +
      '<div class="mx-field-host"></div><div class="small text-danger mt-2" data-error hidden></div></div>' +
      '<div class="modal-footer py-2"><button type="button" class="btn btn-outline-danger btn-sm me-auto" data-remove></button>' +
      '<button type="button" class="btn btn-outline-secondary btn-sm" data-bs-dismiss="modal" data-cancel></button>' +
      '<button type="button" class="btn btn-primary btn-sm" data-save></button></div></div></div>';
    modal.querySelector('#mxTitle').textContent = tr('Insert equation');
    modal.querySelector('[data-help]').textContent = tr('Type the formula with the keyboard or the buttons; Tab moves to the next box.');
    modal.querySelector('[data-remove]').textContent = tr('Remove');
    modal.querySelector('[data-cancel]').textContent = tr('Cancel');
    modal.querySelector('[data-save]').textContent = tr('Save');
    var bar = modal.querySelector('.mx-buttons');
    BUTTONS.forEach(function (b) {
      var btn = document.createElement('button');
      btn.type = 'button'; btn.className = 'btn btn-sm btn-outline-secondary'; btn.textContent = b[0];
      btn.title = tr(b[1]); btn.setAttribute('aria-label', tr(b[1]));
      btn.addEventListener('mousedown', function (e) { e.preventDefault(); });   // the formula keeps its caret
      btn.addEventListener('click', function () {
        if (!field) return;
        field.insert(b[2], { focus: true, selectionMode: 'placeholder', format: 'latex' });
      });
      bar.appendChild(btn);
    });
    modal.querySelector('[data-save]').addEventListener('click', function () { finish(field ? field.getValue('latex') : null); });
    modal.querySelector('[data-remove]').addEventListener('click', function () { finish(''); });
    modal.addEventListener('shown.bs.modal', function () { if (field) field.focus(); });
    modal.addEventListener('hidden.bs.modal', function () { done = null; });
    document.body.appendChild(modal);
  }
  function finish(latex) {
    var cb = done; done = null;
    window.bootstrap.Modal.getOrCreateInstance(modal).hide();
    if (cb && latex != null) cb(latex.trim());
  }
  function formula(latex, cb) {
    if (!modal) build();
    done = cb;
    var host = modal.querySelector('.mx-field-host'), error = modal.querySelector('[data-error]');
    modal.querySelector('#mxTitle').textContent = latex ? tr('Edit equation') : tr('Insert equation');
    modal.querySelector('[data-remove]').hidden = !latex;
    error.hidden = true;
    host.textContent = '…';
    window.bootstrap.Modal.getOrCreateInstance(modal, { focus: false }).show();   // MathLive's keyboard sits outside the window
    loadMathLive().then(function () {
      host.textContent = '';
      field = document.createElement('math-field');
      field.className = 'mx-math-field form-control';
      field.setAttribute('aria-label', tr('Formula'));
      host.appendChild(field);
      field.value = latex || '';
      field.addEventListener('keydown', function (e) {
        if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); finish(field.getValue('latex')); }
      });
      if (modal.classList.contains('show')) field.focus();
    }, function () {
      host.textContent = '';
      error.hidden = false;
      error.textContent = tr('The formula editor could not load. Check the connection and try again.');
    });
  }

  // ── The editor in place of a field ───────────────────────────────────────────────────────────────────────────────
  function caretRange(editor) {
    var sel = window.getSelection();
    if (sel.rangeCount && editor.contains(sel.getRangeAt(0).commonAncestorContainer)) return sel.getRangeAt(0).cloneRange();
    var r = document.createRange(); r.selectNodeContents(editor); r.collapse(false); return r;
  }
  function insertAt(range, node) {
    var last = node.nodeType === 11 ? node.lastChild : node;
    range.deleteContents();
    range.insertNode(node);
    if (last) {
      var r = document.createRange(); r.setStartAfter(last); r.collapse(true);
      var sel = window.getSelection(); sel.removeAllRanges(); sel.addRange(r);
    }
  }

  function attach(input) {
    if (!input || input.mxEditor) return input && input.mxEditor;
    var proto = Object.getPrototypeOf(input), desc = Object.getOwnPropertyDescriptor(proto, 'value');
    var multiline = input.tagName === 'TEXTAREA';
    var wrap = document.createElement('div');
    wrap.className = 'mx-wrap';
    var tools = document.createElement('div');
    tools.className = 'mx-tools';
    var add = document.createElement('button');
    add.type = 'button'; add.className = 'btn btn-sm btn-outline-primary';
    add.innerHTML = '<span aria-hidden="true">∑ </span>';
    add.appendChild(document.createTextNode(tr('Insert equation')));
    tools.appendChild(add);
    var editor = document.createElement('div');
    editor.className = 'mx-editor form-control' + (multiline ? '' : ' mx-single');
    editor.contentEditable = 'true';
    editor.setAttribute('role', 'textbox');
    if (multiline) editor.setAttribute('aria-multiline', 'true');
    var label = input.id && document.querySelector('label[for="' + input.id + '"]');
    if (label) { label.id = label.id || input.id + 'Label'; editor.setAttribute('aria-labelledby', label.id); label.htmlFor = ''; label.addEventListener('click', function () { editor.focus(); }); }
    if (input.placeholder) editor.setAttribute('data-placeholder', input.placeholder);
    if (multiline) editor.style.minHeight = (Math.max(2, input.rows || 2) * 1.6 + 1) + 'em';
    wrap.appendChild(tools); wrap.appendChild(editor);
    input.parentNode.insertBefore(wrap, input);
    input.classList.add('d-none');
    input.setAttribute('data-math-editor-on', '');
    var required = input.required; input.required = false;

    // The text shown before is now shown by the editor itself.
    if (input.id) document.querySelectorAll('[data-preview-of="#' + input.id + '"]').forEach(function (p) { p.remove(); });

    var show = function (text) { editor.textContent = ''; editor.appendChild(nodesOf(text || '')); empty(); };
    var empty = function () { editor.classList.toggle('mx-empty', !editor.textContent.trim() && !editor.querySelector('.mx-chip')); };
    var sync = function () {
      desc.set.call(input, textOf(editor));
      empty();
      input.dispatchEvent(new Event('input', { bubbles: true }));
    };
    // A value the page sets (loading a question into the drawer) is shown in the editor.
    Object.defineProperty(input, 'value', {
      configurable: true,
      get: function () { return desc.get.call(input); },
      set: function (v) { desc.set.call(input, v); show(String(v ?? '')); }
    });
    show(desc.get.call(input));

    var edit = function (c) {
      formula(c.getAttribute('data-latex'), function (latex) {
        if (!latex) c.remove(); else { c.setAttribute('data-latex', latex); paint(c); }
        sync(); editor.focus();
      });
    };
    var saved;
    add.addEventListener('mousedown', function () { saved = caretRange(editor); });
    add.addEventListener('click', function () {
      var at = saved || caretRange(editor); saved = null;
      formula('', function (latex) {
        if (!latex) return;
        editor.focus();
        insertAt(at, chip(latex));
        sync();
      });
    });
    editor.addEventListener('click', function (e) { var c = e.target.closest('.mx-chip'); if (c) edit(c); });
    editor.addEventListener('keydown', function (e) {
      var c = e.target.closest && e.target.closest('.mx-chip');
      if (c && (e.key === 'Enter' || e.key === ' ')) { e.preventDefault(); edit(c); return; }
      if (e.key === 'Enter') {
        e.preventDefault();
        if (!multiline) { if (input.form) input.form.requestSubmit ? input.form.requestSubmit() : input.form.submit(); return; }
        insertAt(caretRange(editor), document.createTextNode('\n'));
        sync();
      }
    });
    editor.addEventListener('input', sync);
    // Pasted text keeps no formatting; formulas in it ($…$) become chips.
    editor.addEventListener('paste', function (e) {
      e.preventDefault();
      var text = (e.clipboardData || window.clipboardData).getData('text/plain');
      if (!multiline) text = text.replace(/\s*\n\s*/g, ' ');
      insertAt(caretRange(editor), nodesOf(text));
      sync();
    });
    editor.addEventListener('drop', function (e) { e.preventDefault(); });
    if (input.form) input.form.addEventListener('submit', function (e) {
      desc.set.call(input, textOf(editor));
      if (required && !desc.get.call(input).trim()) {
        e.preventDefault(); e.stopImmediatePropagation();
        editor.classList.add('is-invalid'); editor.focus();
      }
    }, true);
    editor.addEventListener('input', function () { editor.classList.remove('is-invalid'); });
    input.mxEditor = { editor: editor, refresh: function () { show(desc.get.call(input)); } };
    return input.mxEditor;
  }

  // The rich question editor of the content library keeps its own chips (span.eq-chip, onclick editEquation).
  function eqChip(latex) {
    var c = document.createElement('span');
    c.className = 'eq-chip'; c.contentEditable = 'false';
    c.setAttribute('data-latex', latex); c.setAttribute('onclick', 'editEquation(this)'); c.title = tr('Click to edit');
    paint(c);
    return c;
  }
  function eqChipHtml(latex) { return eqChip(latex).outerHTML; }
  function eqNodes(text) {
    var frag = document.createDocumentFragment();
    pieces(text || '').forEach(function (p) { frag.appendChild(p.latex != null ? eqChip(p.latex) : document.createTextNode(p.text)); });
    return frag;
  }

  function init() { document.querySelectorAll('[data-math-editor]').forEach(attach); }
  window.MathEditor = { attach: attach, formula: formula, pieces: pieces, textOf: textOf, nodesOf: nodesOf, paint: paint,
                       eqChipHtml: eqChipHtml, eqNodes: eqNodes };
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', init); else init();
  // KaTeX may arrive after this script: typeset the chips again once it is there.
  window.addEventListener('load', function () { document.querySelectorAll('.mx-chip, .eq-chip[data-latex]').forEach(paint); });
})();
