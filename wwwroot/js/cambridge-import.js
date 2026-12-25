// Import Cambridge Paper wizard: waits for a background reading, crops each question's figure out of the paper PDF
// (in the browser, once — the image is then stored and served like any other), lets the teacher change a part's
// syllabus topic with the same picker as the question form, and keeps the "Confirm N selected" count in step with
// the ticked rows. Everything here is progressive: without JavaScript the forms still post.
(function () {
  "use strict";
  const tr = (s, ...a) => window.t ? window.t(s, ...a) : s.replace(/\{(\d+)\}/g, (_, i) => a[i]);
  const token = () => document.querySelector('input[name="__RequestVerificationToken"]')?.value || "";

  // ── Dropping a PDF on the upload box: it fills the file input as if it had been chosen ─────────────────────────
  const drops = document.querySelectorAll("[data-drop]");
  const isPdf = f => f && (f.type === "application/pdf" || /\.pdf$/i.test(f.name));
  drops.forEach(zone => {
    const input = zone.querySelector('input[type="file"]'), note = zone.querySelector("[data-drop-note]");
    if (!input) return;
    const show = () => {
      const f = input.files && input.files[0];
      zone.classList.toggle("has-file", !!f);
      if (note) { note.className = "small mt-2 text-success"; note.textContent = f ? `Ready: ${f.name} (${(f.size / 1048576).toFixed(1)} MB)` : ""; }
    };
    input.addEventListener("change", show);
    let depth = 0;
    zone.addEventListener("dragenter", e => { e.preventDefault(); depth++; zone.classList.add("is-over"); });
    zone.addEventListener("dragover", e => { e.preventDefault(); if (e.dataTransfer) e.dataTransfer.dropEffect = "copy"; });
    zone.addEventListener("dragleave", () => { if (--depth <= 0) { depth = 0; zone.classList.remove("is-over"); } });
    zone.addEventListener("drop", e => {
      e.preventDefault(); depth = 0; zone.classList.remove("is-over");
      const files = e.dataTransfer && e.dataTransfer.files;
      const f = files && files[0];
      if (!isPdf(f) || files.length !== 1) {
        if (note) { note.className = "small mt-2 text-danger"; note.textContent = tr("Drop one PDF file."); }
        return;
      }
      const dt = new DataTransfer();
      dt.items.add(f);
      input.files = dt.files;
      input.dispatchEvent(new Event("change", { bubbles: true }));
    });
  });
  // A file dropped next to the box must not make the browser leave the page to open the PDF.
  if (drops.length) ["dragover", "drop"].forEach(t => window.addEventListener(t, e => { if (!e.target.closest?.("[data-drop]")) e.preventDefault(); }));

  // ── Uploading a PDF: the real upload progress, then the page the server answers with ──────────────────────────
  document.querySelectorAll("form[data-upload-form]").forEach(form => form.addEventListener("submit", e => {
    if (!window.XMLHttpRequest || !window.FormData || !form.checkValidity()) return;   // the plain form post still works
    e.preventDefault();
    const box = form.querySelector("[data-upload]"), bar = form.querySelector("[data-upload-bar]");
    const text = form.querySelector("[data-upload-text]"), meter = form.querySelector("[data-upload-progress]");
    form.querySelectorAll('button[type="submit"]').forEach(b => b.disabled = true);
    if (box) box.hidden = false;
    const xhr = new XMLHttpRequest();
    xhr.open("POST", form.action);
    xhr.setRequestHeader("X-Upload-Progress", "1");     // answered with the next page's address (see the controller)
    xhr.upload.addEventListener("progress", ev => {
      if (!ev.lengthComputable) return;
      const pct = Math.round(100 * ev.loaded / ev.total);
      if (bar) bar.style.width = pct + "%";
      if (meter) meter.setAttribute("aria-valuenow", String(pct));
      if (text) text.textContent = pct < 100
        ? tr("Uploading… {0}% ({1} of {2} MB)", pct, (ev.loaded / 1048576).toFixed(1), (ev.total / 1048576).toFixed(1))
        : tr("Uploaded — checking the file…");
    });
    xhr.addEventListener("load", () => {
      // The server answers with the step that follows; open it there. Anything else: post the form the plain way.
      let next = null;
      try { next = JSON.parse(xhr.responseText).redirect; } catch { /* not JSON */ }
      if (xhr.status >= 200 && xhr.status < 300 && typeof next === "string" && next.startsWith("/")) location.href = next;
      else form.submit();
    });
    xhr.addEventListener("error", () => form.submit());
    xhr.send(new FormData(form));
  }));

  // ── Waiting for a reading: progress, a game, and the result when it is ready ──────────────────────────────────
  const poll = document.querySelector("[data-poll]");
  if (poll) {
    const which = poll.dataset.poll;            // "paper" | "markScheme" | "topics"
    const url = `/CambridgeImport/${poll.dataset.import}/Status`;
    const steps = (poll.dataset.steps || "").split("|").filter(Boolean);
    let elapsed = Number(poll.dataset.elapsed || 0), estimate = Number(poll.dataset.estimate || 60), since = Date.now();
    const bar = poll.querySelector("[data-progress-bar]"), stepEl = poll.querySelector("[data-progress-step]");
    const timeEl = poll.querySelector("[data-progress-time]");
    const fmt = s => s < 60 ? tr("{0} s", Math.round(s)) : tr("{0} min {1} s", Math.floor(s / 60), String(Math.round(s % 60)).padStart(2, "0"));

    // Fills towards ~80% at the estimate and keeps creeping after it, never claiming 100% before the server does.
    const draw = () => {
      const t = elapsed + (Date.now() - since) / 1000, r = t / Math.max(estimate, 1);
      const pct = Math.min(97, Math.round(100 * (1 - Math.exp(-1.6 * r))));
      const fill = bar?.querySelector(".progress-bar");
      if (fill) fill.style.width = Math.max(2, pct) + "%";
      bar?.setAttribute("aria-valuenow", String(pct));
      document.querySelectorAll("[data-game-bar]").forEach(b => b.style.width = Math.max(2, pct) + "%");
      if (stepEl && steps.length) stepEl.textContent = steps[Math.min(steps.length - 1, Math.floor(Math.min(r, 0.999) * steps.length))] + "…";
      if (timeEl) timeEl.textContent = t < estimate
        ? tr("{0} so far · about {1} left", fmt(t), fmt(Math.max(5, estimate - t)))
        : tr("{0} so far · taking a little longer than usual, still working", fmt(t));
    };
    if (bar) { draw(); setInterval(draw, 1000); }

    // A game in a window while the reader works (waiting-game.js); the result never interrupts a game.
    const modalEl = document.getElementById("importGameModal");
    let modal = null, game = null, finished = false;
    if (modalEl && window.bootstrap && window.WaitingGame) {
      // The window is rendered inside the page card; Bootstrap puts its dark backdrop at the end of <body>, so left
      // where it is the window would sit under the backdrop (greyed out, nothing clickable). Move it to <body>.
      document.body.appendChild(modalEl);
      modal = new bootstrap.Modal(modalEl);
      game = WaitingGame.attach(modalEl.querySelector(".wg-board"), modalEl.querySelector(".wg-game-status"));
      document.querySelector("[data-play-game]")?.addEventListener("click", () => { game.newGame(); modal.show(); });
      modalEl.querySelector("[data-game-new]")?.addEventListener("click", () => game.restart());
      modalEl.querySelector("[data-game-result]")?.addEventListener("click", () => location.reload());
      modalEl.addEventListener("hidden.bs.modal", () => { game.stop(); if (finished) location.reload(); });
    } else document.querySelector("[data-play-game]")?.remove();

    const done = () => {
      finished = true;
      if (modal && modalEl.classList.contains("show")) {
        modalEl.querySelector("[data-game-done]")?.classList.remove("d-none");
        modalEl.querySelector("[data-game-result]")?.classList.remove("d-none");
        document.querySelectorAll("[data-game-bar]").forEach(b => b.style.width = "100%");
      } else location.reload();
    };
    const tick = async () => {
      try {
        const r = await fetch(url, { headers: { Accept: "application/json" }, cache: "no-store" });
        if (r.ok) {
          const s = await r.json();
          if (s[which] !== "Running" && s[which] !== "NotStarted") { done(); return; }
          if (s.timing) { elapsed = s.timing.elapsed; estimate = s.timing.estimate; since = Date.now(); }
        }
      } catch { /* offline for a moment: keep waiting */ }
      setTimeout(tick, 2000);
    };
    setTimeout(tick, 1500);
  }

  // ── Figures: crop from the paper once, then store ──────────────────────────────────────────────────────────────
  const crops = [...document.querySelectorAll("canvas[data-crop]")];
  if (crops.length && window.pdfjsLib) {
    pdfjsLib.GlobalWorkerOptions.workerSrc = "https://cdn.jsdelivr.net/npm/pdfjs-dist@3.11.174/build/pdf.worker.min.js";
    const doc = pdfjsLib.getDocument({ url: `/CambridgeImport/${crops[0].dataset.import}/File/paper`, withCredentials: true }).promise;
    crops.forEach(async canvas => {
      try {
        const { page: pageNo, box } = JSON.parse(canvas.dataset.box);
        const page = await (await doc).getPage(pageNo);
        const viewport = page.getViewport({ scale: 2.5 });
        const full = document.createElement("canvas");
        full.width = viewport.width; full.height = viewport.height;
        await page.render({ canvasContext: full.getContext("2d"), viewport }).promise;
        const [l, t, r, b] = box.map(v => Math.min(1, Math.max(0, Number(v))));
        const x = Math.floor(l * full.width), y = Math.floor(t * full.height);
        const w = Math.max(20, Math.ceil((r - l) * full.width)), h = Math.max(20, Math.ceil((b - t) * full.height));
        canvas.width = w; canvas.height = h;
        const ctx = canvas.getContext("2d");
        ctx.fillStyle = "#fff"; ctx.fillRect(0, 0, w, h);
        ctx.drawImage(full, x, y, w, h, 0, 0, w, h);
        const blob = await new Promise(res => canvas.toBlob(res, "image/png"));
        const fd = new FormData();
        fd.append("image", blob, `${canvas.dataset.key}.png`);
        fd.append("__RequestVerificationToken", token());
        await fetch(`/CambridgeImport/${canvas.dataset.import}/Figure/${canvas.dataset.key}`, { method: "POST", body: fd });
        canvas.dataset.stored = "1";
      } catch (e) {
        canvas.replaceWith(Object.assign(document.createElement("div"), {
          className: "small text-warning", textContent: tr("The figure could not be cut from the PDF; open the paper page to see it.")
        }));
      }
    });
  }

  // ── Topic: the question form's picker, opened on demand; choosing a topic saves it ─────────────────────────────
  document.querySelectorAll("[data-topic-form]").forEach(form => {
    const btn = form.querySelector("[data-change-topic]");
    const slot = form.querySelector("[data-picker-slot]");
    const root = form.querySelector("[data-syllabus-picker-lazy]");
    if (!btn || !slot || !root || !window.SyllabusPicker) return;
    const initial = root.dataset.value || "";
    btn.addEventListener("click", async () => {
      slot.hidden = false;
      btn.hidden = true;
      const picker = window.SyllabusPicker.mount(root);
      await picker.ready;
      root.addEventListener("syllabus-change", e => {
        if ((e.detail.topicId || "") !== initial) form.submit();
      });
      (root.querySelector("[data-sp-change]:not([hidden])") || root.querySelector("[data-sp-open]"))?.click();
      const field = root.closest("[data-sp-field]"); if (field) field.hidden = false;
    });
  });

  // ── Step 3: "Confirm N selected" follows the ticked rows ───────────────────────────────────────────────────────
  // The selection is kept for this import while the teacher switches tabs or opens a part (each is a new page), and
  // only for parts that can still be confirmed in one go. Parts selected but not on this tab are sent too.
  const bulk = document.getElementById("confirmSelected");
  const bulkForm = document.getElementById("bulkForm");
  if (bulk && bulkForm) {
    const key = `ci-selected-${bulkForm.dataset.import}`;
    const matchable = new Set((bulkForm.dataset.matchable || "").split(",").filter(Boolean));
    const load = () => { try { return new Set(JSON.parse(sessionStorage.getItem(key) || "[]").filter(id => matchable.has(id))); } catch { return new Set(); } };
    const save = s => { try { sessionStorage.setItem(key, JSON.stringify([...s])); } catch { /* private mode: this page only */ } };
    let chosen = load();
    const boxes = [...document.querySelectorAll("input[data-bulk]")];
    const all = document.getElementById("selectAllMatched");
    const groups = [...document.querySelectorAll("input[data-bulk-group]")];
    const inGroup = g => boxes.filter(b => b.closest("tr")?.dataset.q === g.dataset.bulkGroup);
    const update = () => {
      boxes.forEach(b => { if (b.checked) chosen.add(b.value); else chosen.delete(b.value); });
      save(chosen);
      bulk.disabled = chosen.size === 0;
      bulk.querySelector("[data-count]").textContent = chosen.size;
      if (all) all.checked = boxes.length > 0 && boxes.every(b => b.checked);
      groups.forEach(g => {
        const mine = inGroup(g), n = mine.filter(b => b.checked).length;
        g.checked = mine.length > 0 && n === mine.length;
        g.indeterminate = n > 0 && n < mine.length;
      });
    };
    // A box ticked before this script ran (a quick click while the page was still loading) stays ticked.
    if (all?.checked) boxes.forEach(b => b.checked = true);
    groups.filter(g => g.checked).forEach(g => inGroup(g).forEach(b => b.checked = true));
    boxes.forEach(b => { b.checked = b.checked || chosen.has(b.value); b.addEventListener("change", update); });
    all?.addEventListener("change", e => { boxes.forEach(b => b.checked = e.target.checked); update(); });
    // A question's checkbox selects all its matched parts at once.
    groups.forEach(g => g.addEventListener("change", () => { inGroup(g).forEach(b => b.checked = g.checked); update(); }));
    update();
    bulkForm.addEventListener("submit", () => {
      const onPage = new Set(boxes.map(b => b.value));
      chosen.forEach(id => {
        if (onPage.has(id)) return;
        const input = document.createElement("input");
        input.type = "hidden"; input.name = "partIds"; input.value = id;
        bulkForm.appendChild(input);
      });
      try { sessionStorage.removeItem(key); } catch { }
    });
  }

  // The question tree: fold a question's parts away and back.
  document.querySelectorAll("[data-q-toggle]").forEach(btn => btn.addEventListener("click", () => {
    const open = btn.getAttribute("aria-expanded") !== "true";
    btn.setAttribute("aria-expanded", String(open));
    document.querySelectorAll(`#partList tr.ci-q-part[data-q="${btn.dataset.qToggle}"]`).forEach(tr => tr.hidden = !open);
  }));

  // Back to the list on a phone: return to the row the teacher came from.
  const selected = document.querySelector("tr.is-selected");
  if (selected && window.matchMedia("(min-width: 992px)").matches) selected.scrollIntoView({ block: "nearest" });
  // After the page (and the theme's own scripts) have settled, so nothing takes the focus back.
  if (location.hash.startsWith("#row-"))
    window.addEventListener("load", () => setTimeout(() => {
      const link = document.getElementById(location.hash.slice(1))?.querySelector("a");
      link?.focus();
      link?.scrollIntoView({ block: "center" });
    }, 50));

  // Saving: one press only (a second click would post the same parts again; the server ignores it anyway).
  document.querySelectorAll("form[data-once]").forEach(f => f.addEventListener("submit", () => {
    f.querySelectorAll("button[type=submit]").forEach(b => { b.disabled = true; });
  }));
})();
