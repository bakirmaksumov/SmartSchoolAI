// Cambridge Mathematics 9709 (A* Math) — the drawing editor for graph and diagram answers, shared by every chapter.
//
// The student draws on axes or on a blank grid, or over the question's figure, which stays fixed underneath on its own
// layer. Every object is kept in the graph's own coordinates (not pixels), so the drawing keeps its scale at any window
// size and is shown to the teacher exactly as drawn, over the same figure.
//   Tools: point · segment · line · curve (freehand) · smooth curve (through clicked points) · asymptote (dashed line) ·
//   circle · label · shade a region · erase; Undo / Redo / Clear. Curves are drawn smoothed (Catmull–Rom).
//   Mouse, touch and pen (pointer events); keyboard: arrows move the cursor one grid step (Shift: a tenth), Enter or
//   Space places at the cursor, Escape cancels, 1–9 and 0 choose a tool, Ctrl+Z / Ctrl+Y undo and redo.
// The editor never shows a right answer: it has only the question's figure and what the student draws.
(function () {
  'use strict';
  const M = () => window.AMathMath;
  const tr = (s, ...a) => window.t ? window.t(s, ...a) : s.replace(/\{(\d+)\}/g, (_, i) => a[i]);
  const TOOLS = [
    ['point', 'Point', 'Click to place a point.'],
    ['segment', 'Segment', 'Click the two ends of a line segment.'],
    ['line', 'Line', 'Click two points the straight line passes through.'],
    ['curve', 'Freehand', 'Drag to draw a curve freehand (keyboard: Enter adds points, Finish ends the curve).'],
    ['smooth', 'Smooth curve', 'Click points along the graph — a smooth curve goes through them. Click the last point again (or Finish) to end.'],
    ['asymptote', 'Asymptote', 'Click two points of the asymptote: a dashed straight line through them.'],
    ['circle', 'Circle', 'Click the centre, then a point on the circle.'],
    ['label', 'Label', 'Type the label text, then click where it goes.'],
    ['shade', 'Shade', 'Click the corners of the region; click the first corner again (or Finish) to close it.'],
    ['erase', 'Erase', 'Click an object to remove it.']
  ].map(([k, label, help]) => [k, tr(label), tr(help)]);
  let counter = 0;

  function mount(host, o) {
    const m = M(), spec = o.spec || {}, f = m.frame(spec), id = 'ge' + (++counter);
    const tools = (o.tools && o.tools.length ? TOOLS.filter(t => o.tools.includes(t[0]) || t[0] === 'erase' || (t[0] === 'smooth' && o.tools.includes('curve')) || (t[0] === 'asymptote' && o.tools.includes('line'))) : TOOLS);
    let objects = Array.isArray(o.value?.objects) ? JSON.parse(JSON.stringify(o.value.objects)) : [];
    let undo = [], redo = [], tool = tools[0][0], pending = [], drawing = null, snap = true;
    let cursor = [Math.max(f.x0, Math.min(f.x1, 0)), Math.max(f.y0, Math.min(f.y1, 0))];
    const readOnly = !!o.readOnly;

    host.classList.add('am-editor');
    host.innerHTML = `
      ${readOnly ? '' : `<div class="am-editor-tools" role="toolbar" aria-label="${tr('Drawing tools')}">
        ${tools.map(([k, label], i) => `<button type="button" class="am-tool" data-tool="${k}" aria-pressed="${k === tool}" title="${label} (${i + 1})">${label}</button>`).join('')}
        <span class="am-tool-sep" aria-hidden="true"></span>
        <button type="button" class="am-tool" data-act="undo" title="${tr('Undo')} (Ctrl+Z)" aria-label="${tr('Undo')}">↶ ${tr('Undo')}</button>
        <button type="button" class="am-tool" data-act="redo" title="${tr('Redo')} (Ctrl+Y)" aria-label="${tr('Redo')}">↷ ${tr('Redo')}</button>
        <button type="button" class="am-tool" data-act="clear" title="${tr('Remove everything (Undo brings it back)')}">${tr('Clear')}</button>
        <button type="button" class="am-tool am-tool-finish" data-act="finish" hidden>${tr('Finish')}</button>
        <label class="am-snap"><input type="checkbox" data-act="snap" checked> ${tr('Snap to grid')}</label>
        <label class="am-label-text" hidden>${tr('Label')} <input type="text" maxlength="40" data-act="label-text" value="A"></label>
      </div>
      <p class="am-editor-help" id="${id}-help"></p>`}
      <div class="am-editor-canvas"></div>
      <div class="am-editor-foot"><span class="am-readout" aria-hidden="true"></span><span class="am-editor-status" role="status" aria-live="polite"></span></div>`;
    const canvas = host.querySelector('.am-editor-canvas'), status = host.querySelector('.am-editor-status'), readout = host.querySelector('.am-readout');
    const help = host.querySelector('.am-editor-help');
    const fmt = v => m.fmt(v);
    const say = t => { status.textContent = t; };

    // ── Drawing the objects ──────────────────────────────────────────────────────────────────────────────────────
    function lineThrough(p, q) {
      const [x1, y1] = p, [x2, y2] = q;
      if (Math.abs(x2 - x1) < 1e-9) return [[x1, f.y0], [x1, f.y1]];
      const k = (y2 - y1) / (x2 - x1), y = x => y1 + k * (x - x1);
      return [[f.x0, y(f.x0)], [f.x1, y(f.x1)]];
    }
    // A smooth path through the points (Catmull–Rom as cubic Béziers); a few points become a natural curve.
    function smoothPath(xy) {
      if (xy.length < 3) return xy.map((p, i) => (i ? 'L' : 'M') + p[0].toFixed(1) + ' ' + p[1].toFixed(1)).join(' ');
      let d = 'M' + xy[0][0].toFixed(1) + ' ' + xy[0][1].toFixed(1);
      for (let i = 0; i < xy.length - 1; i++) {
        const p0 = xy[i - 1] || xy[i], p1 = xy[i], p2 = xy[i + 1], p3 = xy[i + 2] || p2;
        const c1 = [p1[0] + (p2[0] - p0[0]) / 6, p1[1] + (p2[1] - p0[1]) / 6], c2 = [p2[0] - (p3[0] - p1[0]) / 6, p2[1] - (p3[1] - p1[1]) / 6];
        d += ` C${c1[0].toFixed(1)} ${c1[1].toFixed(1)} ${c2[0].toFixed(1)} ${c2[1].toFixed(1)} ${p2[0].toFixed(1)} ${p2[1].toFixed(1)}`;
      }
      return d;
    }
    function shape(ob, cls = '') {
      const P = p => [f.X(p[0]).toFixed(1), f.Y(p[1]).toFixed(1)];
      const pts = ob.points;
      switch (ob.type) {
        case 'point': { const [x, y] = P(pts[0]); return `<circle class="am-s-point ${cls}" cx="${x}" cy="${y}" r="5"/>`; }
        case 'segment': case 'line': {
          const [a, b] = ob.type === 'line' && pts.length === 2 ? lineThrough(pts[0], pts[1]) : pts;
          if (!b) return '';
          const [x1, y1] = P(a), [x2, y2] = P(b);
          return `<line class="am-s-line${ob.dashed ? ' am-s-dashed' : ''} ${cls}" x1="${x1}" y1="${y1}" x2="${x2}" y2="${y2}"/>`;
        }
        case 'curve': return `<path class="am-s-line ${cls}" d="${smoothPath(pts.map(p => [f.X(p[0]), f.Y(p[1])]))}"/>`;
        case 'circle': {
          const [cx, cy] = P(pts[0]); const rx = Math.abs(f.X(pts[0][0] + (ob.r || 0)) - f.X(pts[0][0])), ry = Math.abs(f.Y(pts[0][1] + (ob.r || 0)) - f.Y(pts[0][1]));
          return `<ellipse class="am-s-line ${cls}" cx="${cx}" cy="${cy}" rx="${rx}" ry="${ry}"/>`;
        }
        case 'label': { const [x, y] = P(pts[0]); return `<text class="am-s-label ${cls}" x="${x}" y="${y}">${m.esc(ob.text || '')}</text>`; }
        case 'shade': return `<polygon class="am-s-shade ${cls}" points="${pts.map(p => P(p).join(',')).join(' ')}"/>`;
      }
      return '';
    }
    function render() {
      const layer = objects.map(ob => shape(ob)).join('')
        + (drawing ? shape(drawing, 'am-s-pending') : '')
        + (pending.length ? shape({ type: tool === 'shade' || tool === 'smooth' ? 'curve' : tool === 'circle' ? 'point' : tool === 'asymptote' ? 'line' : tool, dashed: tool === 'asymptote', points: pending }, 'am-s-pending') + pending.map(p => shape({ type: 'point', points: [p] }, 'am-s-pending')).join('') : '');
      const cur = readOnly ? '' : `<g class="am-cursor" aria-hidden="true"><line x1="${f.X(cursor[0]) - 9}" y1="${f.Y(cursor[1])}" x2="${f.X(cursor[0]) + 9}" y2="${f.Y(cursor[1])}"/><line x1="${f.X(cursor[0])}" y1="${f.Y(cursor[1]) - 9}" x2="${f.X(cursor[0])}" y2="${f.Y(cursor[1]) + 9}"/></g>`;
      canvas.innerHTML = m.plot(spec.base === false ? { ...spec, curves: [], points: [], segments: [], lines: [], labels: [] } : spec, {
        className: 'am-editor-svg', attrs: readOnly ? '' : `tabindex="0" role="application" aria-roledescription="drawing area" aria-describedby="${id}-help" aria-label="${m.esc(tr('Drawing area: {0}. Arrow keys move the cursor, Enter places.', o.label || tr('your answer')))}"`,
        inner: `<defs><pattern id="${id}-hatch" width="8" height="8" patternUnits="userSpaceOnUse" patternTransform="rotate(45)"><line x1="0" y1="0" x2="0" y2="8" class="am-hatch"/></pattern></defs>`
          + `<g class="am-student" style="--am-hatch:url(#${id}-hatch)">${layer}</g>${cur}`
      });
      canvas.querySelectorAll('.am-s-shade').forEach(p => p.setAttribute('fill', `url(#${id}-hatch)`));
      if (!readOnly) {
        host.querySelector('[data-act="undo"]').disabled = !undo.length;
        host.querySelector('[data-act="redo"]').disabled = !redo.length;
        host.querySelector('[data-act="finish"]').hidden = !((tool === 'shade' && pending.length >= 3) || ((tool === 'curve' || tool === 'smooth') && pending.length >= 2));
        host.querySelector('[data-act="clear"]').disabled = !objects.length;
        host.querySelector('.am-label-text').hidden = tool !== 'label';
        help.textContent = TOOLS.find(t => t[0] === tool)[2] + ' ' + tr('Arrow keys move the cursor; Enter places; Ctrl+Z undoes.');
        readout.textContent = `x = ${fmt(cursor[0])}, y = ${fmt(cursor[1])}`;
      }
    }

    // ── Changing the drawing (always through commit: undo / redo / save) ───────────────────────────────────────────
    function commit(next, message) {
      undo.push(JSON.stringify(objects)); if (undo.length > 100) undo.shift();
      redo = []; objects = next;
      pending = []; drawing = null;
      render(); say(message);
      o.onChange && o.onChange({ objects: JSON.parse(JSON.stringify(objects)) });
    }
    const add = ob => commit(objects.concat([ob]), tr('{0} added.', describe(ob)));
    function describe(ob) {
      const p = q => `(${fmt(q[0])}, ${fmt(q[1])})`;
      return { point: () => tr('Point {0}', p(ob.points[0])), segment: () => tr('Segment from {0} to {1}', p(ob.points[0]), p(ob.points[1])),
        line: () => tr(ob.dashed ? 'Asymptote through {0} and {1}' : 'Line through {0} and {1}', p(ob.points[0]), p(ob.points[1])), curve: () => tr('Curve from {0} to {1}', p(ob.points[0]), p(ob.points[ob.points.length - 1])),
        circle: () => tr('Circle centre {0}, radius {1}', p(ob.points[0]), fmt(ob.r)), label: () => tr('Label “{0}” at {1}', ob.text, p(ob.points[0])),
        shade: () => tr('Shaded region with {0} corners', ob.points.length) }[ob.type]();
    }
    function place(pt) {
      if (readOnly) return;
      const q = [Number(pt[0].toFixed(4)), Number(pt[1].toFixed(4))];
      if (tool === 'point') return add({ type: 'point', points: [q] });
      if (tool === 'label') return add({ type: 'label', points: [q], text: host.querySelector('[data-act="label-text"]').value.trim() || 'A' });
      if (tool === 'erase') return erase(q);
      if (tool === 'segment' || tool === 'line' || tool === 'asymptote') {
        pending.push(q);
        if (pending.length === 2) return add(tool === 'asymptote' ? { type: 'line', dashed: true, points: pending.slice() } : { type: tool, points: pending.slice() });
        render(); return say(`First point at (${fmt(q[0])}, ${fmt(q[1])}). Now the second.`);
      }
      if (tool === 'circle') {
        pending.push(q);
        if (pending.length === 2) return add({ type: 'circle', points: [pending[0]], r: Number(Math.hypot(pending[1][0] - pending[0][0], pending[1][1] - pending[0][1]).toFixed(4)) });
        render(); return say(`Centre at (${fmt(q[0])}, ${fmt(q[1])}). Now a point on the circle.`);
      }
      if (tool === 'shade') {
        if (pending.length >= 3 && Math.hypot(f.X(q[0]) - f.X(pending[0][0]), f.Y(q[1]) - f.Y(pending[0][1])) < 10) return finish();
        pending.push(q); render(); return say(tr('Corner {0} at ({1}, {2}).', pending.length, fmt(q[0]), fmt(q[1])));
      }
      if (tool === 'curve') { pending.push(q); render(); return say(tr('Curve point {0}.', pending.length)); }
      if (tool === 'smooth') {
        const last = pending[pending.length - 1];
        if (pending.length >= 2 && Math.hypot(f.X(q[0]) - f.X(last[0]), f.Y(q[1]) - f.Y(last[1])) < 8) return finish();
        pending.push(q); render(); return say(tr('Curve point {0} at ({1}, {2}).', pending.length, fmt(q[0]), fmt(q[1])) + (pending.length >= 2 ? ' ' + tr('Click it again or Finish to end.') : ''));
      }
    }
    function finish() {
      if (tool === 'shade' && pending.length >= 3) return add({ type: 'shade', points: pending.slice() });
      if ((tool === 'curve' || tool === 'smooth') && pending.length >= 2) return add({ type: 'curve', points: pending.slice() });
    }
    function distance(ob, q) {
      const px = [f.X(q[0]), f.Y(q[1])], P = p => [f.X(p[0]), f.Y(p[1])];
      const seg = (a, b) => { const [x, y] = px, [x1, y1] = a, [x2, y2] = b, L = (x2 - x1) ** 2 + (y2 - y1) ** 2;
        const t = L ? Math.max(0, Math.min(1, ((x - x1) * (x2 - x1) + (y - y1) * (y2 - y1)) / L)) : 0;
        return Math.hypot(x - (x1 + t * (x2 - x1)), y - (y1 + t * (y2 - y1))); };
      const pts = ob.points.map(P);
      if (ob.type === 'point' || ob.type === 'label') return Math.hypot(px[0] - pts[0][0], px[1] - pts[0][1]);
      if (ob.type === 'line') { const [a, b] = lineThrough(ob.points[0], ob.points[1]).map(P); return seg(a, b); }
      if (ob.type === 'circle') return Math.abs(Math.hypot(q[0] - ob.points[0][0], q[1] - ob.points[0][1]) - ob.r) * (f.X(1) - f.X(0));
      if (ob.type === 'shade') {
        let inside = false;
        for (let i = 0, j = pts.length - 1; i < pts.length; j = i++)
          if ((pts[i][1] > px[1]) !== (pts[j][1] > px[1]) && px[0] < (pts[j][0] - pts[i][0]) * (px[1] - pts[i][1]) / (pts[j][1] - pts[i][1]) + pts[i][0]) inside = !inside;
        return inside ? 0 : 99;
      }
      let best = Infinity;
      for (let i = 1; i < pts.length; i++) best = Math.min(best, seg(pts[i - 1], pts[i]));
      return best;
    }
    function erase(q) {
      let best = -1, d = 14;
      objects.forEach((ob, i) => { const k = distance(ob, q); if (k < d) { d = k; best = i; } });
      if (best < 0) return say(tr('Nothing to erase there.'));
      const gone = objects[best];
      commit(objects.filter((_, i) => i !== best), tr('{0} removed.', describe(gone)));
    }
    function step(dir) {
      if (dir === 'undo' && undo.length) { redo.push(JSON.stringify(objects)); objects = JSON.parse(undo.pop()); }
      else if (dir === 'redo' && redo.length) { undo.push(JSON.stringify(objects)); objects = JSON.parse(redo.pop()); }
      else return;
      pending = []; drawing = null; render(); say(dir === 'undo' ? tr('Undone.') : tr('Redone.'));
      o.onChange && o.onChange({ objects: JSON.parse(JSON.stringify(objects)) });
    }

    // ── Pointer and keyboard ─────────────────────────────────────────────────────────────────────────────────────
    function toGraph(e) {
      const svg = canvas.querySelector('svg'), ctm = svg.getScreenCTM();
      if (!ctm) return null;
      const p = new DOMPoint(e.clientX, e.clientY).matrixTransform(ctm.inverse());
      let x = f.fromX(p.x), y = f.fromY(p.y);
      x = Math.max(f.x0, Math.min(f.x1, x)); y = Math.max(f.y0, Math.min(f.y1, y));
      return snap && tool !== 'curve' ? [Math.round(x / (f.xStep / 2)) * f.xStep / 2, Math.round(y / (f.yStep / 2)) * f.yStep / 2] : [x, y];
    }
    if (!readOnly) {
      canvas.addEventListener('pointerdown', e => {
        if (e.button !== 0 || !e.target.closest('svg')) return;
        const q = toGraph(e); if (!q) return;
        cursor = q;
        if (tool === 'curve') { drawing = { type: 'curve', points: [q] }; canvas.setPointerCapture(e.pointerId); e.preventDefault(); render(); return; }
        place(q);
      });
      canvas.addEventListener('pointermove', e => {
        const q = toGraph(e); if (!q) return;
        readout.textContent = `x = ${fmt(q[0])}, y = ${fmt(q[1])}`;
        if (!drawing) return;
        const last = drawing.points[drawing.points.length - 1];
        if (Math.hypot(f.X(q[0]) - f.X(last[0]), f.Y(q[1]) - f.Y(last[1])) >= 3) { drawing.points.push([Number(q[0].toFixed(4)), Number(q[1].toFixed(4))]); render(); }
      });
      const endCurve = () => {
        if (!drawing) return;
        const ob = drawing; drawing = null;
        if (ob.points.length >= 2) add({ type: 'curve', points: ob.points.slice(0, 600) }); else render();
      };
      canvas.addEventListener('pointerup', endCurve);
      canvas.addEventListener('lostpointercapture', endCurve);
      canvas.addEventListener('keydown', e => {
        const svgFocused = e.target.closest && e.target.closest('svg');
        if (!svgFocused) return;
        const dx = e.shiftKey ? f.xStep / 10 : f.xStep / (snap ? 2 : 4), dy = e.shiftKey ? f.yStep / 10 : f.yStep / (snap ? 2 : 4);
        const move = { ArrowLeft: [-dx, 0], ArrowRight: [dx, 0], ArrowUp: [0, dy], ArrowDown: [0, -dy] }[e.key];
        if (move) {
          e.preventDefault();
          cursor = [Math.max(f.x0, Math.min(f.x1, Math.round((cursor[0] + move[0]) * 1e4) / 1e4)), Math.max(f.y0, Math.min(f.y1, Math.round((cursor[1] + move[1]) * 1e4) / 1e4))];
          render(); canvas.querySelector('svg').focus(); return;
        }
        if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); place(cursor); canvas.querySelector('svg').focus(); }
        if (e.key === 'Escape' && (pending.length || drawing)) { e.preventDefault(); pending = []; drawing = null; render(); say(tr('Cancelled.')); canvas.querySelector('svg').focus(); }
      });
      host.addEventListener('keydown', e => {
        if ((e.ctrlKey || e.metaKey) && (e.key === 'z' || e.key === 'Z')) { e.preventDefault(); step(e.shiftKey ? 'redo' : 'undo'); }
        else if ((e.ctrlKey || e.metaKey) && (e.key === 'y' || e.key === 'Y')) { e.preventDefault(); step('redo'); }
        else if (!e.ctrlKey && !e.metaKey && !e.altKey && /^[0-9]$/.test(e.key) && e.target.closest('svg')) {
          const t = tools[e.key === '0' ? 9 : Number(e.key) - 1]; if (t) { e.preventDefault(); choose(t[0]); canvas.querySelector('svg').focus(); }
        }
      });
      const choose = k => {
        tool = k; pending = []; drawing = null;
        host.querySelectorAll('[data-tool]').forEach(b => b.setAttribute('aria-pressed', String(b.dataset.tool === k)));
        render(); say(tr('{0} tool.', TOOLS.find(t => t[0] === k)[1]));
      };
      host.querySelector('.am-editor-tools').addEventListener('click', e => {
        const b = e.target.closest('button'); if (!b) return;
        if (b.dataset.tool) choose(b.dataset.tool);
        else if (b.dataset.act === 'undo' || b.dataset.act === 'redo') step(b.dataset.act);
        else if (b.dataset.act === 'finish') finish();
        else if (b.dataset.act === 'clear' && objects.length) commit([], tr('Everything removed (Undo brings it back).'));
      });
      host.querySelector('[data-act="snap"]').addEventListener('change', e => { snap = e.target.checked; });
    }
    render();
    return { get value() { return { objects: JSON.parse(JSON.stringify(objects)) }; }, render };
  }

  /** A drawing shown, not edited: the question's figure with the student's objects over it (the teacher's view). */
  function show(host, spec, value) { return mount(host, { spec, value, readOnly: true }); }

  window.AMathGraphEditor = { mount, show };
})();
