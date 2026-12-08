// Loaded first on every "Show me how" page, before the page's own scripts. The real page runs unchanged, but in a
// sandbox: what it keeps in the browser lives in memory only (gone when the demo ends), and nothing it tries to send
// leaves the page. The server refuses such requests too (StudentSimulatorGuardMiddleware), and the page's CSP has
// connect-src 'none' and form-action 'none'.
(function () {
  'use strict';

  function memoryStorage() {
    var items = {};
    return {
      getItem: function (k) { return Object.prototype.hasOwnProperty.call(items, k) ? items[k] : null; },
      setItem: function (k, v) { items[k] = String(v); },
      removeItem: function (k) { delete items[k]; },
      clear: function () { items = {}; },
      key: function (i) { var keys = Object.keys(items); return i < keys.length ? keys[i] : null; },
      get length() { return Object.keys(items).length; }
    };
  }

  ['localStorage', 'sessionStorage'].forEach(function (name) {
    try { Object.defineProperty(window, name, { value: memoryStorage(), configurable: true }); } catch (e) { /* stays blocked by the server */ }
  });

  // What the page would hear back from the server, for the few calls whose answer the student sees. Nothing is
  // sent: the reply is made here, so the demo shows "Saved to your account", not "Offline".
  function hhmm() { var d = new Date(); return ('0' + d.getHours()).slice(-2) + ':' + ('0' + d.getMinutes()).slice(-2); }
  var demoReplies = {
    '/Student/SaveDraft': function () { return { ok: true, attempt: 1, savedAt: hhmm() }; }
  };
  window.fetch = function (input) {
    var path = new URL(typeof input === 'string' ? input : input.url, location.href).pathname;
    var reply = demoReplies[path];
    if (!reply) return Promise.reject(new TypeError('Not sent: this is a demo.'));
    return Promise.resolve(new Response(JSON.stringify(reply()), { status: 200, headers: { 'Content-Type': 'application/json' } }));
  };
  if (navigator.sendBeacon) navigator.sendBeacon = function () { return false; };
  XMLHttpRequest.prototype.send = function () {
    var xhr = this;
    window.setTimeout(function () { xhr.dispatchEvent(new Event('error')); }, 0);
  };
  window.open = function () { return null; };

  // The demo is left with Exit, never stopped by "Leave site? Changes you made may not be saved".
  var add = window.addEventListener;
  window.addEventListener = function (type) {
    if (type === 'beforeunload') return;
    return add.apply(this, arguments);
  };
  Object.defineProperty(window, 'onbeforeunload', { set: function () { }, get: function () { return null; }, configurable: true });

  window.StudentSimulatorDemo = true;
})();
