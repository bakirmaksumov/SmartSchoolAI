// A* Math · Quadratics — the chapter page: slides and their addresses, the contents, the investigations, and saving.
// Ported from the client's published chapter (its third script) with the same slide order, addresses (#s-N for a slide,
// #case-<id> for an investigation), checks and keyboard use. Changed for SmartSchoolAI:
//   * progress is the student's, on the server (progress.js), never in this browser's storage;
//   * the slide to open: a valid address first (#s-51, #case-garden), otherwise the saved slide, otherwise the first;
//     an address that is not a slide of this chapter opens the saved slide and is corrected in the address bar;
//   * the contents are a list (desktop) or a panel (phone) instead of a drop-down; Back / Forward move between slides;
//   * "Slide N of 51" is the position; completion counts the activities actually completed, not the slide reached.
(() => {
  'use strict';
  const $ = id => document.getElementById(id);
  const tr = (s, ...a) => window.t ? window.t(s, ...a) : s.replace(/\{(\d+)\}/g, (_, i) => a[i]);
  const config = JSON.parse($('amath-config').textContent);
  const cases = JSON.parse($('case-data').textContent);
  const slides = config.slides;                          // from the server: the same order as Study.outline()
  const escape = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));

  // ── The lesson state (one object, saved as a whole) ──────────────────────────────────────────────────────────
  const state = (config.progress && typeof config.progress.state === 'object' && config.progress.state) || {};
  if (!state.labs || typeof state.labs !== 'object' || Array.isArray(state.labs)) state.labs = {};
  function normalise(item) {
    const old = state.labs[item.id] || {};
    const size = (item.multi || item.order || item.options || []).length;
    const picks = Array.isArray(old.picks) ? [...new Set(old.picks.filter(i => Number.isInteger(i) && i >= 0 && i < size))] : [];
    const status = ['right', 'wrong', 'empty'].includes(old.status) ? old.status : '';
    return { model: FieldLab.restore(item.id, old.model || {}), experiment: old.experiment === true, reason: old.reason === true,
      picks, answer: typeof old.answer === 'string' ? old.answer.slice(0, 24) : '', status, notice: typeof old.notice === 'string' ? old.notice.slice(0, 300) : '',
      noticeGood: old.noticeGood === true, hint: old.hint === true, method: old.method === true };
  }
  cases.forEach(c => { state.labs[c.id] = normalise(c); });
  const records = state.labs;

  let index = 0, animation = 0, animating = false;
  const slide = () => slides[index];
  const item = () => cases[slide().unit ?? 0], rec = () => records[item().id];
  const complete = c => records[c.id].experiment && records[c.id].reason;
  const total = () => cases.filter(complete).length;

  // ── Saving ───────────────────────────────────────────────────────────────────────────────────────────────────
  const statusBox = $('save-status');
  const store = AMathProgress({
    url: config.saveUrl, userId: config.userId, readOnly: config.preview,
    token: document.querySelector('#amath-token input[name="__RequestVerificationToken"]')?.value || '',
    snapshot: () => ({ slide: slide().key, state }),
    onStatus: showStatus
  });
  function showStatus(s) {
    if (!statusBox) return;
    statusBox.dataset.state = s;
    statusBox.innerHTML = {
      preview: '<i class="bx bx-show" aria-hidden="true"></i>' + tr('Preview · progress is not saved'),
      idle: '',
      saving: '<span class="spinner-border spinner-border-sm" aria-hidden="true"></span>' + tr('Saving…'),
      saved: '<i class="bx bxs-check-circle" aria-hidden="true"></i>' + tr('Saved'),
      error: '<i class="bx bx-error-circle" aria-hidden="true"></i>' + tr('Couldn’t save') + ' · <button type="button" id="save-retry">' + tr('Retry') + '</button>',
      conflict: '<i class="bx bx-error-circle" aria-hidden="true"></i>' + tr('Signed in as another student') + ' · <a href="">' + tr('Reload') + '</a>'
    }[s] ?? '';
    $('save-retry')?.addEventListener('click', () => store.retry());
  }
  const persist = (kind = 'soft') => { store.changed(kind); progressLine(); };
  Study.use(state, kind => { persist(kind); markDone(); });

  // ── What is complete (the same rules as the server) ──────────────────────────────────────────────────────────
  const activities = config.activities;
  function completedSet() {
    const done = new Set(config.progress.completed || []);
    for (const [id, a] of Object.entries(state.answers || {})) if (a && a.status === 'ok') done.add('q:' + id);
    for (const c of cases) if (complete(c)) done.add('lab:' + c.id);
    return done;
  }
  // A slide is done when every activity on it is.
  function slideActivities(s) {
    const u = s.unit;
    if (s.kind === 'warmup') return config.questions.filter(q => q.startsWith('warm-')).map(q => 'q:' + q);
    if (s.kind === 'practice') return config.questions.filter(q => q.startsWith('p-' + u + '-')).map(q => 'q:' + q);
    if (s.kind === 'error') return ['q:e-' + u];
    if (s.kind === 'quiz') return ['exit'];
    if (s.kind === 'lab') return ['lab:' + cases[u].id];
    return [];
  }
  function progressLine() {
    const done = completedSet();
    const n = activities.filter(a => done.has(a)).length;
    $('done-count').textContent = tr('{0} of {1} activities completed', n, activities.length);
  }
  function markDone() {
    const done = completedSet();
    document.querySelectorAll('[data-slide-link]').forEach(a => {
      const list = slideActivities(slides[Number(a.dataset.slideLink)]);
      a.dataset.done = String(list.length > 0 && list.every(k => done.has(k)));
    });
  }

  // ── Addresses ────────────────────────────────────────────────────────────────────────────────────────────────
  const hashOf = n => '#' + slides[n].hash;
  /** The slide a fragment names, or -1 when it names none. */
  function fromHash(hash) {
    if (hash.startsWith('#case-')) { const n = slides.findIndex(s => '#' + s.hash === hash); if (n >= 0) return n; }
    const numbered = /^#s-(\d+)$/.exec(hash);
    if (numbered) { const n = Number(numbered[1]) - 1; if (n >= 0 && n < slides.length) return n; }
    return -1;
  }
  function saved() {
    const n = slides.findIndex(s => s.key === config.progress.lastSlide);
    return n >= 0 ? n : 0;
  }

  // ── Contents ─────────────────────────────────────────────────────────────────────────────────────────────────
  function contents() {
    const link = (s, text) => `<a href="#${s.hash}" data-slide-link="${s.number - 1}">${escape(text)}</a>`;
    let html = '<ul class="am-toc">', open = null;
    const inTopic = s => Number.isInteger(s.unit) && s.unit < cases.length - 1;   // the nine topics; not the final investigation
    slides.forEach(s => {
      if (inTopic(s)) {
        if (open !== s.unit) {
          if (open !== null) html += '</ul></details></li>';
          open = s.unit;
          html += `<li><details data-unit="${s.unit}"><summary>${escape(s.group)}</summary><ul>`;
        }
        html += `<li>${link(s, s.label.split(' / ').pop())}</li>`;
        return;
      }
      if (open !== null) { html += '</ul></details></li>'; open = null; }
      html += `<li>${link(s, s.group)}</li>`;
    });
    if (open !== null) html += '</ul></details></li>';
    return html + '</ul>';
  }
  document.querySelectorAll('[data-contents]').forEach(el => { el.innerHTML = contents(); });

  function nav() {
    $('position').textContent = tr('Slide {0} of {1}', index + 1, slides.length);
    const meter = $('position-meter');
    meter.style.width = ((index + 1) / slides.length * 100) + '%';
    meter.parentElement.setAttribute('aria-valuenow', String(index + 1));
    document.querySelectorAll('[data-slide-link]').forEach(a => {
      const here = Number(a.dataset.slideLink) === index;
      if (here) a.setAttribute('aria-current', 'page'); else a.removeAttribute('aria-current');
    });
    document.querySelectorAll('[data-contents] details').forEach(d => { if (Number(d.dataset.unit) === slide().unit) d.open = true; });
    $('previous').disabled = index === 0;
    $('next').innerHTML = index === slides.length - 1 ? tr('Chapter overview') + ' <i class="bx bx-chevron-right" aria-hidden="true"></i>' : tr('Next slide') + ' <i class="bx bx-chevron-right" aria-hidden="true"></i>';
    progressLine(); markDone();
  }

  // ── Investigations (unchanged behaviour) ─────────────────────────────────────────────────────────────────────
  function plot() {
    const view = FieldLab.models[item().id](rec().model);
    $('picture').innerHTML = view.image;
    const graph = $('picture-graph');
    graph.hidden = !view.graph;
    graph.innerHTML = view.graph || '';
    $('readings').innerHTML = view.stats.map(([name, val]) => `<div><span class="stat-name">${name}</span><strong>${val}</strong></div>`).join('');
  }
  function message(id, text, good = false) {
    const element = $(id);
    element.hidden = !text;
    element.classList.toggle('good', good);
    element.textContent = text;
  }
  function updateBench() {
    const c = item(), r = rec(), d = r.model;
    plot();
    for (const range of document.querySelectorAll('input[data-param]')) {
      const k = range.dataset.param;
      const scale = k === 'time' ? 10 : 1;
      const unit = { time: ' s', w: ' m', p: c.id === 'mosaic' ? ' units' : ' GBP', left: ' m', right: ' m', x: c.id === 'fountain' ? ' m' : '' }[k] || '';
      const reading = String(d[k] / scale).replace('-', '−') + unit;
      range.value = String(d[k]);
      range.setAttribute('aria-valuetext', reading);
      range.previousElementSibling.textContent = reading;
    }
    document.querySelectorAll('[data-set]').forEach(b => b.setAttribute('aria-pressed', String(d[b.dataset.set] === Number(b.dataset.value))));
    let found = [];
    if (c.id === 'tracks') found = d.found.map(v => tr('Pin ({0}, {1})', v, v * v));
    if (c.id === 'speed') found = d.found.map(v => tr('Stored u = {0}', v));
    if (c.id === 'sensor') found = d.found.map(v => tr('Scanned {0} m', [0, 1, 5][v]));
    $('found').innerHTML = found.map(value => `<span class="found">${value}</span>`).join('');
    message('model-feedback', r.notice, r.noticeGood);
    $('model-earned').textContent = r.experiment ? tr('Experiment complete') : tr('Experiment');
    $('reasonbox').hidden = !r.experiment;
    $('to-reason').hidden = !r.experiment;
  }
  function explainStatus() {
    const c = item(), r = rec();
    if (!r.status) return '';
    if (r.status === 'empty') return tr(c.numeric !== undefined ? 'Enter a number, then check it.' : c.order ? 'Choose all three steps before checking the order.' : 'Select at least one velocity.');
    if (c.options) return c.responses[r.picks[0]] || '';
    return r.status === 'right' ? c.success : c.retry;
  }
  function responseArea() {
    const c = item(), r = rec();
    const picks = (options, indices, mode) => indices.map(i => {
      const active = r.picks.includes(i), prefix = mode === 'option' ? String.fromCharCode(65 + i) : mode === 'order' ? (active ? String(r.picks.indexOf(i) + 1) : '+') : '';
      return `<button type="button" class="pick" data-pick="${i}" aria-pressed="${active}" ${mode === 'order' && active ? 'disabled' : ''}>${prefix ? `<span class="letter" aria-hidden="true">${prefix}</span>` : ''}${options[i]}</button>`;
    }).join('');
    if (c.options) return '<div class="picks">' + picks(c.options, c.options.map((_, i) => i), 'option') + '</div>';
    if (c.multi) return `<div class="chips">${picks(c.multi, c.multi.map((_, i) => i), 'multi')}</div><button class="secondary" type="button" data-grade>${tr('Check velocities')}</button>`;
    if (c.order) return `<div class="picks">${picks(c.order, c.layout, 'order')}</div><ol class="orderlist" aria-label="${tr('Your sequence')}">${r.picks.map((v, i) => `<li>${i + 1}. ${c.order[v]}</li>`).join('')}</ol><div class="actions"><button class="secondary" data-grade>${tr('Check sequence')}</button><button class="text-button" type="button" id="undo" ${r.picks.length ? '' : 'disabled'}>${tr('Undo last step')}</button></div>`;
    return `<form class="numeric" id="number-form"><label for="numeric-answer">${c.unit}<input id="numeric-answer" inputmode="text" spellcheck="false" autocomplete="off" maxlength="24" value="${escape(r.answer)}"></label><button type="submit" class="secondary">${tr('Check answer')}</button></form>`;
  }
  function reasonUpdates(redraw = false) {
    if (redraw) $('response').innerHTML = responseArea();
    message('reason-feedback', explainStatus(), rec().status === 'right');
    $('reason-earned').textContent = rec().reason ? tr('Reasoning complete') : tr('Explain your result');
  }
  function numericValue(raw) {
    const s = raw.trim().replaceAll('−', '-').replace(',', '.');
    const fraction = /^([+-]?\d+)\s*\/\s*([+-]?\d+)$/.exec(s);
    if (fraction && Number(fraction[2]) !== 0) return Number(fraction[1]) / Number(fraction[2]);
    return /^[+-]?(?:\d+(?:\.\d*)?|\.\d+)$/.test(s) ? Number(s) : NaN;
  }
  function grade(redraw = false) {
    const c = item(), r = rec();
    let filled = true, correct = false;
    if (c.options) { filled = r.picks.length === 1; correct = r.picks[0] === c.key; }
    else if (c.multi) { filled = r.picks.length > 0; correct = r.picks.length === c.keys.length && c.keys.every(v => r.picks.includes(v)); }
    else if (c.order) { filled = r.picks.length === c.order.length; correct = filled && r.picks.every((v, i) => v === i); }
    else { const n = numericValue(r.answer); filled = Number.isFinite(n); correct = n === c.numeric; }
    r.status = filled ? (correct ? 'right' : 'wrong') : 'empty';
    if (correct) r.reason = true;
    persist('now'); reasonUpdates(redraw); nav();
  }
  function stopFlight() {
    cancelAnimationFrame(animation); animation = 0; animating = false;
    if ($('play-flight')) $('play-flight').textContent = '▷ ' + tr('Watch the flight');
  }
  // A control moved: the drawing, the readings and the hint follow at once; the save waits (no request per movement).
  function change(k, value) {
    const c = item(), r = rec(), spec = FieldLab.specs[c.id][k];
    if (!spec || !Number.isInteger(value)) return;
    r.model[k] = Math.max(spec[0], Math.min(spec[1], value));
    if (c.id === 'sensor') {
      r.model.fired = false;
      if (k === 'level') r.model.guess = -1;
    }
    r.notice = ''; r.noticeGood = false;
    updateBench(); persist('soft');
  }
  function playFlight() {
    if (animating) { stopFlight(); return; }
    animating = true;
    $('play-flight').textContent = 'Ⅱ ' + tr('Pause flight');
    const start = performance.now();
    const frame = now => {
      const tick = Math.min(29, Math.floor((now - start) / 100));
      if (rec().model.time !== tick) change('time', tick);
      if (tick < 29) animation = requestAnimationFrame(frame); else stopFlight();
    };
    animation = requestAnimationFrame(frame);
  }

  // ── Rendering a slide ────────────────────────────────────────────────────────────────────────────────────────
  // The exit test (version 2): the shared component, marked on the server. Answers to the first version (nine questions,
  // first attempt counted, kept in this chapter's progress) stay readable with their original questions.
  function earlierExit() {
    const study = JSON.parse($('study-data').textContent);
    const rows = study.units.map((u, i) => ({ q: u.exit, a: (state.answers || {})['exam-' + i] })).filter(x => x.a && typeof x.a.first === 'boolean');
    if (!rows.length) return '';
    const right = rows.filter(x => x.a.first).length;
    return `<details class="reading-card" id="exit-v1"><summary><strong>${tr('Your earlier exit test (version 1)')}</strong> · ${tr('first-attempt score {0} / 9 · {1} of 9 answered', right, rows.length)}</summary>
      <ol class="am-v1">${rows.map(({ q, a }) => `<li><div>${q.prompt}</div><div class="minor-note">${tr('Your answer:')} ${q.options ? (a.pick >= 0 ? q.options[a.pick] : '—') : a.inputs.map(v => escape(v || '—')).join(', ')} · ${a.first ? tr('first attempt correct') : tr('first attempt not correct')}</div></li>`).join('')}</ol></details>`;
  }
  function renderExit(focus) {
    $('case').innerHTML = '<div id="exit-root"></div>' + earlierExit();
    if (config.exit) window.AMathExitTest.mount($('exit-root'), {
      state: config.exit, preview: config.preview, userId: config.userId,
      token: document.querySelector('#amath-token input[name="__RequestVerificationToken"]')?.value || '',
      urls: config.exitUrls, kicker: tr('Pure Mathematics 1') + ' / ' + tr('Chapter exit test'),
      onSubmitted: () => { config.progress.completed = (config.progress.completed || []).concat(['exit']); nav(); }
    });
    nav(); document.title = [tr('Exit test'), tr('Quadratics'), tr('Cambridge Mathematics 9709')].join(' · ');
    if (focus) { $('title')?.focus({ preventScroll: true }); window.scrollTo(0, 0); }
  }

  function render(focus = false) {
    stopFlight();
    if (slide().kind === 'quiz') return renderExit(focus);
    if (slide().kind !== 'lab') {
      $('case').innerHTML = Study.render(slide(), cases, total());
      window.AMathMath.tex($('case'));
      nav(); document.title = slide().label + ' · A* Math · SmartSchoolAI';
      if (focus) { $('title').focus({ preventScroll: true }); window.scrollTo(0, 0); }
      return;
    }
    const c = item(), r = rec();
    $('case').innerHTML = `<header><p class="kicker">${tr('Investigation')} · ${slide().unit < 9 ? tr('Pure Mathematics 1') + ' · §1.' + (slide().unit + 1) : tr('Pure Mathematics 1')} / ${c.topic}</p><h1 tabindex="-1" id="title">${c.title}</h1><p class="brief">${c.brief}</p></header>
      <div class="labgrid"><section class="taskcard"><p class="eyebrow" id="model-earned"></p><h2>${c.task}</h2><div class="controls">${FieldLab.controls(c.id, r.model)}</div><div class="statbar" id="readings"></div><div class="actions"><button class="primary" type="button" id="test">${c.action}</button><button class="text-button" type="button" id="hint" aria-expanded="${r.hint}" aria-controls="hint-text">${tr('Hint')}</button></div>
      <p class="hint" id="hint-text" ${r.hint ? '' : 'hidden'}>${c.hint}</p><div id="found"></div><p class="feedback" id="model-feedback" role="status" hidden></p><button class="text-button onward" id="to-reason" type="button" hidden>${tr('Explain your result')} ↓</button></section>
      <figure class="figurecard"><div class="figure-head"><figcaption>${c.figure}</figcaption></div><div class="figure-wrap" id="picture"></div><div class="figure-wrap" id="picture-graph" hidden></div><p class="caption">${c.caption}</p></figure></div>
      <section class="reasonbox" id="reasonbox" hidden><p class="eyebrow" id="reason-earned"></p><h2 id="reason-title" tabindex="-1">${c.question}</h2><div id="response">${responseArea()}</div><p class="feedback" id="reason-feedback" role="status" hidden></p></section>
      <details class="method" id="method" ${r.method ? 'open' : ''}><summary>${tr('Worked solution')}</summary><ol>${c.steps.map(step => `<li>${step}</li>`).join('')}</ol></details>`;
    $('method').addEventListener('toggle', e => { r.method = e.target.open; persist('soft'); });
    updateBench(); reasonUpdates(); nav();
    document.title = c.title + ' · ' + tr('Quadratics') + ' · A* Math · SmartSchoolAI';
    if (focus) { $('title').focus({ preventScroll: true }); window.scrollTo(0, 0); }
  }

  // Moving to a slide: a new history entry (Back / Forward return through the slides) and a save of the position.
  function go(n) {
    if (!Number.isInteger(n) || n < 0 || n >= slides.length) return;
    index = n;
    if (location.hash !== hashOf(n)) history.pushState(null, '', hashOf(n));
    render(true); persist('now');
  }
  function fromAddress() {
    // An address that is not a slide, typed while the chapter is open: stay on the slide shown and correct the address.
    const n = fromHash(location.hash);
    const next = n >= 0 ? n : index;
    if (n < 0) history.replaceState(null, '', location.pathname + location.search + hashOf(next));
    if (next !== index) { index = next; render(true); persist('now'); }
  }

  Study.bind($('case'), slide);
  $('previous').onclick = () => go(index - 1);
  $('next').onclick = () => index < slides.length - 1 ? go(index + 1) : go(0);
  window.addEventListener('popstate', fromAddress);
  window.addEventListener('hashchange', fromAddress);       // a link inside a slide (#s-12) or an edited address

  // Contents: following a link moves to the slide; on a phone the panel closes and focus goes to the slide.
  document.querySelectorAll('[data-contents]').forEach(box => box.addEventListener('click', e => {
    const a = e.target.closest('[data-slide-link]');
    if (!a) return;
    e.preventDefault();
    const panel = a.closest('.offcanvas');
    if (panel && window.bootstrap) {
      panel.dataset.navigated = '1';
      bootstrap.Offcanvas.getOrCreateInstance(panel).hide();
    }
    go(Number(a.dataset.slideLink));
  }));
  const panel = $('amath-contents-panel'), toggle = $('contents-toggle');
  // Escape closes the panel wherever the focus is (Bootstrap only listens once the focus has moved into it).
  document.addEventListener('keydown', e => {
    if (e.key === 'Escape' && panel?.classList.contains('show') && window.bootstrap) bootstrap.Offcanvas.getOrCreateInstance(panel).hide();
  });
  // After Bootstrap has finished closing (its focus handling runs first): to the slide chosen, or back to the button.
  if (panel) panel.addEventListener('hidden.bs.offcanvas', () => setTimeout(() => {
    if (panel.dataset.navigated) { delete panel.dataset.navigated; $('title')?.focus({ preventScroll: true }); }
    else toggle?.focus();
  }, 0));

  $('case').addEventListener('input', e => {
    const el = e.target;
    if (el.dataset.param) { stopFlight(); change(el.dataset.param, Number(el.value)); }
    if (el.id === 'numeric-answer') { rec().answer = el.value; rec().status = ''; reasonUpdates(); persist('soft'); }
  });
  $('case').addEventListener('submit', e => { if (e.target.id === 'number-form') { e.preventDefault(); grade(); } });
  // Capture on the article because the diagram redraws while the fence post moves.
  let drag = null;
  $('case').addEventListener('pointerdown', e => {
    if (!e.isPrimary || e.button !== 0 || !e.target.closest('[data-garden-handle]')) return;
    const svg = e.target.closest('svg');
    drag = { id: e.pointerId, y: e.clientY, w: rec().model.w, unit: svg.getBoundingClientRect().width / 500 * 14 };
    $('case').setPointerCapture(e.pointerId);
    e.preventDefault();
  });
  $('case').addEventListener('pointermove', e => {
    if (drag?.id !== e.pointerId) return;
    const w = Math.min(9, Math.max(1, drag.w + Math.round((e.clientY - drag.y) / drag.unit)));
    if (w !== rec().model.w) change('w', w);
  });
  $('case').addEventListener('lostpointercapture', () => { drag = null; });
  $('case').addEventListener('click', e => {
    const b = e.target.closest('button');
    if (!b) {
      const svg = e.target.closest('svg[data-chart]');
      if (svg) {
        const matrix = svg.getScreenCTM(); if (!matrix) return;
        const p = new DOMPoint(e.clientX, e.clientY).matrixTransform(matrix.inverse());
        if (p.x < 42 || p.x > 474 || p.y < 32 || p.y > 226) return;
        const min = +svg.dataset.min, max = +svg.dataset.max, k = svg.dataset.chart;
        stopFlight(); change(k, Math.round((min + (p.x - 42) / 432 * (max - min)) * (k === 'time' ? 10 : 1)));
      }
      return;
    }
    const c = item(), r = rec();
    if (b.id === 'test') {
      stopFlight(); const [good, msg] = FieldLab.check(c.id, r.model); r.notice = msg; r.noticeGood = good;
      if (good) r.experiment = true;
      updateBench(); persist('now'); nav();
    } else if (b.id === 'hint') {
      r.hint = !r.hint; b.setAttribute('aria-expanded', String(r.hint)); $('hint-text').hidden = !r.hint; persist('soft');
    } else if (b.id === 'to-reason') $('reason-title').focus();
    else if (b.id === 'play-flight') playFlight();
    else if (b.hasAttribute('data-set')) change(b.dataset.set, Number(b.dataset.value));
    else if (b.hasAttribute('data-go')) go(Number(b.dataset.go));
    else if (b.hasAttribute('data-grade')) grade();
    else if (b.id === 'undo') { r.picks.pop(); r.status = ''; reasonUpdates(true); persist('soft'); }
    else if (b.hasAttribute('data-pick')) {
      const v = Number(b.dataset.pick);
      if (c.options) { r.picks = [v]; grade(true); }
      else {
        if (c.order && !r.picks.includes(v)) r.picks.push(v);
        if (c.multi) r.picks = r.picks.includes(v) ? r.picks.filter(n => n !== v) : [...r.picks, v];
        r.status = ''; reasonUpdates(true); persist('soft');
      }
      const refocus = $('response').querySelector(`[data-pick="${v}"]:not(:disabled)`) || $('response').querySelector('[data-pick]:not(:disabled),[data-grade]');
      refocus?.focus({ preventScroll: true });
    }
  });
  document.addEventListener('keydown', e => {
    if (e.defaultPrevented || e.altKey || e.metaKey || e.ctrlKey || e.target.closest('input,button,select,summary,textarea,a,.offcanvas')) return;
    if (e.key === 'ArrowRight' && index < slides.length - 1) { e.preventDefault(); go(index + 1); }
    if (e.key === 'ArrowLeft' && index > 0) { e.preventDefault(); go(index - 1); }
  });

  // Opening: the address wins when it names a slide, otherwise the saved slide.
  const first = fromHash(location.hash);
  index = first >= 0 ? first : saved();
  if (first < 0) history.replaceState(null, '', location.pathname + location.search + hashOf(index));
  render();
  // Opening a chapter is not a change: nothing to save until the student does something.
  window.AMathChapter = { get index() { return index; }, state, store };
})();
