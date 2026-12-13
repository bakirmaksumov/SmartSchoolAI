// Cambridge Mathematics 9709 (A* Math) — one coursebook exercise for practice (Views/AMath/Exercise.cshtml).
//
// The page has the questions only. "Check" sends one part's answers to the server, which says which boxes are right
// (the keys never reach the page); "Show answer" brings the book's answer, also for "show that" parts. Nothing is saved.
(function () {
  'use strict';
  const root = document.getElementById('exercise');
  if (!root) return;
  const m = window.AMathMath, esc = m.esc;
  const tr = (s, ...a) => window.t ? window.t(s, ...a) : s.replace(/\{(\d+)\}/g, (_, i) => a[i]);
  const test = JSON.parse(document.getElementById('exercise-data').textContent);
  const config = JSON.parse(document.getElementById('exercise-config').textContent);
  const token = document.querySelector('#amath-token input[name="__RequestVerificationToken"]')?.value || '';

  // Book text: escaped, then typeset ($…$ by KaTeX); line breaks kept, outside the formulas only (a <br> inside a
  // table such as $\begin{array}…$ would split it and KaTeX would leave it as raw TeX).
  const text = s => esc(s || '').split(/(\$\$[\s\S]+?\$\$|(?<!\\)\$(?:\\\$|[^$])+?(?<!\\)\$)/)
    .map((part, i) => i % 2 ? part : part.replace(/\n/g, '<br>')).join('');

  function inputHtml(p, input) {
    const id = `in-${p.id}-${input.id}`;
    const label = input.label ? `<label class="am-in-label" for="${id}">${esc(input.label)}</label>` : '';
    if (input.kind === 'choice')
      return `<fieldset class="am-choice" data-input="${input.id}"><legend class="visually-hidden">${tr('Choose an answer')}</legend>${label}
        ${input.options.map((t, i) => `<label class="am-option"><input type="radio" name="${id}" value="${i}"> <span>${text(t)}</span></label>`).join('')}</fieldset>`;
    const wide = input.kind === 'equation' ? ' am-in-wide' : '';
    return `<span class="am-in${wide}">${label}<span class="am-in-row"><input type="text" id="${id}" data-input="${input.id}" maxlength="200"
      autocomplete="off" spellcheck="false" aria-label="${esc(input.label || tr('Answer'))}"><span class="am-mark" data-mark="${input.id}" aria-hidden="true"></span></span></span>`;
  }

  // A short part (a few words or a short formula, at most two plain boxes) takes one cell of a grid, so a list like
  // "a 20°  b 40°  c 25° …" fills the row instead of leaving most of the page empty.
  const plain = s => (s || '').replace(/\$[^$]*\$/g, m => m.slice(1, -1).replace(/\\[a-z]+|[{}\\^_ ]/gi, '')).replace(/\s+/g, ' ').trim();
  const compact = p => plain(p.prompt).length <= 60 && !/\n/.test(p.prompt || '') && p.inputs.length <= 2
    && p.inputs.every(i => i.kind !== 'choice' && i.kind !== 'equation');

  function partHtml(p) {
    const boxes = p.inputs.length > 0;
    return `<div class="am-part${compact(p) ? ' am-part-compact' : ''}" data-part="${p.id}">
      ${p.label || p.prompt ? `<p class="am-part-prompt">${p.label ? `<span class="am-part-label">${esc(p.label)}</span> ` : ''}${text(p.prompt)}</p>` : ''}
      ${boxes ? `<div class="am-inputs">${p.inputs.map(i => inputHtml(p, i)).join('')}</div>` : `<p class="am-in-hint text-muted">${tr('Write this one in your notebook, then compare with the book.')}</p>`}
      <div class="am-ex-actions">
        ${boxes ? `<button type="button" class="am-btn am-btn-primary am-btn-sm" data-check>${tr('Check')}</button>` : ''}
        <button type="button" class="am-btn am-btn-outline am-btn-sm" data-reveal>${tr('Show answer')}</button>
      </div>
      <div class="am-ex-result" data-result role="status" aria-live="polite"></div>
    </div>`;
  }

  root.innerHTML = test.questions.map(q => `<section class="study-question am-exit-q" data-question="${q.id}">
      <h3>${q.tag ? `<span class="am-chip am-chip-muted me-1" title="${tr(q.tag === 'PS' ? 'Problem solving' : q.tag === 'P' ? 'Proof' : 'Modelling')}">${esc(q.tag)}</span>` : ''}${q.number}. ${text(q.stem)}</h3>
      ${q.figures?.length ? `<div class="am-ex-figs">${q.figures.map(f => `<figure class="am-figure"><img src="${esc(f.src)}" alt="${esc(f.alt)}" loading="lazy"></figure>`).join('')}</div>` : ''}
      <div class="am-parts">${q.parts.map(partHtml).join('')}</div>
    </section>`).join('');
  m.tex(root);

  // Parts this student solved before (saved practice): a "Solved" chip on each.
  function markSolved(partId) {
    const el = root.querySelector(`[data-part="${partId}"]`);
    if (!el || el.querySelector('[data-solved-chip]')) return;
    const chip = document.createElement('span');
    chip.className = 'am-chip am-chip-good ms-2'; chip.dataset.solvedChip = ''; chip.textContent = '✓ ' + tr('Solved');
    (el.querySelector('.am-part-prompt') || el).prepend(chip);
  }
  (config.solved || []).forEach(markSolved);

  function answersOf(partEl) {
    const answers = {};
    partEl.querySelectorAll('input[type=text][data-input]').forEach(i => { answers[i.dataset.input] = i.value; });
    partEl.querySelectorAll('fieldset[data-input]').forEach(f => {
      const r = f.querySelector('input:checked'); answers[f.dataset.input] = r ? Number(r.value) : -1;
    });
    return answers;
  }

  async function send(partEl, reveal) {
    const out = partEl.querySelector('[data-result]');
    const answers = answersOf(partEl);
    if (!reveal && Object.values(answers).every(v => v === '' || v === -1)) {
      out.className = 'am-ex-result am-result am-info'; out.dataset.state = 'blank'; out.textContent = tr('Type your answer first.');
      return;
    }
    let data = null;
    try {
      const r = await fetch(config.checkUrl, { method: 'POST', credentials: 'same-origin',
        headers: { 'Content-Type': 'application/json', Accept: 'application/json', 'X-CSRF-TOKEN': token },
        body: JSON.stringify({ part: partEl.dataset.part, answers, reveal }) });
      if (r.ok) data = await r.json();
    } catch (e) { data = null; }
    if (!data) { out.className = 'am-ex-result am-result am-bad'; out.dataset.state = 'error'; out.textContent = tr('Could not check. Try again.'); return; }

    let html = '';
    if (!reveal) {
      partEl.querySelectorAll('[data-mark]').forEach(s => {
        const ok = data.results[s.dataset.mark];
        s.className = 'am-mark ' + (ok ? 'am-mark-good' : 'am-mark-bad');
        s.innerHTML = ok ? '<i class="bx bx-check"></i>' : '<i class="bx bx-x"></i>';
      });
      if (data.correct && typeof data.solved === 'number') {
        markSolved(partEl.dataset.part);
        const tab = document.querySelector(`[data-exercise-tab="${document.getElementById('amath-exercise').dataset.exercise}"]`);
        const count = tab?.querySelector('.am-ex-count');
        if (count) {
          count.dataset.solved = data.solved; count.textContent = ` · ${data.solved}/${data.total}`;
          tab.classList.toggle('am-ex-done', data.solved >= data.total); tab.classList.toggle('am-ex-started', data.solved < data.total);
        }
      }
      html = data.correct ? `<strong>${tr('Correct.')}</strong>` : `<strong>${tr('Not yet.')}</strong> ${tr('Look again at the boxes marked ✗, or open the answer.')}`;
    } else {
      html = `<strong>${tr('Book answer:')}</strong> ${data.answer ? text(data.answer) : `<em>${tr('not printed in the book')}</em>`}`
        + (data.note ? `<div class="small mt-1">${text(data.note)}</div>` : '');
    }
    out.className = 'am-ex-result am-result ' + (reveal ? 'am-info' : data.correct ? 'am-good' : 'am-bad');
    out.dataset.state = reveal ? 'answer' : data.correct ? 'correct' : 'incorrect';
    out.innerHTML = html;
    m.tex(out);
  }

  root.addEventListener('click', e => {
    const b = e.target.closest('[data-check], [data-reveal]');
    if (!b) return;
    send(b.closest('[data-part]'), b.hasAttribute('data-reveal'));
  });
  root.addEventListener('keydown', e => {
    if (e.key !== 'Enter' || !e.target.matches('input[type=text]')) return;
    e.preventDefault();
    send(e.target.closest('[data-part]'), false);
  });
  root.addEventListener('input', e => {
    const s = e.target.closest('.am-in')?.querySelector('[data-mark]');
    if (s) { s.className = 'am-mark'; s.innerHTML = ''; }
  });
})();
