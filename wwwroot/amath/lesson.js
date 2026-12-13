// Cambridge Mathematics 9709 (A* Math) — the shared lesson engine: one page for every chapter but Quadratics, built from
// the chapter's content file (Data/AMath/<book>/<chapter>.json) and the slide list the server derives from it.
// The same navigation as Quadratics: contents, Previous / Next, addresses #s-N (a valid address wins over the saved slide,
// an invalid one is corrected), Back / Forward, "Slide N of M", activities completed, and server-side progress
// (progress.js). Slides: overview, vocabulary, warm-up, then per section theory, worked example, practice and a common
// mistake, the formula sheet and the exit test (exit-test.js).
(() => {
  'use strict';
  const $ = id => document.getElementById(id);
  // The page's language (window.t, from the layout); {0}, {1} … filled in.
  const tr = (s, ...a) => window.t ? window.t(s, ...a) : s.replace(/\{(\d+)\}/g, (_, i) => a[i]);
  const m = window.AMathMath, esc = m.esc;
  const config = JSON.parse($('amath-config').textContent);
  const lesson = JSON.parse($('lesson-data').textContent);
  const slides = config.slides;
  const sections = lesson.sections;

  // ── State: answers to the checked questions, worked-example steps, notes ─────────────────────────────────────
  const state = (config.progress && typeof config.progress.state === 'object' && config.progress.state) || {};
  for (const k of ['answers', 'steps', 'notes']) if (!state[k] || typeof state[k] !== 'object' || Array.isArray(state[k])) state[k] = {};
  let index = 0;
  const slide = () => slides[index];

  const statusBox = $('save-status');
  const store = AMathProgress({
    url: config.saveUrl, userId: config.userId, readOnly: config.preview,
    token: document.querySelector('#amath-token input[name="__RequestVerificationToken"]')?.value || '',
    snapshot: () => ({ slide: slide().key, state }), onStatus: showStatus
  });
  function showStatus(s) {
    if (!statusBox) return;
    statusBox.dataset.state = s;
    statusBox.innerHTML = {
      preview: '<i class="bx bx-show" aria-hidden="true"></i>' + tr('Preview · progress is not saved'), idle: '',
      saving: '<span class="spinner-border spinner-border-sm" aria-hidden="true"></span>' + tr('Saving…'),
      saved: '<i class="bx bxs-check-circle" aria-hidden="true"></i>' + tr('Saved'),
      error: '<i class="bx bx-error-circle" aria-hidden="true"></i>' + tr('Couldn’t save') + ' · <button type="button" id="save-retry">' + tr('Retry') + '</button>',
      conflict: '<i class="bx bx-error-circle" aria-hidden="true"></i>' + tr('Signed in as another student') + ' · <a href="">' + tr('Reload') + '</a>'
    }[s] ?? '';
    $('save-retry')?.addEventListener('click', () => store.retry());
  }
  const persist = (kind = 'soft') => { store.changed(kind); progressLine(); };

  // ── Questions (warm-up, practice, common mistakes): checked in the page ──────────────────────────────────────
  const questionById = id => {
    if (id.startsWith('w-')) return lesson.warmup[Number(id.slice(2))];
    if (id.startsWith('e-')) return sections[Number(id.slice(2))].mistake.question;
    const [, s, j] = id.split('-'); return sections[Number(s)].practice[Number(j)];
  };
  function record(id) {
    const q = questionById(id), old = state.answers[id] || {};
    const boxes = q.inputs.length;
    const r = { inputs: Array.from({ length: boxes }, (_, j) => typeof old.inputs?.[j] === 'string' ? old.inputs[j].slice(0, 32) : ''),
      pick: Number.isInteger(old.pick) ? old.pick : -1, status: ['ok', 'wrong', 'empty'].includes(old.status) ? old.status : '',
      first: typeof old.first === 'boolean' ? old.first : null, show: !!old.show };
    state.answers[id] = r; return r;
  }
  function assess(q, r) {
    let filled = true, right = true;
    q.inputs.forEach((input, j) => {
      const given = input.kind === 'choice' ? r.pick : r.inputs[j];
      if (given === '' || given === -1) { filled = false; return; }
      if (!m.check(input.kind, given, q.answers[j])) right = false;
    });
    return !filled ? 'empty' : right ? 'ok' : 'wrong';
  }
  function question(id, num) {
    const q = questionById(id), r = record(id);
    const boxes = q.inputs.map((input, j) => input.kind === 'choice'
      ? `<div class="picks">${input.options.map((t, i) => `<button type="button" class="pick" data-pick="${i}" aria-pressed="${r.pick === i}"><span class="letter">${String.fromCharCode(65 + i)}</span>${t}</button>`).join('')}</div>`
      : `<label>${input.label || ''}<input type="text" maxlength="32" autocomplete="off" spellcheck="false" data-field="${j}" value="${esc(r.inputs[j])}" ${input.placeholder ? `placeholder="${esc(input.placeholder)}"` : ''}></label>`).join('');
    const feedback = r.status === 'ok' ? tr('Correct.') + ' ' + q.solution : r.status === 'wrong' ? tr('Try again.') + ' ' + q.hint : tr('Answer every box first.');
    return `<form data-question="${id}" class="study-question"><h3>${num ? num + '. ' : ''}${q.prompt}</h3>
      ${q.figure ? `<figure class="am-figure">${m.plot(q.figure)}</figure>` : ''}<div class="study-inputs">${boxes}</div>
      <div class="actions"><button type="submit" class="secondary">${tr('Check answer')}</button><button type="button" class="text-button" data-solution aria-expanded="${r.show}">${r.show ? tr('Hide solution') : tr('Show solution')}</button></div>
      <p class="feedback ${r.status === 'ok' ? 'good' : ''}" role="status" ${r.status ? '' : 'hidden'}>${r.status ? feedback : ''}</p>
      ${r.show ? `<div class="study-solution">${q.solution}</div>` : ''}</form>`;
  }

  // ── Slides ───────────────────────────────────────────────────────────────────────────────────────────────────
  const kicker = s => `${esc(config.course)} · ${tr('Chapter {0}', config.number)}${s.unit != null ? ' · ' + esc(sections[s.unit].id) : ''}`;
  const head = (s, title, brief) => `<header><p class="kicker">${kicker(s)} / ${esc(s.label.split(' / ').pop())}</p><h1 id="title" tabindex="-1">${title}</h1>${brief ? `<p class="brief">${brief}</p>` : ''}</header>`;
  const figures = list => (list || []).map(f => `<figure class="am-figure">${m.plot(f)}${f.caption ? `<figcaption>${f.caption}</figcaption>` : ''}</figure>`).join('');
  const linkTo = key => { const n = slides.findIndex(x => x.key === key); return n >= 0 ? '#' + slides[n].hash : '#'; };

  function render(focus) {
    const s = slide(), sec = s.unit != null ? sections[s.unit] : null, sid = sec ? sec.id.replace('.', '-') : '';
    let html = '';
    switch (s.kind) {
      case 'intro':
        html = `<header><p class="kicker">${esc(config.course)} · ${tr('Chapter {0}', config.number)}</p><h1 id="title" tabindex="-1">${esc(lesson.title)}</h1><p class="brief">${lesson.overview.lead}</p></header>
          <div class="opening-model"><div><h2>${tr('In this chapter you will')}</h2><ul class="am-goals">${lesson.overview.goals.map(g => `<li>${g}</li>`).join('')}</ul></div>${figures(lesson.overview.figures)}</div>
          <section class="reading-card"><h2>${tr('Explore the sections')}</h2><div class="topic-menu">${sections.map(x => `<a class="study-link" href="${linkTo(`s${x.id.replace('.', '-')}-theory`)}">§${esc(x.id)} · ${esc(x.title)}</a>`).join('')}</div></section>`;
        break;
      case 'vocab':
        html = head(s, tr('Speak the language of {0}', esc(lesson.title.toLowerCase())), tr('Read the example on each card and explain the term in your own words, then open the card to compare.'))
          + `<div class="readgrid">${lesson.vocab.map(([t, ex, d]) => `<details class="reading-card"><summary><strong>${t}</strong><span class="vocab-equation">${ex}</span></summary><p>${d}</p></details>`).join('')}</div>`;
        break;
      case 'warmup':
        html = head(s, tr('Before you start'), lesson.warmupBrief || tr('Three quick checks of what this chapter builds on.')) + lesson.warmup.map((_, j) => question('w-' + j, j + 1)).join('');
        break;
      case 'theory':
        html = head(s, esc(sec.title), sec.theory.lead) + (sec.theory.rule ? `<div class="rule">${sec.theory.rule}</div>` : '')
          + `<div class="readgrid">${sec.theory.ideas.map(([t, b]) => `<section class="reading-card"><h2>${t}</h2><p>${b}</p></section>`).join('')}</div>` + figures(sec.theory.figures);
        break;
      case 'worked': {
        const w = sec.worked, max = w.steps.length, count = Math.min(max, Math.max(0, Number(state.steps[s.unit]) || 0));
        html = head(s, esc(w.title), tr('Write your own first line before you reveal the solution. Each step says why.'))
          + `<section class="reading-card" id="worked"><p class="eyebrow">${tr('Question')}</p><h2>${w.problem}</h2>${figures(w.figures)}<ol class="worked-list">${w.steps.slice(0, count).map(([step, why]) => `<li><div class="equation">${step}</div><p>${why}</p></li>`).join('')}</ol>
            <div class="actions"><button class="primary" type="button" data-step="one" ${count === max ? 'disabled' : ''}>${count === max ? tr('Solution complete') : count ? tr('Reveal next step') : tr('Reveal first step')}</button>
            <button class="text-button" type="button" data-step="all" ${count === max ? 'disabled' : ''}>${tr('Show all steps')}</button>${count ? `<button class="text-button" type="button" data-step="reset">${tr('Start again')}</button>` : ''}</div></section>`;
        break;
      }
      case 'practice':
        html = head(s, esc(sec.title), tr('Solve on paper, then check each answer. Fractions, surds (√) and π can be typed.')) + sec.practice.map((_, j) => question(`p-${s.unit}-${j}`, j + 1)).join('');
        break;
      case 'error': {
        const mk = sec.mistake;
        html = head(s, esc(mk.title), tr('Read this student’s working. Find the step that goes wrong.')) + `<blockquote class="student-work">${mk.work}</blockquote>`
          + (mk.question ? question('e-' + s.unit, 0) : '') + `<details class="method"><summary>${tr('Why it goes wrong')}</summary><p>${mk.fix}</p></details>`
          + `<label class="reading-card reflection">${tr('Explain the correction in your own words')}<textarea id="study-note" maxlength="2000" placeholder="${tr('The mistake is…')}">${esc(state.notes[s.unit] || '')}</textarea><small>${tr('Your notes are saved with your progress.')}</small></label>`;
        break;
      }
      case 'reference':
        html = head(s, tr('Formula sheet'), tr('The Key Points of the coursebook chapter, then the results of each section. Open a section to revisit it.'))
          + m.keyPoints(lesson.keyPoints, lesson.keyPointsSource)
          + `<div class="readgrid">${lesson.formulas.map(([t, f, sec2]) => `<section class="reading-card"><h2>${t}</h2><div class="equation">${f}</div>${sec2 ? `<a class="study-link" href="${linkTo(`s${sec2.replace('.', '-')}-theory`)}">${tr('Revisit §{0} →', esc(sec2))}</a>` : ''}</section>`).join('')}</div>`;
        break;
      case 'quiz':
        $('case').innerHTML = '<div id="exit-root"></div>';
        window.AMathExitTest.mount($('exit-root'), {
          state: config.exit, preview: config.preview, userId: config.userId, token: store && document.querySelector('#amath-token input[name="__RequestVerificationToken"]')?.value,
          urls: config.exitUrls, kicker: `${config.course} · ${tr('Chapter {0}', config.number)} / ${tr('Exit test')}`,
          onSubmitted: () => { config.progress.completed = (config.progress.completed || []).concat(['exit']); progressLine(); markDone(); }
        });
        nav(); document.title = `${tr('Exit test')} · ${lesson.title} · ${tr('Cambridge Mathematics 9709')}`;
        if (focus) { $('title')?.focus({ preventScroll: true }); window.scrollTo(0, 0); }
        return;
    }
    $('case').innerHTML = html;
    m.tex($('case'));
    nav(); document.title = `${s.label} · ${lesson.title} · ${tr('Cambridge Mathematics 9709')}`;
    if (focus) { $('title')?.focus({ preventScroll: true }); window.scrollTo(0, 0); }
  }

  // ── Completion ───────────────────────────────────────────────────────────────────────────────────────────────
  function completedSet() {
    const done = new Set(config.progress.completed || []);
    for (const [id, a] of Object.entries(state.answers)) if (a && a.status === 'ok') done.add('q:' + id);
    return done;
  }
  function slideActivities(s) {
    if (s.kind === 'warmup') return lesson.warmup.map((_, j) => 'q:w-' + j);
    if (s.kind === 'practice') return sections[s.unit].practice.map((_, j) => `q:p-${s.unit}-${j}`);
    if (s.kind === 'error') return sections[s.unit].mistake.question ? ['q:e-' + s.unit] : [];
    if (s.kind === 'quiz') return ['exit'];
    return [];
  }
  function progressLine() {
    const done = completedSet(), n = config.activities.filter(a => done.has(a)).length;
    $('done-count').textContent = tr('{0} of {1} activities completed', n, config.activities.length);
  }
  function markDone() {
    const done = completedSet();
    document.querySelectorAll('[data-slide-link]').forEach(a => {
      const list = slideActivities(slides[Number(a.dataset.slideLink)]);
      a.dataset.done = String(list.length > 0 && list.every(k => done.has(k)));
    });
  }

  // ── Contents, addresses, navigation ──────────────────────────────────────────────────────────────────────────
  function contents() {
    const link = (s, text) => `<a href="#${s.hash}" data-slide-link="${s.number - 1}">${esc(text)}</a>`;
    let html = '<ul class="am-toc">', open = null;
    slides.forEach(s => {
      if (Number.isInteger(s.unit)) {
        if (open !== s.unit) {
          if (open !== null) html += '</ul></details></li>';
          open = s.unit;
          html += `<li><details data-unit="${s.unit}"><summary>${esc(sections[s.unit].id)} ${esc(s.group)}</summary><ul>`;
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
      if (Number(a.dataset.slideLink) === index) a.setAttribute('aria-current', 'page'); else a.removeAttribute('aria-current');
    });
    document.querySelectorAll('[data-contents] details').forEach(d => { if (Number(d.dataset.unit) === slide().unit) d.open = true; });
    $('previous').disabled = index === 0;
    $('next').innerHTML = index === slides.length - 1 ? tr('Chapter overview') + ' <i class="bx bx-chevron-right" aria-hidden="true"></i>' : tr('Next slide') + ' <i class="bx bx-chevron-right" aria-hidden="true"></i>';
    progressLine(); markDone();
  }
  const hashOf = n => '#' + slides[n].hash;
  function fromHash(hash) { const k = /^#s-(\d+)$/.exec(hash); if (k) { const n = Number(k[1]) - 1; if (n >= 0 && n < slides.length) return n; } return -1; }
  const saved = () => { const n = slides.findIndex(s => s.key === config.progress.lastSlide); return n >= 0 ? n : 0; };
  function go(n) {
    if (!Number.isInteger(n) || n < 0 || n >= slides.length) return;
    index = n;
    if (location.hash !== hashOf(n)) history.pushState(null, '', hashOf(n));
    render(true); persist('now');
  }
  function fromAddress() {
    const n = fromHash(location.hash), next = n >= 0 ? n : index;
    if (n < 0) history.replaceState(null, '', location.pathname + location.search + hashOf(next));
    if (next !== index) { index = next; render(true); persist('now'); }
  }
  $('previous').onclick = () => go(index - 1);
  $('next').onclick = () => index < slides.length - 1 ? go(index + 1) : go(0);
  window.addEventListener('popstate', fromAddress);
  window.addEventListener('hashchange', fromAddress);
  document.querySelectorAll('[data-contents]').forEach(box => box.addEventListener('click', e => {
    const a = e.target.closest('[data-slide-link]'); if (!a) return;
    e.preventDefault();
    const panel = a.closest('.offcanvas');
    if (panel && window.bootstrap) { panel.dataset.navigated = '1'; bootstrap.Offcanvas.getOrCreateInstance(panel).hide(); }
    go(Number(a.dataset.slideLink));
  }));
  const panel = $('amath-contents-panel'), toggle = $('contents-toggle');
  document.addEventListener('keydown', e => {
    if (e.key === 'Escape' && panel?.classList.contains('show') && window.bootstrap) bootstrap.Offcanvas.getOrCreateInstance(panel).hide();
  });
  if (panel) panel.addEventListener('hidden.bs.offcanvas', () => setTimeout(() => {
    if (panel.dataset.navigated) { delete panel.dataset.navigated; $('title')?.focus({ preventScroll: true }); } else toggle?.focus();
  }, 0));

  // ── Answering ────────────────────────────────────────────────────────────────────────────────────────────────
  const caseEl = $('case');
  function redraw(form) {
    const id = form.dataset.question, rank = Array.from(caseEl.querySelectorAll('form[data-question]')).indexOf(form) + 1;
    form.outerHTML = question(id, id.startsWith('e-') ? 0 : rank);
    const fresh = caseEl.querySelector(`[data-question="${id}"]`); m.tex(fresh); return fresh;
  }
  caseEl.addEventListener('input', e => {
    const el = e.target;
    if (el.id === 'study-note') { state.notes[slide().unit] = el.value; persist('soft'); return; }
    if (el.dataset.field === undefined) return;
    const form = el.closest('form'), r = record(form.dataset.question);
    r.inputs[Number(el.dataset.field)] = el.value; r.status = ''; form.querySelector('[role=status]').hidden = true; persist('soft');
  });
  caseEl.addEventListener('submit', e => {
    const form = e.target.closest('[data-question]'); if (!form) return;
    e.preventDefault();
    const id = form.dataset.question, r = record(id);
    r.status = assess(questionById(id), r);
    if (r.first === null && r.status !== 'empty') r.first = r.status === 'ok';
    persist('now');
    redraw(form).querySelector('[type=submit]').focus({ preventScroll: true });
  });
  caseEl.addEventListener('click', e => {
    const b = e.target.closest('button'); if (!b) return;
    if (b.dataset.step) {
      const u = slide().unit, max = sections[u].worked.steps.length;
      state.steps[u] = b.dataset.step === 'all' ? max : b.dataset.step === 'reset' ? 0 : Math.min(max, (Number(state.steps[u]) || 0) + 1);
      render(false); caseEl.querySelector('#worked button:not(:disabled)')?.focus({ preventScroll: true }); persist('now'); return;
    }
    const form = b.closest('[data-question]'); if (!form) return;
    const r = record(form.dataset.question);
    if (b.dataset.pick !== undefined) {
      r.pick = Number(b.dataset.pick); r.status = '';
      form.querySelectorAll('[data-pick]').forEach(x => x.setAttribute('aria-pressed', String(x === b)));
      form.querySelector('[role=status]').hidden = true; persist('soft');
    } else if (b.hasAttribute('data-solution')) { r.show = !r.show; persist('soft'); redraw(form).querySelector('[data-solution]').focus({ preventScroll: true }); }
  });
  document.addEventListener('keydown', e => {
    if (e.defaultPrevented || e.altKey || e.metaKey || e.ctrlKey || e.target.closest('input,button,select,summary,textarea,a,.offcanvas,svg,.am-editor')) return;
    if (e.key === 'ArrowRight' && index < slides.length - 1) { e.preventDefault(); go(index + 1); }
    if (e.key === 'ArrowLeft' && index > 0) { e.preventDefault(); go(index - 1); }
  });

  const first = fromHash(location.hash);
  index = first >= 0 ? first : saved();
  if (first < 0) history.replaceState(null, '', location.pathname + location.search + hashOf(index));
  render(false);
  window.AMathLesson = { get index() { return index; }, state, store };
})();
