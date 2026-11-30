// A* Math — saving a student's progress through a chapter.
//
//   * One request at a time from a page: a newer save waits for the one in flight, so the server never sees this
//     page's saves out of order. Each save carries this page's id and a growing number; the server ignores a number it
//     has already stored (a retry of the same save, or one that arrives late).
//   * "Saved" is shown only when the server has confirmed the latest change; until then "Saving…"; after a failure
//     "Couldn't save · Retry". A failed save is tried again on Retry, when the browser is back online, and after a pause.
//   * Saves happen when the student moves to another slide or completes something ("now"). Other changes (a slider,
//     typing) only mark the progress as changed and are sent after a short pause or with the next save — never one
//     request per movement.
//   * Nothing is kept in the browser's storage: the server is the only copy, per signed-in student. A page opened by
//     another account in the same browser is refused by the server (409) and says so.
(function () {
  "use strict";

  function newId() {
    if (window.crypto && crypto.randomUUID) return crypto.randomUUID();
    return "xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx".replace(/[xy]/g, c => {
      const r = Math.random() * 16 | 0;
      return (c === "x" ? r : (r & 3 | 8)).toString(16);
    });
  }

  /**
   * @param {object} o
   * @param {string} o.url        POST address
   * @param {string} o.userId     the student the page was opened for
   * @param {string} o.token      anti-forgery token
   * @param {boolean} o.readOnly  preview: nothing is saved
   * @param {() => {slide: string, state: object}} o.snapshot  what to save
   * @param {(status: string, detail?: object) => void} o.onStatus  idle | saving | saved | error | conflict | preview
   */
  function AMathProgress(o) {
    const session = newId();
    const softDelay = o.softDelay ?? 2500, retryDelay = o.retryDelay ?? 15000;
    let sequence = 0, confirmed = 0, dirty = false, inFlight = null, softTimer = 0, retryTimer = 0, stopped = false;
    let lastStatus = o.readOnly ? "preview" : "idle";
    const status = (s, detail) => { lastStatus = s; o.onStatus(s, detail || {}); };
    status(lastStatus);

    function body() {
      const snap = o.snapshot();
      return JSON.stringify({ userId: o.userId, sessionId: session, sequence: ++sequence, slide: snap.slide, state: snap.state });
    }

    async function send(keepalive) {
      if (o.readOnly || stopped) return;
      if (inFlight) { dirty = true; return inFlight; }                 // sent again once the current one returns
      clearTimeout(softTimer); clearTimeout(retryTimer);
      dirty = false;
      const payload = body(), number = sequence;
      status("saving");
      inFlight = (async () => {
        let response = null;
        try {
          response = await fetch(o.url, {
            method: "POST", credentials: "same-origin", keepalive: !!keepalive,
            headers: { "Content-Type": "application/json", "Accept": "application/json", "X-CSRF-TOKEN": o.token },
            body: payload
          });
        } catch (e) { response = null; }
        inFlight = null;
        if (response && response.ok) {
          let data = {};
          try { data = await response.json(); } catch (e) { /* the save itself is confirmed by the status */ }
          confirmed = Math.max(confirmed, number);
          if (dirty) return send();                                    // something changed meanwhile
          status("saved", data);
          return;
        }
        if (response && response.status === 409) {
          stopped = true;
          status("conflict");
          return;
        }
        dirty = true;                                                   // keep it: tried again later
        status("error", { code: response ? response.status : 0 });
        if (!response || response.status >= 500 || response.status === 429)
          retryTimer = setTimeout(() => send(), retryDelay);
      })();
      return inFlight;
    }

    window.addEventListener("online", () => { if (dirty && !inFlight) send(); });
    // Leaving the page: send what is not saved yet.
    const leave = () => { if (dirty && !inFlight && !o.readOnly && !stopped) send(true); };
    window.addEventListener("pagehide", leave);
    document.addEventListener("visibilitychange", () => { if (document.visibilityState === "hidden") leave(); });

    return {
      /** "now": a slide change or something completed; "soft": any other change. */
      changed(kind) {
        if (o.readOnly || stopped) return;
        dirty = true;
        if (kind === "now") return send();
        clearTimeout(softTimer);
        softTimer = setTimeout(() => send(), softDelay);
      },
      retry: () => send(),
      get status() { return lastStatus; },
      get pending() { return dirty || !!inFlight; },
      get confirmed() { return confirmed; }
    };
  }

  window.AMathProgress = AMathProgress;
})();
