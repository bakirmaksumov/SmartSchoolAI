// Cambridge Mathematics 9709 (A* Math) — a chapter's exit test, shared by every chapter.
//
// The page has the questions only (no keys). The student's answers — typed, chosen, written, drawn — are saved on the
// server as a draft while they work ("Saving…", "Saved", "Couldn't save · Retry") and come back after a reload. Handing
// in marks what can be marked at once; a drawing or an explanation waits for the teacher ("Submitted · Needs review").
// The marks, right answers and solutions appear once nothing waits. In preview (teachers) every box and the drawing
// tool work and "Check answers" marks them (with the solutions) on the server, but nothing is saved or handed in.
(function () {
  'use strict';
  const M = () => window.AMathMath;
  const tr = (s, ...a) => window.t ? window.t(s, ...a) : s.replace(/\{(\d+)\}/g, (_, i) => a[i]);
  const isEnglish = (document.documentElement.lang || 'en') === 'en';

  function mount(root, o) {
    const m = M(), esc = m.esc, state = o.state, test = state.test;
    let answers = JSON.parse(JSON.stringify(state.draft || {}));
    let attempts = state.attempts || [];
    let timer = 0, saving = false, dirty = false, checked = null;
    const parts = test.questions.flatMap(q => q.parts.map(p => ({ q, p })));

    function src() {
      const s = test.source || {};
      if (s.exercise && s.reproduction === 'book') return tr('{0} from {1}{2}, with the book’s answers.', esc(s.exercise), esc(s.bookTitle || tr('the coursebook')), s.printed ? tr(', pp. {0}', s.printed.join('–')) : '');
      return s.exercise ? tr('Equivalent questions to {0} ({1}{2}): the same skills with new numbers, and a full solution for each.', esc(s.exercise), esc(s.bookTitle || ''), s.printed ? tr(', pp. {0}', s.printed.join('–')) : '') : '';
    }
    function value(p, input) { return answers[p.id]?.[input.id]; }

    function inputHtml(p, input) {
      const name = `${p.id}-${input.id}`, v = value(p, input);
      const label = input.label ? `<span class="am-in-label">${input.label}</span>` : '';
      switch (input.kind) {
        case 'choice':
          return `<fieldset class="am-choice" data-input="${p.id}:${input.id}"><legend class="visually-hidden">${esc(input.aria || tr('Choose an answer'))}</legend>${label}
            ${input.options.map((t, i) => `<label class="am-option"><input type="radio" name="${name}" value="${i}" ${v === i ? 'checked' : ''}> <span>${t}</span></label>`).join('')}</fieldset>`;
        case 'text':
          return `<label class="am-in am-in-text">${label}<textarea data-input="${p.id}:${input.id}" maxlength="4000" rows="3" placeholder="${esc(input.placeholder || tr('Write your explanation…'))}">${esc(v || '')}</textarea></label>`;
        case 'drawing':
          return `<div class="am-in am-in-drawing">${label}<div class="am-draw" data-draw="${p.id}:${input.id}"></div>
            <p class="am-draw-note">${tr('Marked by your teacher after you hand in.')}</p></div>`;
        default:
          return `<label class="am-in">${label}<span class="am-in-row">${input.prefix ? `<span class="am-affix">${input.prefix}</span>` : ''}<input type="text" data-input="${p.id}:${input.id}" value="${esc(v || '')}" maxlength="200" autocomplete="off" spellcheck="false" inputmode="text" placeholder="${esc(input.placeholder || '')}">${input.suffix ? `<span class="am-affix">${input.suffix}</span>` : ''}</span>${input.hint ? `<small class="am-in-hint">${input.hint}</small>` : ''}</label>`;
      }
    }

    function resultFor(attempt, p) {
      const r = attempt?.results?.[p.id];
      if (!r) return '';
      const label = tr({ correct: 'Correct', incorrect: 'Not correct', blank: 'Not answered', reviewed: 'Marked by your teacher', review: 'Marked by the teacher' }[r.status] || r.status);
      const tone = r.status === 'correct' ? 'good' : r.status === 'reviewed' || r.status === 'review' ? 'info' : 'bad';
      const k = attempt.keys?.[p.id];
      return `<div class="am-result am-${tone}" data-result="${r.status}"><strong>${label}</strong> · ${isEnglish ? `${r.marks} / ${r.max} mark${r.max == 1 ? '' : 's'}` : tr('{0} / {1} marks', r.marks, r.max)}
        ${k?.solution ? `<details class="am-solution"><summary>${tr('Solution')}</summary><div>${k.solution}</div></details>` : ''}</div>`;
    }

    const latestVisible = () => [...attempts].reverse().find(a => !a.needsReview && a.results);

    function render() {
      const last = attempts[attempts.length - 1], shown = o.preview ? checked : latestVisible();
      root.innerHTML = `
        <header><p class="kicker">${esc(o.kicker || tr('Chapter exit test'))}</p><h1 id="title" tabindex="-1">${esc(test.title)}</h1>
          <p class="brief">${test.intro || tr('Answer every part, then hand in. Typed answers are marked at once; drawings and explanations are marked by your teacher.')}</p>
          <p class="minor-note">${src()}</p></header>
        ${o.preview ? `<div class="am-note am-note-info" data-exit-preview>${tr('Preview: you can try every question and the drawing tool, then check your answers. Nothing is saved or handed in.')}</div>${checked ? `<p class="am-note am-note-info" id="exit-checked" tabindex="-1">${tr('Checked: {0} for the typed answers. Drawings and explanations are marked by the teacher. Solutions are under each part.', `<strong>${checked.score} / ${checked.max}</strong>`)}</p>` : ''}` : ''}
        ${attempts.length ? `<section class="reading-card am-attempts" id="exit-attempts"><h2>${tr('Your attempts')}</h2><ul>${attempts.map(a =>
          `<li data-attempt="${a.number}" data-status="${esc(a.status)}">${tr('Attempt {0}', a.number)}${a.version !== test.version ? ` (${tr('version {0}', a.version)})` : ''} · ${a.submittedAt ? new Date(a.submittedAt).toLocaleString(document.documentElement.lang || undefined) : ''} · <strong>${esc(tr(a.status))}</strong>${a.score !== undefined ? ` · ${a.score} / ${a.max}` : ''}</li>`).join('')}</ul>
          ${last?.needsReview ? `<p class="am-note am-note-warn" id="exit-waiting">${tr('Submitted · Needs review. Your teacher will mark the drawings and explanations; your result appears here then.')}</p>` : ''}
          ${shown ? `<p class="minor-note">${tr('The marks and solutions below are for attempt {0}. A new attempt starts from your current answers.', shown.number)}</p>` : ''}</section>` : ''}
        <form id="exit-form" novalidate>
          ${test.questions.map(q => `<section class="study-question am-exit-q" data-question="${q.id}">
            <h3>${q.number}. ${q.stem || ''}</h3>
            ${q.table ? m.table(q.table) : ''}
            ${q.figure ? `<figure class="am-figure">${m.plot(q.figure)}${q.figure.caption ? `<figcaption>${q.figure.caption}</figcaption>` : ''}</figure>` : ''}
            ${q.parts.map(p => `<div class="am-part" data-part="${p.id}">
              <p class="am-part-prompt">${p.label ? `<span class="am-part-label">${esc(p.label)}</span> ` : ''}${p.prompt || ''} <span class="am-marks">[${p.marks}]</span></p>
              ${p.table ? m.table(p.table) : ''}${p.figure ? `<figure class="am-figure">${m.plot(p.figure)}</figure>` : ''}
              <div class="am-inputs">${p.inputs.map(i => inputHtml(p, i)).join('')}</div>
              ${shown && shown.version === test.version ? resultFor(shown, p) : ''}
            </div>`).join('')}
            ${q.citation ? `<p class="am-citation">${esc(q.citation)}</p>` : ''}
          </section>`).join('')}
          <div class="am-exit-bar">
            <span class="am-save" id="exit-save" role="status" aria-live="polite"></span>
            <button type="submit" class="primary" id="exit-submit" ${o.preview && !o.urls?.check ? 'disabled' : ''}>${o.preview ? tr('Check answers') : tr('Hand in the exit test')}</button>
          </div>
        </form>`;
      m.tex(root);
      root.querySelectorAll('[data-draw]').forEach(host => {
        const [pid, iid] = host.dataset.draw.split(':');
        const { p } = parts.find(x => x.p.id === pid), input = p.inputs.find(i => i.id === iid);
        window.AMathGraphEditor.mount(host, {
          spec: input.drawing || {}, value: answers[pid]?.[iid], tools: input.drawing?.tools, label: p.label ? tr('part {0}', p.label) : tr('your drawing'),
          onChange: v => { set(pid, iid, v); }
        });
      });
      status(o.preview ? 'preview' : 'idle');
    }

    function set(pid, iid, v) {
      (answers[pid] ||= {})[iid] = v;
      if (o.preview) return;
      // Not saved yet: say so at once ("Saved" only after the server confirms the latest change).
      dirty = true; status('saving'); clearTimeout(timer); timer = setTimeout(save, 1500);
    }
    // Leaving the page with a change not saved yet: send it now.
    const leave = () => {
      if (!dirty || saving || o.preview) return;
      clearTimeout(timer);
      fetch(o.urls.draft, { method: 'POST', credentials: 'same-origin', keepalive: true,
        headers: { 'Content-Type': 'application/json', Accept: 'application/json', 'X-CSRF-TOKEN': o.token }, body: JSON.stringify({ userId: o.userId, answers }) });
      dirty = false;
    };
    window.addEventListener('pagehide', leave);
    document.addEventListener('visibilitychange', () => { if (document.visibilityState === 'hidden') leave(); });
    root.addEventListener('input', e => {
      const t = e.target.closest('[data-input]'); if (!t || t.type === 'radio') return;
      const [pid, iid] = t.dataset.input.split(':'); set(pid, iid, t.value);
    });
    root.addEventListener('change', e => {
      const r = e.target; if (r.type !== 'radio') return;
      const [pid, iid] = r.closest('[data-input]').dataset.input.split(':'); set(pid, iid, Number(r.value));
      if (!o.preview) { clearTimeout(timer); save(); }
    });

    function status(s) {
      const el = root.querySelector('#exit-save'); if (!el) return;
      el.dataset.state = s;
      el.innerHTML = { preview: '<i class="bx bx-show"></i>' + tr('Preview · nothing is saved'), idle: '', saving: tr('Saving…'),
        saved: '<i class="bx bxs-check-circle"></i>' + tr('Saved'), error: tr('Couldn’t save') + ' · <button type="button" id="exit-retry">' + tr('Retry') + '</button>' }[s] ?? '';
      root.querySelector('#exit-retry')?.addEventListener('click', save);
    }
    async function post(url, body) {
      return fetch(url, { method: 'POST', credentials: 'same-origin',
        headers: { 'Content-Type': 'application/json', Accept: 'application/json', 'X-CSRF-TOKEN': o.token }, body: JSON.stringify(body) });
    }
    async function save() {
      if (o.preview) return;
      if (saving) { dirty = true; return; }
      saving = true; dirty = false; status('saving');
      let ok = false;
      try { ok = (await post(o.urls.draft, { userId: o.userId, answers })).ok; } catch (e) { ok = false; }
      saving = false;
      if (dirty) return save();
      status(ok ? 'saved' : 'error');
      if (!ok) dirty = true;
    }
    window.addEventListener('online', () => { if (dirty) save(); });

    root.addEventListener('submit', async e => {
      if (e.target.id !== 'exit-form') return;
      e.preventDefault();
      if (o.preview) {
        if (!o.urls?.check) return;
        const button = root.querySelector('#exit-submit'); button.disabled = true; button.textContent = tr('Checking…');
        let r = null;
        try { r = await post(o.urls.check, { userId: o.userId, answers }); } catch (err) { r = null; }
        if (!r || !r.ok) { button.disabled = false; button.textContent = tr('Check answers'); return; }
        checked = (await r.json()).attempt;
        render();
        root.querySelector('#exit-checked')?.focus();
        return;
      }
      const blank = parts.filter(({ p }) => p.inputs.every(i => { const v = answers[p.id]?.[i.id]; return v === undefined || v === '' || (v && v.objects && !v.objects.length); })).length;
      if (blank && !window.confirm(isEnglish ? `${blank} part${blank === 1 ? ' is' : 's are'} not answered. Hand in anyway?` : tr('Parts not answered: {0}. Hand in anyway?', blank))) return;
      const button = root.querySelector('#exit-submit'); button.disabled = true; button.textContent = tr('Handing in…');
      clearTimeout(timer);
      let r = null;
      try { r = await post(o.urls.submit, { userId: o.userId, answers }); } catch (err) { r = null; }
      if (!r || !r.ok) { button.disabled = false; button.textContent = tr('Hand in the exit test'); status('error'); return; }
      const data = await r.json();
      attempts = attempts.filter(a => a.id !== data.attempt.id).concat([data.attempt]);
      render();
      root.querySelector('#exit-attempts')?.scrollIntoView({ block: 'start' });
      o.onSubmitted && o.onSubmitted(data.attempt);
    });

    render();
    return { get answers() { return answers; } };
  }

  window.AMathExitTest = { mount };
})();
