// "Show me how": plays a page's script (Services/StudentSimulatorScripts.cs) on the real page, filled with sample
// data. Watch only: the page is inert, the viewer's own clicks, keys and submits outside the player are stopped, the
// page's scripts run in a sandbox (student-simulator-sandbox.js), the server refuses every other request
// (StudentSimulatorGuardMiddleware) and the page's CSP allows no form posts or fetches.
//
// Steps only move forward on the page. Previous and Restart load the demo again and replay the earlier steps at
// once, so a step that changed the page (an answer picked, Next pressed, Submit pressed) is undone exactly.
(function () {
  'use strict';

  var player = document.getElementById('studentSimulatorPlayer');
  var page = document.querySelector('.layout-wrapper');
  if (!player || !page) return;

  page.inert = true;
  document.body.classList.add('student-simulator-on');   // room below the page, so nothing stays under the player
  var steps = JSON.parse(player.dataset.steps || '[]');
  var caption = document.getElementById('simulatorCaption');
  var counter = document.getElementById('simulatorStepCount');
  var error = document.getElementById('simulatorError');
  var complete = document.getElementById('simulatorComplete');
  var playButton = player.querySelector('[data-simulator-action="play"]');
  var previousButton = player.querySelector('[data-simulator-action="previous"]');
  var nextButton = player.querySelector('[data-simulator-action="next"]');
  var READ_MS = 6000, AFTER_INPUT_MS = 2500, PRESS_MS = 2200, KEY_MS = 140;

  var start = /sim-step=(\d+)/.exec(location.hash);
  var position = start ? Math.min(parseInt(start[1], 10), steps.length) : 0;
  var playing = !/sim-paused/.test(location.hash);
  var timer = null, typing = null, pressing = false;
  var done = [];

  // ── dialogs: open while their step is shown ────────────────────────────────
  var wantedModal = null;
  var modals = steps.map(function (s) { return s.modal; })
    .filter(function (m, i, all) { return m && all.indexOf(m) === i; });

  function modal(selector, open) {
    var el = document.querySelector(selector);
    if (!el) return;
    if (window.bootstrap && window.bootstrap.Modal) {
      var instance = window.bootstrap.Modal.getOrCreateInstance(el, { backdrop: 'static', keyboard: false, focus: false });
      if (open && !el.classList.contains('show')) instance.show();
      if (!open && el.classList.contains('show')) instance.hide();
    } else {
      el.classList.toggle('show', open);
      el.style.display = open ? 'block' : 'none';
    }
  }
  // Bootstrap ignores show/hide while a dialog is still opening or closing: check again when it has finished.
  function syncModals() { modals.forEach(function (m) { modal(m, m === wantedModal); }); }
  modals.forEach(function (m) {
    var el = document.querySelector(m);
    if (el) ['shown.bs.modal', 'hidden.bs.modal'].forEach(function (e) { el.addEventListener(e, syncModals); });
  });

  // ── what a step does to the page ────────────────────────────────────────────
  function setValue(el, value) {
    el.value = value;
    el.dispatchEvent(new Event('input', { bubbles: true }));   // the page saves and counts it as the student's
  }

  function press(el) {
    pressing = true;
    try { el.click(); } finally { pressing = false; }
  }

  /** Makes step i's change on the page (once), without waiting. */
  function finish(i) {
    if (done[i] || i >= steps.length) return;
    done[i] = true;
    var step = steps[i];
    var el = document.querySelector(step.target);
    if (!el) return;
    if (step.kind === 'fill') setValue(el, step.value);
    else if (step.kind === 'choose') el.value = step.value;   // no change event: the real page would reload
    else if (step.kind === 'press') press(el);
  }

  /** How much of the framed element the player covers (0 … 1). */
  function covered(target) {
    var r = target.getBoundingClientRect(), p = player.getBoundingClientRect();
    var w = Math.max(0, Math.min(r.right, p.right) - Math.max(r.left, p.left));
    var h = Math.max(0, Math.min(r.bottom, p.bottom) - Math.max(r.top, p.top));
    var area = Math.max(1, r.width * r.height);
    return (w * h) / area;
  }

  /** The player stands on the side of the screen where it covers less of the framed element. */
  function placePlayer(target) {
    player.classList.remove('student-simulator-player--left');
    var right = covered(target);
    if (right === 0) return;
    player.classList.add('student-simulator-player--left');
    if (covered(target) >= right) player.classList.remove('student-simulator-player--left');
  }

  function clearHighlight() {
    document.querySelectorAll('.simulator-highlight-content, .simulator-highlight-action')
      .forEach(function (element) {
        element.classList.remove('simulator-highlight-content', 'simulator-highlight-action');
      });
  }

  function stopTimers() {
    window.clearTimeout(timer);
    window.clearInterval(typing);
  }

  function advanceAfter(ms) {
    if (playing) timer = window.setTimeout(next, ms);
  }

  function next() {
    stopTimers();
    finish(position);
    position += 1;
    renderStep();
  }

  /** Back to an earlier step: the demo is loaded again and replayed up to it. */
  function reloadAt(n, paused) {
    stopTimers();
    history.replaceState(null, '', location.pathname + location.search + '#sim-step=' + n + (paused ? '&sim-paused' : ''));
    location.reload();
  }

  function renderStep() {
    stopTimers();
    clearHighlight();
    error.classList.add('d-none');
    wantedModal = position < steps.length ? steps[position].modal || null : null;
    syncModals();

    if (position >= steps.length) {
      complete.classList.remove('d-none');
      caption.textContent = '';
      counter.textContent = 'Complete';
      playButton.disabled = true;
      previousButton.disabled = steps.length === 0;
      nextButton.disabled = true;
      return;
    }

    complete.classList.add('d-none');
    playButton.disabled = false;
    previousButton.disabled = position === 0;
    nextButton.disabled = false;

    var step = steps[position];
    var target = document.querySelector(step.target);
    if (!target) {
      playing = false;
      playButton.textContent = 'Play';
      error.textContent = 'This walkthrough step is unavailable on the page.';
      error.classList.remove('d-none');
      console.error('Student simulator target not found:', step.target);
      return;
    }

    var isButton = step.kind === 'action' || step.kind === 'press';
    target.classList.add(isButton ? 'simulator-highlight-action' : 'simulator-highlight-content');
    target.scrollIntoView({ behavior: 'smooth', block: 'center' });
    // The page may still move (a panel opening, a field taking focus): make sure the step ends up in view.
    var shownAt = position;
    window.setTimeout(function () {
      if (position !== shownAt) return;
      var r = target.getBoundingClientRect();
      if (r.top < 0 || r.bottom > window.innerHeight) target.scrollIntoView({ block: 'center' });
      placePlayer(target);
    }, 700);
    caption.textContent = step.caption;
    counter.textContent = 'Step ' + (position + 1) + ' of ' + steps.length;
    playButton.textContent = playing ? 'Pause' : 'Play';

    var at = position;
    if (step.kind === 'fill') {
      // Typed live, one key at a time, as the student would.
      var text = String(step.value || ''), shown = 0;
      target.value = '';
      typing = window.setInterval(function () {
        shown += 1;
        target.value = text.slice(0, shown);
        if (shown >= text.length) {
          window.clearInterval(typing);
          finish(at);
          advanceAfter(AFTER_INPUT_MS);
        }
      }, KEY_MS);
    } else if (step.kind === 'choose') {
      timer = window.setTimeout(function () { finish(at); advanceAfter(AFTER_INPUT_MS); }, 900);
    } else if (step.kind === 'press') {
      // The red frame first, then the button is pressed and the page moves on, as it would for the student.
      if (playing) timer = window.setTimeout(next, PRESS_MS);
    } else {
      advanceAfter(READ_MS);
    }
  }

  player.addEventListener('click', function (event) {
    var button = event.target.closest('[data-simulator-action]');
    if (!button) return;

    switch (button.dataset.simulatorAction) {
      case 'play':
        if (playing) {
          playing = false;
          stopTimers();
          playButton.textContent = 'Play';
          renderStep();                     // the step is shown again, without moving on
        } else {
          playing = true;
          renderStep();
        }
        break;
      case 'previous':
        if (position > 0) reloadAt(position - 1, !playing);
        break;
      case 'next':
        next();
        break;
      case 'restart':
        reloadAt(0, false);
        break;
      case 'exit':
        stopTimers();
        window.location.assign(player.dataset.exitUrl);
        break;
    }
  });

  // The viewer cannot use the page; only the demo's own presses reach it.
  ['click', 'submit', 'keydown', 'change', 'input', 'paste'].forEach(function (type) {
    document.addEventListener(type, function (event) {
      if (pressing || !event.isTrusted || player.contains(event.target)) return;
      event.preventDefault();
      event.stopImmediatePropagation();
    }, true);
  });

  // Once the page's own scripts are ready (their handlers must see the presses): replay the steps before the one
  // to show (after Previous / Restart), then show it.
  function begin() {
    for (var i = 0; i < position; i++) finish(i);
    renderStep();
  }
  if (document.readyState === 'complete') begin();
  else window.addEventListener('load', begin);
})();
