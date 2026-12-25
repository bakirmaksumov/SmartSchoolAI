/* ═══════════════════════════════════════════════════════════════════════════
   handwriting.js – Photo-solution flow for a single question.
   Two passes: AnalyzeHandwritten (OCR) → student edits → SubmitHandwritten (grade).
   Self-contained module; all DOM ids are prefixed "hw" to avoid collisions.
   ═══════════════════════════════════════════════════════════════════════════ */

(function () {
  'use strict';

  // tr('Step {0}:', 2): the text in the user's language (window.t, set by the layout), English otherwise.
  function tr(s) { var a = arguments; return window.t ? window.t.apply(null, a) : String(s).replace(/\{(\d+)\}/g, function (m, i) { return a[+i + 1]; }); }
  var isEnglish = (document.documentElement.lang || 'en') === 'en';

  // ── State ──────────────────────────────────────────────────────────────────
  let assignmentId  = '';
  let questionIndex = 0;
  let imagePaths    = [];        // page paths returned by AnalyzeHandwritten, replayed to SubmitHandwritten
  let files         = [];        // selected image files (one or more pages of the solution), already cropped
  let stream        = null;      // active webcam MediaStream
  let modal         = null;      // bootstrap.Modal instance
  let progressTimer = null;      // estimated-progress ticker while the AI works
  let cropQueue     = [];        // files picked/captured but not yet through the crop stage
  let cropQueueTotal = 0;        // for the "page N of M" label, reset per batch
  let cropper       = null;      // active Cropper.js instance for the crop stage
  let cropImageUrl  = null;      // object URL behind #hwCropImage's current src, revoked once done with it
  let waitGame      = null;      // tic-tac-toe played during the AI wait, or null if unavailable
  // Bumped whenever the dialog is closed or the photo is replaced. A response that started in an earlier
  // session (an older OCR or grading call) is dropped for the dialog instead of drawing into the new one.
  let generation    = 0;

  const $ = (id) => document.getElementById(id);

  document.addEventListener('DOMContentLoaded', function () {
    const modalEl = $('hwModal');
    if (!modalEl) return;       // page has no handwriting UI

    modal = new bootstrap.Modal(modalEl);
    modalEl.addEventListener('hidden.bs.modal', resetModal);

    // A game to play while OCR and grading run. Unlike the typed-answer flow, this
    // wait already lives in a modal, so the game is embedded in the loading stage
    // rather than opening a second modal on top.
    if (window.WaitingGame && $('hwWaitBoard')) {
      waitGame = WaitingGame.attach($('hwWaitBoard'), $('hwWaitStatus'));
      $('hwWaitNewGame').addEventListener('click', function () { waitGame.restart(); });
    }

    bindOpenButtons();
    bindTabs();
    bindFilePicker();
    bindWebcam();
    bindActions();
  });

  // ── Open / reset ────────────────────────────────────────────────────────────
  function bindOpenButtons() {
    document.querySelectorAll('[data-hw-open]').forEach(function (btn) {
      btn.addEventListener('click', function () {
        assignmentId  = $('assignmentId').value;
        questionIndex = parseInt(this.dataset.qindex, 10);
        showQuestion(this.dataset.qtitle || '');

        // Restore a saved draft so the student never has to re-analyze.
        var draft = loadDraft();
        if (draft && draft.imagePaths && draft.imagePaths.length > 0) {
          imagePaths = draft.imagePaths;
          renderEditableSteps(draft.steps || []);
          showStage('edit');
        } else {
          showStage('upload');
        }

        modal.show();
      });
    });
  }

  function resetModal() {
    generation++;
    // Closed after submitting → the work is saved server-side, drop the draft.
    // Closed mid-edit → keep the recognized steps (with any edits) as a draft.
    var resultsVisible = !$('hwStage-results').classList.contains('d-none');
    if (resultsVisible) clearDraft();
    else                saveDraft();

    stopProgress();
    stopCamera();
    destroyCropper();
    imagePaths = [];
    files = [];
    cropQueue = [];
    $('hwFileInput').value = '';
    renderPreviews();
    $('hwStepsList').innerHTML = '';
    $('hwResults').innerHTML = '';
    $('hwAnalyzeBtn').disabled = true;
    switchTab('file');
  }

  /** Shows exactly one stage: 'upload' | 'crop' | 'loading' | 'edit' | 'results'. */
  function showStage(stage) {
    // Leaving the wait ends the game, so no pending move can show up in the next round.
    if (stage !== 'loading' && waitGame) waitGame.stop();
    ['upload', 'crop', 'loading', 'edit', 'results'].forEach(function (s) {
      $('hwStage-' + s).classList.toggle('d-none', s !== stage);
    });
    if (stage === 'edit') {
      const inputs = document.querySelectorAll('#hwStepsList .hw-step-input');
      const holder = $('hwInsertEdit');
      if (holder) holder.replaceChildren(insertOffer(inputs.length ? inputs[inputs.length - 1].value : ''));
    }
  }

  /**
   * The reading never replaces what the student typed. When the answer box of this question is still empty, the
   * last line of the working is offered with "Insert into answer": the student decides whether it goes in.
   * Returns an empty fragment when there is nothing to offer.
   */
  function insertOffer(lastLine) {
    const box = document.querySelector('math-field[data-qkey="q_' + questionIndex + '"]');
    const line = String(lastLine || '').trim();
    const el = document.createDocumentFragment();
    if (!box || !line || String(box.value || '').trim()) return el;
    const div = document.createElement('div');
    div.className = 'hw-insert-offer border rounded p-2 mt-2 mb-2 small';
    div.innerHTML =
      '<div class="text-muted mb-1">' + tr('Your answer box is empty. The last line of your working reads:') + '</div>' +
      '<div class="mb-2" data-hw-insert-text>' + escapeHtml(readable(line).text) + '</div>' +
      '<button type="button" class="btn btn-sm btn-outline-primary" data-hw-insert>' +
        '<i class="bx bx-down-arrow-alt me-1"></i>' + tr('Insert into answer') + '</button>';
    div.querySelector('[data-hw-insert]').addEventListener('click', function () {
      if (String(box.value || '').trim()) { div.remove(); return; }   // typed meanwhile: what the student typed stays
      box.value = line.replace(/^[$]+|[$]+$/g, '').trim();
      box.dispatchEvent(new Event('input', { bubbles: true }));
      div.innerHTML = '<span class="text-success"><i class="bx bx-check me-1"></i>' + tr('Inserted into your answer.') + '</span>';
    });
    el.appendChild(div);
    return el;
  }

  // ── Estimated progress ───────────────────────────────────────────────────
  // The AI request is opaque (no real progress events), so we show an estimate:
  // the bar eases toward ~92% over the typical duration and snaps to 100% when
  // the response arrives. An elapsed-seconds counter tells the student it's alive.

  function setProgress(value) {
    var r = Math.min(100, Math.max(0, Math.round(value)));
    var bar = $('hwProgressBar'), pct = $('hwProgressPct');
    if (bar) { bar.style.width = r + '%'; bar.setAttribute('aria-valuenow', r); }
    if (pct) pct.textContent = r + '%';
  }

  function startProgress(label) {
    stopProgress();
    var lbl = $('hwProgressLabel');
    if (lbl && label) lbl.textContent = label;

    if (waitGame) waitGame.newGame();   // fresh board for this wait

    const start = Date.now();
    let value = 0;
    setProgress(0);
    if ($('hwProgressElapsed')) $('hwProgressElapsed').textContent = '0s';

    progressTimer = setInterval(function () {
      const elapsed = (Date.now() - start) / 1000;
      // Decelerating ease toward 92% (≈18s time constant).
      const target = 92 * (1 - Math.exp(-elapsed / 18));
      value = Math.max(value, target);
      setProgress(value);
      if ($('hwProgressElapsed')) $('hwProgressElapsed').textContent = Math.floor(elapsed) + 's';
    }, 200);
  }

  function stopProgress() {
    if (progressTimer) { clearInterval(progressTimer); progressTimer = null; }
  }

  function finishProgress() {
    stopProgress();
    setProgress(100);
  }

  // ── OCR draft (localStorage) ─────────────────────────────────────────────
  // Recognized steps cost an AI call, so they are kept as a per-question draft
  // until submitted. An accidental modal close, page reload, or closing the
  // browser and coming back later all restore them instead of forcing the
  // student to re-upload and pay for OCR again.
  //
  // localStorage, not sessionStorage: sessionStorage is wiped the moment the
  // browser itself closes, not just the tab — exactly when losing a paid-for
  // OCR result is most costly. The uploaded photos this draft references stay
  // on the server regardless of how long the draft sits unsubmitted, so there's
  // no staleness risk in keeping it around longer.

  function draftKey() {
    return 'hwDraft:' + assignmentId + ':' + questionIndex;
  }

  function saveDraft() {
    var steps = collectSteps();
    if (imagePaths.length === 0 || steps.length === 0) return;
    try {
      localStorage.setItem(draftKey(), JSON.stringify({ imagePaths: imagePaths, steps: steps }));
    } catch (e) { /* storage unavailable — draft is best-effort */ }
  }

  function loadDraft() {
    try {
      var raw = localStorage.getItem(draftKey());
      return raw ? JSON.parse(raw) : null;
    } catch (e) { return null; }
  }

  function clearDraft(qi) {
    const key = 'hwDraft:' + assignmentId + ':' + (qi === undefined ? questionIndex : qi);
    try { localStorage.removeItem(key); } catch (e) { /* ignore */ }
  }

  // ── Upload tabs ─────────────────────────────────────────────────────────────
  function bindTabs() {
    document.querySelectorAll('[data-hw-tab]').forEach(function (btn) {
      btn.addEventListener('click', function () { switchTab(this.dataset.hwTab); });
    });
  }

  function switchTab(tab) {
    document.querySelectorAll('[data-hw-tab]').forEach(function (b) {
      b.classList.toggle('active', b.dataset.hwTab === tab);
    });
    $('hwPanel-file').classList.toggle('d-none', tab !== 'file');
    $('hwPanel-webcam').classList.toggle('d-none', tab !== 'webcam');
    if (tab !== 'webcam') stopCamera();
  }

  // ── File picker ───────────────────────────────────────────────────────────--
  function bindFilePicker() {
    const dropZone = $('hwDropZone');
    const input    = $('hwFileInput');

    dropZone.addEventListener('click', function () { input.click(); });
    input.addEventListener('change', function () {
      addFiles(input.files);
      input.value = '';   // allow re-picking the same file / adding more pages
    });

    ['dragover', 'dragleave', 'drop'].forEach(function (evt) {
      dropZone.addEventListener(evt, function (e) {
        e.preventDefault();
        dropZone.classList.toggle('dragover', evt === 'dragover');
        if (evt === 'drop' && e.dataTransfer.files.length) addFiles(e.dataTransfer.files);
      });
    });
  }

  /**
   * Queues newly picked/captured images for cropping (dedupes by name+size)
   * and starts the crop stage — a photo never reaches OCR uncropped. The
   * queue, not `files` directly, is what grows here; each entry moves into
   * `files` only once the student confirms a crop or explicitly skips it.
   */
  function addFiles(fileList) {
    const before = cropQueue.length + files.length;
    if (window.QuizChecks && fileList && fileList.length) {
      generation++;                               // an older OCR/grading response must not land on the new photo
      QuizChecks.invalidateWork(questionIndex);   // and the old photo's verdict no longer applies
    }
    Array.from(fileList).forEach(function (f) {
      if (!f.type.startsWith('image/')) return;
      const dup = files.some(function (x) { return x.name === f.name && x.size === f.size; })
               || cropQueue.some(function (x) { return x.name === f.name && x.size === f.size; });
      if (!dup) cropQueue.push(f);
    });
    if (cropQueue.length + files.length === before) return;   // nothing new (all dupes)

    cropQueueTotal = cropQueue.length + files.length;
    if (!cropper) processCropQueue();   // a crop already in progress will get to it
  }

  function removeFile(index) {
    files.splice(index, 1);
    renderPreviews();
  }

  // ── Crop stage ────────────────────────────────────────────────────────────
  // One photo at a time: load it into Cropper.js, let the student drag the
  // crop box, then either "Crop & continue" (cropped canvas → new File) or
  // "Use full photo" (original File, unchanged) — either way the file only
  // reaches `files[]`, and later OCR, after this stage has been shown once.
  function processCropQueue() {
    if (cropQueue.length === 0) {
      showStage('upload');
      renderPreviews();
      return;
    }

    const file = cropQueue[0];
    const img  = $('hwCropImage');

    $('hwCropPageNum').textContent = String(cropQueueTotal - cropQueue.length + 1);
    $('hwCropPageTotal').textContent = String(cropQueueTotal);

    destroyCropper();
    // The object URL is revoked in advanceCropQueue(), once this photo's crop
    // is confirmed — not here on load. Cropper.js reads the image via its own
    // async fetch of this same `src` to build the crop canvas; revoking the
    // URL right after `onload` (safe for a plain <img>, which only needs it
    // for one synchronous decode) invalidated it before that fetch ran, and
    // the crop stage silently never appeared.
    cropImageUrl = URL.createObjectURL(file);
    img.src = cropImageUrl;
    img.onload = function () {
      if (typeof Cropper === 'undefined') {
        // Library failed to load (offline, blocked CDN) — don't strand the
        // student on a dead screen; fall back to using the photo uncropped.
        useFullPhoto();
        return;
      }
      cropper = new Cropper(img, { viewMode: 1, autoCropArea: 1, background: false });
    };

    showStage('crop');
  }

  function destroyCropper() {
    if (cropper) { cropper.destroy(); cropper = null; }
    if (cropImageUrl) { URL.revokeObjectURL(cropImageUrl); cropImageUrl = null; }
  }

  function confirmCrop() {
    if (!cropper) { useFullPhoto(); return; }
    const file = cropQueue[0];

    cropper.getCroppedCanvas().toBlob(function (blob) {
      if (!blob) { useFullPhoto(); return; }
      files.push(new File([blob], file.name, { type: blob.type || file.type }));
      advanceCropQueue();
    }, file.type || 'image/png');
  }

  function useFullPhoto() {
    const file = cropQueue[0];
    if (file) files.push(file);
    advanceCropQueue();
  }

  function advanceCropQueue() {
    destroyCropper();
    cropQueue.shift();
    processCropQueue();
  }

  /** Renders a thumbnail (with page number + remove button) for every selected file. */
  function renderPreviews() {
    const wrap = $('hwPreview');
    if (!wrap) return;
    wrap.innerHTML = '';
    wrap.classList.toggle('d-none', files.length === 0);

    files.forEach(function (file, i) {
      const url  = URL.createObjectURL(file);
      const cell = document.createElement('div');
      cell.className = 'hw-thumb';
      cell.innerHTML =
        '<img alt="' + tr('page {0}', i + 1) + '" />' +
        '<span class="hw-thumb-page">' + (i + 1) + '</span>' +
        '<button type="button" class="hw-thumb-del" title="' + tr('Remove') + '">&times;</button>';
      const img = cell.querySelector('img');
      img.src = url;
      img.onload = function () {
        URL.revokeObjectURL(url);
        // A small picture (a screenshot, a photo sent through a messenger) loses the signs and indices.
        if (img.naturalWidth * img.naturalHeight < SMALL_PHOTO_PIXELS) {
          cell.classList.add('border', 'border-warning');
          img.title = tr('This photo is small, so the writing may be read wrongly. Take a closer, sharper photo.');
          showSmallPhotoWarning(wrap);
        }
      };
      cell.querySelector('.hw-thumb-del').addEventListener('click', function () { removeFile(i); });
      wrap.appendChild(cell);
    });

    const warn = $('hwSmallPhoto');
    if (warn) warn.remove();
    $('hwAnalyzeBtn').disabled = files.length === 0;
  }

  const SMALL_PHOTO_PIXELS = 400000;   // about 630 × 630

  function showSmallPhotoWarning(wrap) {
    if ($('hwSmallPhoto')) return;
    const warn = document.createElement('div');
    warn.id = 'hwSmallPhoto';
    warn.className = 'alert alert-warning small py-2 mt-2 mb-0';
    warn.textContent = tr('This photo is small, so the writing may be read wrongly. Take a closer, sharper photo.');
    wrap.insertAdjacentElement('afterend', warn);
  }

  // ── Webcam (scoped) ───────────────────────────────────────────────────────--
  function bindWebcam() {
    $('hwCamStart').addEventListener('click', startCamera);
    $('hwCamCapture').addEventListener('click', captureFrame);
    window.addEventListener('beforeunload', stopCamera);
  }

  async function startCamera() {
    try {
      stream = await navigator.mediaDevices.getUserMedia({
        video: { facingMode: 'environment' }, audio: false
      });
      const video = $('hwVideo');
      video.srcObject = stream;
      await video.play();
      video.classList.remove('d-none');
      $('hwCamPlaceholder').classList.add('d-none');
      $('hwCamStart').classList.add('d-none');
      $('hwCamCapture').classList.remove('d-none');
    } catch (err) {
      alert(tr('Could not access camera: {0}', err.message || err.name));
    }
  }

  function captureFrame() {
    const video  = $('hwVideo');
    const canvas = $('hwCanvas');
    canvas.width  = video.videoWidth;
    canvas.height = video.videoHeight;
    canvas.getContext('2d').drawImage(video, 0, 0);

    canvas.toBlob(function (blob) {
      const file = new File([blob], 'capture-' + Date.now() + '.png', { type: 'image/png' });
      addFiles([file]);
      stopCamera();
      switchTab('file');
    }, 'image/png');
  }

  function stopCamera() {
    if (stream) {
      stream.getTracks().forEach(function (t) { t.stop(); });
      stream = null;
    }
    const video = $('hwVideo');
    if (video) video.classList.add('d-none');
    const placeholder = $('hwCamPlaceholder');
    if (placeholder) placeholder.classList.remove('d-none');
    const start = $('hwCamStart');
    const cap   = $('hwCamCapture');
    if (start) start.classList.remove('d-none');
    if (cap)   cap.classList.add('d-none');
  }

  // ── Actions: analyze / submit ─────────────────────────────────────────────--
  function bindActions() {
    $('hwAnalyzeBtn').addEventListener('click', analyze);
    $('hwAddStepBtn').addEventListener('click', function () { addStepRow(stepCount() + 1, ''); });
    $('hwSubmitBtn').addEventListener('click', submit);
    $('hwCropConfirmBtn').addEventListener('click', confirmCrop);
    $('hwCropUseFullBtn').addEventListener('click', useFullPhoto);
  }

  function token() {
    const el = document.querySelector('input[name="__RequestVerificationToken"]');
    return el ? el.value : '';
  }

  async function analyze() {
    if (files.length === 0) return;

    const gen = generation;
    const uploadQi = questionIndex;
    showStage('loading');
    startProgress(tr('AI is reading your solution…'));
    if (window.PhotoStatus) PhotoStatus.uploading(uploadQi);

    const fd = new FormData();
    fd.append('assignmentId', assignmentId);
    fd.append('questionIndex', questionIndex);
    files.forEach(function (f) { fd.append('images', f); });
    fd.append('__RequestVerificationToken', token());

    try {
      const res  = await fetch('/Student/AnalyzeHandwritten', { method: 'POST', body: fd });
      const data = await res.json();
      if (gen !== generation) return;   // the dialog was closed or the photo replaced meanwhile
      if (!data.success) throw new Error(data.error || tr('Analysis failed.'));

      finishProgress();
      imagePaths = data.imagePaths || [];
      if (window.PhotoStatus) PhotoStatus.uploaded(uploadQi);
      renderEditableSteps(data.steps || []);
      saveDraft();   // recognized steps cost an AI call — persist immediately
      showStage('edit');
    } catch (err) {
      // A lost connection lands here too: the error stays next to the question with a way to try again.
      const message = (err && err.name === 'TypeError') ? tr('The upload was interrupted — check your connection.') : err.message;
      if (window.PhotoStatus) PhotoStatus.failed(uploadQi, message);
      if (gen !== generation) return;
      stopProgress();
      alert(message);
      showStage('upload');
    }
  }

  async function submit() {
    const steps = collectSteps();
    if (steps.length === 0) { alert(tr('Please add at least one step.')); return; }

    const gen = generation;
    const qi  = questionIndex;
    const photoKey = imagePaths.join('|');   // identifies which photo this verdict is about
    const savedPaths = imagePaths.slice();
    showStage('loading');
    if (window.PhotoStatus && savedPaths.length) PhotoStatus.saving(qi);
    startProgress(tr('AI is checking your steps…'));

    const fd = new URLSearchParams();   // text only: a plain form, never FormData (a firewall's file filter blocks it as an upload)
    fd.append('assignmentId', assignmentId);
    fd.append('questionIndex', questionIndex);
    fd.append('imagePathsJson', JSON.stringify(imagePaths));
    fd.append('stepsJson', JSON.stringify(steps));
    if (window.QuizChecks) fd.append('selectedAnswer', QuizChecks.selectedAnswer(qi));
    fd.append('__RequestVerificationToken', token());

    try {
      const res  = await fetch('/Student/SubmitHandwritten', { method: 'POST', body: fd });
      const data = await res.json();
      if (!data.success) throw new Error(data.error || tr('Evaluation failed.'));

      // Grading runs in the background now (several AI calls); poll until it's done.
      // The local progress ticker keeps the bar moving; the poll decides completion.
      pollGrading(data.jobId, qi, gen, photoKey);
    } catch (err) {
      if (window.PhotoStatus && savedPaths.length)
        PhotoStatus.failed(qi, (err && err.name === 'TypeError') ? tr('The connection was lost before the photo was saved.') : err.message);
      if (gen !== generation) return;
      stopProgress();
      alert(err.message);
      showStage('edit');
    }
  }

  // Polls the background grading job for a photo/typed-step submission and shows
  // the result when it lands. Shared by the handwritten and (future) typed paths.
  function pollGrading(jobId, qi, gen, token) {
    if (!window.GradePoll) { stopProgress(); alert(tr('Could not start grading.')); showStage('edit'); return; }
    GradePoll.start(jobId, {
      onDone: function (result) {
        clearDraft(qi);   // evaluated and saved server-side — that question's draft is done
        var photoPaths = (token || '').indexOf('/uploads/') >= 0 ? token.split('|') : [];
        if (window.PhotoStatus && photoPaths.length) PhotoStatus.saved(qi, photoPaths);
        // The verdict belongs to the question it was started for, whichever question the dialog shows now.
        if (window.QuizChecks) QuizChecks.recordWork(qi, 'photo', token, result);
        else markAnswered(qi);

        if (gen !== generation || qi !== questionIndex) return;   // the dialog moved on: do not draw into it
        finishProgress();
        renderResults(result);
        showStage('results');
      },
      onError: function (msg) {
        // The marking did not finish, but the server kept the photo with the question ("Your work is saved").
        var keptPaths = (token || '').indexOf('/uploads/') >= 0 ? token.split('|') : [];
        if (window.PhotoStatus && keptPaths.length) {
          if (/work is saved/i.test(msg || '')) PhotoStatus.saved(qi, keptPaths, tr('marking will finish later'));
          else PhotoStatus.failed(qi, msg);
        }
        if (gen !== generation) return;
        stopProgress();
        alert(msg);
        showStage('edit');
      }
    });
  }

  // ── Readable maths ─────────────────────────────────────────────────────────
  // The question and the OCR steps arrive as LaTeX ("$y_{1,2} = \\pm 2$"). They are shown as
  // readable text; notation that cannot be converted reliably is left as written and
  // shown formatted, never guessed at.
  function readable(str) { return MathText.inline(str); }

  function showQuestion(title) {
    var q = readable(title), box = $('hwQuestionTitle');
    box.textContent = q.text;
    if (q.hasComplex && typeof renderMathInElement === 'function') {
      renderMathInElement(box, {
        delimiters: [{ left: '$$', right: '$$', display: true }, { left: '$', right: '$', display: false },
                     { left: '\\(', right: '\\)', display: false }, { left: '\\[', right: '\\]', display: true }],
        throwOnError: false
      });
    }
  }

  // ── Editable steps ────────────────────────────────────────────────────────--
  function renderEditableSteps(steps) {
    $('hwStepsList').innerHTML = '';
    if (steps.length === 0) { addStepRow(1, ''); return; }
    steps.forEach(function (s) { addStepRow(s.number, s.text); });
  }

  function addStepRow(number, text) {
    const row = document.createElement('div');
    row.className = 'hw-step-row';
    row.innerHTML =
      '<span class="hw-step-num"></span>' +
      '<input type="text" class="form-control hw-step-input" />' +
      '<button type="button" class="btn btn-sm btn-outline-danger hw-step-del"><i class="bx bx-trash"></i></button>';
    row.querySelector('.hw-step-num').textContent = number;

    var input = row.querySelector('.hw-step-input');
    input.spellcheck = false;
    var shown = readable(text || '');
    if (!shown.hasComplex) {
      // Edited as readable text. The untouched original (the maths as recognized) is what
      // is submitted while the text is unchanged, so no meaning is lost to the conversion.
      input.value = shown.text;
      row.dataset.original = text || '';
      row.dataset.display  = shown.text;
    } else {
      // Not safely convertible: keep the source as written and show it formatted underneath.
      input.value = text || '';
      row.dataset.original = text || '';
      var note = document.createElement('div');
      note.className = 'hw-step-preview';
      row.appendChild(note);
      var refresh = function () {
        note.textContent = input.value;
        if (typeof renderMathInElement === 'function') {
          note.textContent = '$' + input.value.replace(/^\$+|\$+$/g, '') + '$';
          renderMathInElement(note, { delimiters: [{ left: '$', right: '$', display: false }], throwOnError: false });
        }
      };
      refresh();
      input.addEventListener('input', refresh);
    }
    row.querySelector('.hw-step-del').addEventListener('click', function () {
      row.remove();
      renumberSteps();
    });
    $('hwStepsList').appendChild(row);
  }

  function renumberSteps() {
    document.querySelectorAll('#hwStepsList .hw-step-row').forEach(function (row, i) {
      row.querySelector('.hw-step-num').textContent = i + 1;
    });
  }

  function stepCount() {
    return document.querySelectorAll('#hwStepsList .hw-step-row').length;
  }

  function collectSteps() {
    const steps = [];
    document.querySelectorAll('#hwStepsList .hw-step-row').forEach(function (row, i) {
      let text = row.querySelector('.hw-step-input').value.trim();
      // Unchanged readable text goes back out as the original maths; an edit goes out as typed.
      if (text && row.dataset.display !== undefined && text === row.dataset.display) {
        text = row.dataset.original;
      }
      if (text) steps.push({ number: i + 1, text: text });
    });
    return steps;
  }

  // ── Results ───────────────────────────────────────────────────────────────--
  function renderResults(data) {
    const wrap = $('hwResults');
    const correct = (data.overall || '').toLowerCase() === 'correct';
    const partial = (data.overall || '').toLowerCase() === 'partial';

    // Just this question's verdict and its marks — data.score is the whole assignment's running
    // percentage (recomputed after every question), not this one's, so it's left
    // out here; showing it next to a single question's result read as if it were
    // that question's own score.
    const fmt = function (n) { return String(Math.round(n * 100) / 100); };
    const marks = (typeof data.marks === 'number' && typeof data.maxMarks === 'number')
      ? ' <span class="fw-normal hw-marks">· ' + (isEnglish
          ? fmt(data.marks) + ' of ' + fmt(data.maxMarks) + ' mark' + (data.maxMarks === 1 ? '' : 's')
          : tr('{0} of {1} marks', fmt(data.marks), fmt(data.maxMarks))) + '</span>'
      : '';
    let html =
      '<div class="alert alert-' + (correct ? 'success' : 'warning') + ' py-2 px-3">' +
        '<strong>' + (correct ? '✅ ' + tr('Correct') : partial ? '◐ ' + tr('Partly correct') : '❌ ' + tr('Not correct')) + marks + '</strong>' +
        (data.summary ? '<div class="small mt-1">' + escapeHtml(readable(data.summary).text) + '</div>' : '') +
      '</div>';

    let firstMistake = true;
    (data.steps || []).forEach(function (s) {
      const ok = (s.status || '').toLowerCase() === 'correct';
      // The reason sits directly under the step as ordinary text, so it reads on a phone;
      // the first wrong step is marked as the place to start.
      const badge = (!ok && firstMistake) ? ' <span class="badge bg-label-danger hw-first-mistake">' + tr('First mistake') + '</span>' : '';
      if (!ok) firstMistake = false;
      html +=
        '<div class="hw-result-step ' + (ok ? 'correct' : 'incorrect') + '">' +
          '<div class="hw-step-text">' + (ok ? '✅' : '❌') + ' ' + tr('Step {0}:', s.number) + ' ' + escapeHtml(readable(s.text).text) + badge + '</div>' +
          (!ok && s.explanation ? '<div class="hw-step-reason">' + escapeHtml(readable(s.explanation).text) + '</div>' : '') +
        '</div>';
    });

    html += '<div class="d-flex gap-2 mt-2">' +
              '<button type="button" class="btn btn-sm btn-primary" data-bs-dismiss="modal">' +
                '<i class="bx bx-edit me-1"></i>' + tr('Continue quiz') + '</button>' +
              '<a href="/Student/AssignmentResult?assignmentId=' + assignmentId +
                '&resultId=' + data.resultId + '" class="btn btn-sm btn-outline-primary">' +
                '<i class="bx bx-list-check me-1"></i>' + tr('View full result') + '</a>' +
            '</div>';

    wrap.innerHTML = html;
    wrap.querySelector('.d-flex.gap-2.mt-2').before(insertOffer(((data.steps || []).slice(-1)[0] || {}).text));

    // Steps come back as LaTeX ($…$) — render them so they read like maths.
    if (typeof renderMathInElement === 'function') {
      renderMathInElement(wrap, {
        delimiters: [
          { left: '$$', right: '$$', display: true },
          { left: '$',  right: '$',  display: false },
          { left: '\\(', right: '\\)', display: false },
          { left: '\\[', right: '\\]', display: true }
        ],
        throwOnError: false
      });
    }

    initTooltips(wrap);
  }

  /** Bootstrap tooltips need explicit JS init — the data-bs-toggle attribute alone does nothing. */
  function initTooltips(wrap) {
    if (typeof bootstrap === 'undefined') return;
    wrap.querySelectorAll('[data-bs-toggle="tooltip"]').forEach(function (el) {
      bootstrap.Tooltip.getOrCreateInstance(el);
    });
  }

  function markAnswered(idx) {
    if (window.QuizPills) QuizPills.setAnswered(idx, true);
  }

  function escapeHtml(str) {
    const div = document.createElement('div');
    div.textContent = str || '';
    return div.innerHTML;
  }

  // escapeHtml() alone is not safe inside an HTML attribute value — it leaves
  // `"` untouched, which would close the attribute early (used for the
  // tooltip `title="…"` on a wrong step's ✗ mark).
  function escapeAttr(str) {
    return escapeHtml(str).replace(/"/g, '&quot;');
  }

})();
