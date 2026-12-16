'use strict';
/* LCD screen: design editor. The app draws every preview (same code as the screen), so what you see is what is sent. */

const LT = { arc: 'Arco', value: 'Cifra', text: 'Texto', card: 'Tarjeta' };
const LCD_DEF = {
  common: { name: '', visible: true, show: 'always', x: 240, y: 240, rotation: 0, opacity: 1, sensor: null, min: 0, max: 100,
    paint: { mode: 'solid', colors: ['#ffffff'], angle: 0 }, beastColor: '#ff5468', glow: 0, glowIntensity: 0.35 },
  arc: { sensor: 'liquid', min: 25, max: 45, radius: 200, thickness: 24, start: 135, sweep: 270, roundCaps: true, trackColor: '#ffffff', trackOpacity: 0.11,
    ticks: 0, tickLength: 10, segments: 0, paint: { mode: 'gradient', colors: ['#38e1ff', '#8b5cff', '#ff5468'], angle: 0 }, glow: 12, glowIntensity: 0.3 },
  value: { sensor: 'cpu', decimals: 0, prefix: '', unit: '°', size: 72, weight: 900 },
  text: { text: 'Texto', size: 32, weight: 600 },
  textStyle: { font: 'Geist', size: 40, weight: 400, italic: false, letterSpacing: 0, uppercase: false, align: 'center', outline: 0, outlineColor: '#000000', text: '', decimals: 0, unit: '', prefix: '' },
  card: { width: 160, height: 70, corner: 18, border: 1, borderColor: '#ffffff', borderOpacity: 0.12, paint: { mode: 'solid', colors: ['#ffffff14'], angle: 0 }, beastColor: null },
};
const E = { layouts: [], fonts: ['Geist'], name: null, draft: null, saved: '', sel: -1, seq: 0, shown: 0, undo: [], timer: 0, pending: false, lastEdit: '' };

function newLayer(type) {
  const base = clone(LCD_DEF.common);
  const extra = type === 'value' || type === 'text' ? { ...clone(LCD_DEF.textStyle), ...clone(LCD_DEF[type]) } : clone(LCD_DEF[type]);
  const l = { ...base, ...extra, type };
  l.name = uniqueLayerName(LT[type]);
  return l;
}
function uniqueLayerName(base) { const names = new Set(E.draft.layers.map(l => l.name)); let n = base, i = 2; while (names.has(n)) n = `${base} ${i++}`; return n; }
/* fill in anything a hand-written file left out, so the panel always has values */
function normalize(layout) {
  layout.background = { type: 'solid', colors: ['#07080d'], angle: 90, image: null, fps: 15, maxSeconds: 30, dim: 0, halos: [], ...(layout.background || {}) };
  layout.layers = (layout.layers || []).map(l => {
    const t = l.type in LT ? l.type : 'text';
    const d = { ...clone(LCD_DEF.common), ...clone(LCD_DEF.textStyle), ...clone(LCD_DEF.arc), ...clone(LCD_DEF.card) };
    const out = { ...d, ...l, type: t };
    out.paint = { mode: 'solid', colors: ['#ffffff'], angle: 0, ...(l.paint || {}) };
    return out;
  });
  return layout;
}

/* ---------------- messages ---------------- */
function lcdOnLayouts(msg) {
  E.layouts = msg.layouts || [];
  if (msg.fonts) E.fonts = msg.fonts;
  const want = msg.saved || E.name || S.lcd?.layout || E.layouts[0]?.name;
  if (msg.saved && E.draft && msg.saved === E.name) { E.saved = JSON.stringify(E.draft); fillPicker(); return; }
  if (msg.saved || !E.draft || !E.layouts.some(l => l.name === E.name)) openLayout(want, true);
  else fillPicker();
}
function lcdOnRendered(msg) { if (msg.seq >= E.shown) { E.shown = msg.seq; $('#lcdImg').src = msg.image; } E.pending = false; if (msg.anim !== undefined) lcdAnim(msg.anim); }
/* status of the animated background (preparing / ready / error) */
function lcdAnim(text) { const n = $('#lcdAnimStatus'); if (n) { n.textContent = text || ''; n.classList.toggle('bad', /^Error/.test(text || '')); } }
function lcdOnMedia(msg) { if (!msg.path || E.draft?.background.type !== 'animation') return; change(() => { E.draft.background.image = msg.path; }, {}); renderProps(); }
function lcdState(state) {
  $('#lcdState').textContent = !S.lcd?.enabled ? 'La pantalla muestra su vista normal' : state === 'error' ? 'Error al escribir · reintentando en 30 s' : '';
}
function lcdViewChanged() {
  clearInterval(E.timer);
  if (S.view !== 'lcd') return;
  if (!E.layouts.length) bridge.send({ type: 'lcdLayouts' });
  render();
  E.timer = setInterval(() => { render(); bridge.send({ type: 'lcdPreview' }); }, 1000); // live values
}

/* ---------------- layouts ---------------- */
const isDirty = () => E.draft && JSON.stringify(E.draft) !== E.saved;
function openLayout(name, force) {
  if (!force && isDirty() && !confirm('Hay cambios sin guardar en este diseño. ¿Descartarlos?')) { fillPicker(); return; }
  const l = E.layouts.find(x => x.name === name) || E.layouts[0];
  if (!l) return;
  E.name = l.name; E.draft = normalize(clone(l)); E.saved = JSON.stringify(E.draft); E.sel = -1; E.undo = [];
  fillPicker(); renderAll();
}
function fillPicker() {
  const p = $('#lcdPick'); p.innerHTML = '';
  E.layouts.forEach(l => p.append(el('option', { value: l.name }, esc(l.name) + (l.name === S.lcd?.layout ? '  ● en pantalla' : ''))));
  p.value = E.name ?? '';
  $('#lcdDirty').hidden = !isDirty();
  $('#lcdLive').hidden = E.name !== S.lcd?.layout;
  $('#lcdDel').disabled = E.layouts.length <= 1;
  $('#lcdUndo').disabled = !E.undo.length;
}
$('#lcdPick').onchange = e => openLayout(e.target.value);
function saveLayout(asName) {
  const old = E.name;
  const name = (asName ?? E.draft.name ?? old).trim();
  if (!name) return;
  if (asName && E.layouts.some(l => l.name.toLowerCase() === name.toLowerCase()) && !confirm(`Ya existe «${name}». ¿Reemplazarlo?`)) return;
  E.draft.name = name;
  bridge.send({ type: 'lcdSaveLayout', layout: E.draft, oldName: asName ? null : old });
  E.name = name; E.saved = JSON.stringify(E.draft); fillPicker();
}
$('#lcdSave').onclick = () => saveLayout();
$('#lcdSaveAs').onclick = () => { const n = prompt('Nombre del nuevo diseño', `${E.draft.name} (copia)`); if (n) saveLayout(n); };
$('#lcdDel').onclick = () => { if (confirm(`¿Borrar el diseño «${E.name}»? No se puede deshacer.`)) { bridge.send({ type: 'lcdDeleteLayout', name: E.name }); E.draft = null; E.name = null; } };
$('#lcdApply').onclick = () => { if (isDirty()) saveLayout(); sendLcd({ layout: E.name }); toast(`«${E.name}» en la pantalla`, 'ok'); };
$('#lcdUndo').onclick = undo;

/* ---------------- editing ---------------- */
function change(fn, opts = {}) {
  const before = JSON.stringify(E.draft);
  fn(E.draft);
  // group rapid edits of the same field (sliders, dragging) into one undo step
  if (opts.key == null || opts.key !== E.lastEdit) { E.undo.push(before); if (E.undo.length > 80) E.undo.shift(); }
  E.lastEdit = opts.key ?? '';
  render();
  fillPicker();
  if (opts.list) renderLayers();
  if (opts.props) renderProps();
  drawOverlay();
}
function undo() { const prev = E.undo.pop(); if (!prev) return; E.draft = JSON.parse(prev); E.lastEdit = ''; if (E.sel >= E.draft.layers.length) E.sel = -1; renderAll(); render(); }
function render() {
  if (!E.draft || S.view !== 'lcd') return;
  if (E.pending) { E.again = true; return; }
  E.pending = true;
  bridge.send({ type: 'lcdRender', layout: E.draft, seq: ++E.seq });
  setTimeout(() => { E.pending = false; if (E.again) { E.again = false; render(); } }, 70);
}
const cur = () => E.draft?.layers[E.sel];

function renderAll() { renderLayers(); renderProps(); drawOverlay(); fillPicker(); render(); }

/* ---------------- layer list ---------------- */
function renderLayers() {
  const list = $('#lcdLayerList'); list.innerHTML = '';
  if (!E.draft) return;
  // top layer first, like any editor; the background sits at the bottom
  [...E.draft.layers.keys()].reverse().forEach(i => {
    const l = E.draft.layers[i];
    const li = el('li', { 'aria-selected': String(E.sel === i), class: l.visible ? '' : 'off', tabindex: '0' },
      `<button class="ib" data-a="vis" aria-label="${l.visible ? 'Ocultar' : 'Mostrar'}" title="${l.visible ? 'Ocultar' : 'Mostrar'}">${l.visible ? '◉' : '○'}</button>
       <span class="nm">${esc(l.name || LT[l.type])}</span><span class="ty">${LT[l.type]}${l.show !== 'always' ? (l.show === 'beast' ? ' · bestia' : ' · normal') : ''}</span>
       <button class="ib" data-a="up" aria-label="Subir" title="Subir">↑</button><button class="ib" data-a="down" aria-label="Bajar" title="Bajar">↓</button>
       <button class="ib" data-a="dup" aria-label="Duplicar" title="Duplicar">⧉</button><button class="ib" data-a="del" aria-label="Borrar" title="Borrar">✕</button>`);
    li.onclick = e => {
      const a = e.target.closest('[data-a]')?.dataset.a;
      if (!a) { select(i); return; }
      e.stopPropagation();
      if (a === 'vis') change(d => d.layers[i].visible = !d.layers[i].visible, { list: true });
      if (a === 'up' && i < E.draft.layers.length - 1) { change(d => d.layers.splice(i + 1, 0, d.layers.splice(i, 1)[0]), { list: true }); E.sel = i + 1; renderLayers(); }
      if (a === 'down' && i > 0) { change(d => d.layers.splice(i - 1, 0, d.layers.splice(i, 1)[0]), { list: true }); E.sel = i - 1; renderLayers(); }
      if (a === 'dup') { change(d => { const c = clone(d.layers[i]); c.name = uniqueLayerName(c.name); c.x += 10; c.y += 10; d.layers.splice(i + 1, 0, c); }); select(i + 1); }
      if (a === 'del') { change(d => d.layers.splice(i, 1)); select(-1); }
    };
    li.onkeydown = e => { if (e.key === 'Enter') select(i); };
    list.append(li);
  });
  const bg = el('li', { 'aria-selected': String(E.sel === -1), tabindex: '0' }, `<span class="ib">▣</span><span class="nm">Fondo</span><span class="ty">${esc({ solid: 'Color', linear: 'Degradado', radial: 'Radial', image: 'Imagen', animation: 'Animación' }[E.draft.background.type] ?? '')}</span>`);
  bg.onclick = () => select(-1); bg.onkeydown = e => { if (e.key === 'Enter') select(-1); };
  list.append(bg);
}
function select(i) { E.sel = i; E.lastEdit = ''; renderLayers(); renderProps(); drawOverlay(); }
$$('[data-add]').forEach(b => b.onclick = () => { const t = b.dataset.add; change(d => d.layers.push(newLayer(t))); select(E.draft.layers.length - 1); });

/* ---------------- canvas overlay: select and drag ---------------- */
const over = $('#lcdOver');
function bbox(l) {
  if (l.type === 'card') return { w: l.width, h: l.height };
  const text = l.type === 'value' ? `${l.prefix}00${l.decimals ? ',0' : ''}${l.unit}` : (l.text || ' ').replace(/\{alert\}/g, 'CPU 93 °C durante 8 s').replace(/\{\w+(:[^}]+)?\}/g, '00:00');
  const w = Math.max(24, text.length * l.size * (0.5 + l.weight / 2600) + text.length * (l.letterSpacing || 0));
  return { w, h: l.size * 0.85 };
}
function drawOverlay() {
  over.innerHTML = '';
  if (!E.draft) return;
  E.draft.layers.forEach((l, i) => {
    if (!l.visible) return;
    const cls = i === E.sel ? ' sel' : '';
    let shape;
    if (l.type === 'arc') {
      const r = l.radius <= 0 ? 240 - l.thickness / 2 - 1 : l.radius;
      shape = document.createElementNS('http://www.w3.org/2000/svg', 'circle');
      Object.entries({ cx: l.x, cy: l.y, r, class: 'hit arc-hit' + cls, 'stroke-width': Math.max(16, l.thickness + 8) }).forEach(([k, v]) => shape.setAttribute(k, v));
    } else {
      const { w, h } = bbox(l);
      const x0 = l.align === 'left' && l.type !== 'card' ? l.x : l.align === 'right' && l.type !== 'card' ? l.x - w : l.x - w / 2;
      shape = document.createElementNS('http://www.w3.org/2000/svg', 'rect');
      Object.entries({ x: x0 - 4, y: l.y - h / 2 - 4, width: w + 8, height: h + 8, rx: 8, class: 'hit' + cls, transform: l.rotation ? `rotate(${l.rotation} ${l.x} ${l.y})` : '' }).forEach(([k, v]) => shape.setAttribute(k, v));
    }
    shape.dataset.i = i;
    over.append(shape);
  });
  // the selected layer on top so it can always be grabbed
  const sel = over.querySelector('.sel'); if (sel) over.append(sel);
}
function toPanel(e) { const r = over.getBoundingClientRect(); return [(e.clientX - r.left) * 480 / r.width, (e.clientY - r.top) * 480 / r.height]; }
let drag = null;
over.addEventListener('pointerdown', e => {
  const i = e.target.dataset?.i;
  if (i == null) { select(-1); return; }
  select(+i);
  const [px, py] = toPanel(e); const l = cur();
  drag = { dx: px - l.x, dy: py - l.y, id: e.pointerId };
  over.setPointerCapture(e.pointerId); over.classList.add('dragging');
});
over.addEventListener('pointermove', e => {
  if (!drag) return;
  const [px, py] = toPanel(e);
  const x = Math.round(px - drag.dx), y = Math.round(py - drag.dy);
  change(d => { d.layers[E.sel].x = x; d.layers[E.sel].y = y; }, { key: 'drag' + E.sel });
  syncXY();
});
over.addEventListener('pointerup', () => { drag = null; over.classList.remove('dragging'); E.lastEdit = ''; });
document.addEventListener('keydown', e => {
  if (S.view !== 'lcd' || /INPUT|SELECT|TEXTAREA/.test(document.activeElement?.tagName)) return;
  if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'z') { e.preventDefault(); undo(); return; }
  if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 's') { e.preventDefault(); saveLayout(); return; }
  const l = cur(); if (!l) return;
  const step = e.shiftKey ? 10 : 1;
  const mv = { ArrowLeft: [-step, 0], ArrowRight: [step, 0], ArrowUp: [0, -step], ArrowDown: [0, step] }[e.key];
  if (mv) { e.preventDefault(); change(d => { d.layers[E.sel].x += mv[0]; d.layers[E.sel].y += mv[1]; }, { key: 'nudge' + E.sel }); syncXY(); }
  if (e.key === 'Delete') { change(d => d.layers.splice(E.sel, 1)); select(-1); }
});
function syncXY() { const l = cur(); if (!l) return; ['x', 'y'].forEach(k => { const f = $(`#lcdProps [data-k="${k}"]`); if (f) f.setValue(l[k]); }); }

/* ---------------- property panel ---------------- */
const SENSORS_FIXED = [['liquid', 'Líquido'], ['cpu', 'CPU (paquete)'], ['gpu', 'GPU (núcleo)']];
function sensorOptions() {
  const extra = sensorList().map(s => [s.id, s.name]);
  return [...SENSORS_FIXED, ...extra];
}
/* field builders: each returns a row element and keeps it in sync */
function row(label, control) { const r = el('div', { class: 'prow' }, `<span>${esc(label)}</span>`); r.append(control); return r; }
function num(obj, k, label, min, max, step = 1, opt = {}) {
  const wrap = el('div', { class: 'pv' });
  const r = el('input', { type: 'range', min, max, step }); const n = el('input', { type: 'number', min, max, step, 'aria-label': label });
  const set = v => { r.value = v; n.value = +(+v).toFixed(3); r.style.setProperty('--fill', ((v - min) / (max - min) * 100) + '%'); };
  set(obj[k] ?? min);
  const apply = v => { v = +v; if (Number.isNaN(v)) return; set(v); change(() => obj[k] = v, { key: k + E.sel }); if (opt.list) renderLayers(); if (opt.after) opt.after(); };
  r.oninput = () => apply(r.value); n.onchange = () => apply(n.value);
  wrap.append(r, n); wrap.dataset.k = k; wrap.setValue = set;
  return row(label, wrap);
}
function txt(obj, k, label, placeholder = '', opt = {}) {
  const i = el('input', { type: 'text', value: obj[k] ?? '', placeholder, 'aria-label': label });
  i.oninput = () => { change(() => obj[k] = i.value, { key: k + E.sel }); if (opt.list) renderLayers(); };
  return row(label, i);
}
function sel(obj, k, label, options, opt = {}) {
  const s = el('select', { 'aria-label': label });
  options.forEach(([v, t]) => s.append(el('option', { value: v ?? '' }, esc(t))));
  s.value = obj[k] ?? '';
  if (s.value !== String(obj[k] ?? '') && obj[k]) { s.append(el('option', { value: obj[k] }, esc(obj[k]))); s.value = obj[k]; }
  s.onchange = () => { change(() => obj[k] = opt.number ? +s.value : s.value || null, {}); if (opt.list) renderLayers(); if (opt.props) renderProps(); };
  return row(label, s);
}
function segRow(obj, k, label, options, opt = {}) {
  const c = el('div', { class: 'seg' });
  const draw = () => seg(c, options, obj[k], v => { change(() => obj[k] = v, {}); draw(); if (opt.props) renderProps(); if (opt.list) renderLayers(); });
  draw();
  return row(label, c);
}
function bool(obj, k, label, opt = {}) {
  const b = el('button', { class: 'switch', role: 'switch', 'aria-label': label }); setSwitch(b, !!obj[k]);
  b.onclick = () => { change(() => obj[k] = !obj[k], {}); setSwitch(b, !!obj[k]); if (opt.props) renderProps(); };
  const w = el('div', { class: 'row', style: 'justify-content:flex-end' }); w.append(b);
  return row(label, w);
}
/* "#rrggbb" or "#rrggbbaa" -> color input + opacity slider */
function splitHex(h) { h = (h || '#ffffff').replace('#', ''); if (h.length === 3) h = [...h].map(c => c + c).join(''); return { rgb: '#' + h.slice(0, 6), a: h.length >= 8 ? parseInt(h.slice(6, 8), 16) / 255 : 1 }; }
function joinHex(rgb, a) { const aa = Math.round(clamp(a, 0, 1) * 255); return aa >= 255 ? rgb : rgb + aa.toString(16).padStart(2, '0'); }
function colorCtl(get, set, label) {
  const w = el('div', { class: 'cfield' });
  const c = el('input', { type: 'color', 'aria-label': label }); const a = el('input', { type: 'range', min: 0, max: 100, class: 'al', 'aria-label': label + ' (opacidad)', title: 'Opacidad' });
  const sync = () => { const s = splitHex(get()); c.value = s.rgb; a.value = Math.round(s.a * 100); a.style.setProperty('--fill', a.value + '%'); };
  sync();
  c.oninput = () => set(joinHex(c.value, a.value / 100));
  a.oninput = () => { a.style.setProperty('--fill', a.value + '%'); set(joinHex(c.value, a.value / 100)); };
  w.append(c, a);
  return w;
}
function color(obj, k, label) { return row(label, colorCtl(() => obj[k], v => change(() => obj[k] = v, { key: k + E.sel }), label)); }
function colorList(obj, label, max = 10) {
  const box = el('div', { class: 'pgrp' }, `<div class="row"><div class="label">${esc(label)}</div><div class="row" style="gap:4px"><button class="ib" data-c="-" aria-label="Quitar color">−</button><button class="ib" data-c="+" aria-label="Añadir color">+</button></div></div>`);
  const bar = el('div', { class: 'gbar' }); const list = el('div', { class: 'clist' });
  const paintBar = () => { const cs = obj.colors.map(h => { const s = splitHex(h); return s.rgb; }); bar.style.background = cs.length > 1 ? `linear-gradient(90deg,${cs.join(',')})` : cs[0]; };
  const build = () => {
    list.innerHTML = '';
    obj.colors.forEach((_, i) => list.append(colorCtl(() => obj.colors[i], v => { change(() => obj.colors[i] = v, { key: 'c' + i + E.sel }); paintBar(); }, `Color ${i + 1}`)));
    paintBar();
  };
  box.querySelector('[data-c="+"]').onclick = () => { if (obj.colors.length < max) { change(() => obj.colors.push(obj.colors.at(-1))); build(); } };
  box.querySelector('[data-c="-"]').onclick = () => { if (obj.colors.length > 1) { change(() => obj.colors.pop()); build(); } };
  if (S.gradients?.length) {
    const g = el('select', { 'aria-label': 'Usar un degradado guardado' }); g.append(el('option', { value: '' }, 'Usar degradado guardado…'));
    S.gradients.forEach((gr, i) => g.append(el('option', { value: i }, esc(gr.name))));
    g.onchange = () => { const gr = S.gradients[+g.value]; if (gr) { change(() => obj.colors = gr.colors.slice(0, max)); build(); } g.value = ''; };
    box.append(bar, list, g);
  } else box.append(bar, list);
  build();
  return box;
}
function group(title, ...rows) { const g = el('div', { class: 'pgrp' }, `<div class="label">${esc(title)}</div>`); rows.flat().filter(Boolean).forEach(r => g.append(r)); return g; }

function paintGroup(l, title, withAngle) {
  const p = l.paint;
  return group(title,
    segRow(p, 'mode', 'Relleno', [['solid', 'Color'], ['gradient', 'Degradado'], ['value', 'Según valor']], { props: true }),
    p.mode === 'gradient' && withAngle ? num(p, 'angle', 'Ángulo', 0, 360, 5) : null,
    colorList(p, p.mode === 'value' ? 'Colores (del mínimo al máximo)' : p.mode === 'gradient' ? 'Colores del degradado' : 'Color', p.mode === 'solid' ? 1 : 10),
    num(l, 'glow', 'Halo', 0, 60, 1), l.glow > 0 ? num(l, 'glowIntensity', 'Intensidad', 0, 1, 0.05) : null,
    beastRow(l));
}
function beastRow(l) {
  const wrap = el('div', { style: 'display:grid;gap:8px' });
  const on = l.beastColor != null;
  const b = el('button', { class: 'switch', role: 'switch', 'aria-label': 'Color propio en modo bestia' }); setSwitch(b, on);
  b.onclick = () => { change(() => l.beastColor = on ? null : '#ff5468'); renderProps(); };
  const r = el('div', { class: 'row', style: 'justify-content:flex-end' }); r.append(b);
  wrap.append(row('Rojo en bestia', r));
  if (on) wrap.append(color(l, 'beastColor', 'Color bestia'));
  return wrap;
}
function textGroup(l) {
  const fonts = [...new Set(['Geist', ...E.fonts])].map(f => [f, f]);
  return group('Tipografía',
    sel(l, 'font', 'Fuente', fonts),
    num(l, 'size', 'Tamaño', 6, 300, 1),
    num(l, 'weight', 'Peso', 100, 900, 100),
    bool(l, 'italic', 'Cursiva'), bool(l, 'uppercase', 'Mayúsculas'),
    num(l, 'letterSpacing', 'Espaciado', -10, 30, 0.5),
    segRow(l, 'align', 'Alinear', [['left', 'Izq.'], ['center', 'Centro'], ['right', 'Der.']]),
    num(l, 'outline', 'Contorno', 0, 12, 0.5), l.outline > 0 ? color(l, 'outlineColor', 'Color contorno') : null);
}
function renderProps() {
  const box = $('#lcdProps'); box.innerHTML = '';
  if (!E.draft) return;
  if (E.sel < 0) { renderBackground(box); return; }
  const l = cur();
  box.append(el('div', { class: 'row' }, `<div><div class="label">${LT[l.type]}</div></div>`));
  box.append(group('General', txt(l, 'name', 'Nombre', '', { list: true }),
    segRow(l, 'show', 'Mostrar', [['always', 'Siempre'], ['normal', 'Normal'], ['beast', 'Bestia']], { list: true }),
    num(l, 'x', 'X', -100, 580, 1), num(l, 'y', 'Y', -100, 580, 1), num(l, 'rotation', 'Rotación', -180, 180, 1), num(l, 'opacity', 'Opacidad', 0, 1, 0.05)));
  const dataRows = (withRange) => [sel(l, 'sensor', 'Sensor', sensorOptions(), {}), withRange ? num(l, 'min', 'Mínimo', -50, 5000, 1) : null, withRange ? num(l, 'max', 'Máximo', -50, 5000, 1) : null];
  if (l.type === 'arc') {
    box.append(group('Dato', ...dataRows(true)));
    box.append(group('Forma',
      row('Hasta el borde', (() => { const b = el('button', { class: 'switch', role: 'switch', 'aria-label': 'Hasta el borde' }); setSwitch(b, l.radius <= 0); b.onclick = () => { change(() => l.radius = l.radius <= 0 ? 200 : 0); renderProps(); }; const w = el('div', { class: 'row', style: 'justify-content:flex-end' }); w.append(b); return w; })()),
      l.radius > 0 ? num(l, 'radius', 'Radio', 10, 1200, 1) : null,
      num(l, 'thickness', 'Grosor', 1, 120, 1), num(l, 'start', 'Inicio', -360, 360, 1), num(l, 'sweep', 'Recorrido', -360, 360, 1),
      bool(l, 'roundCaps', 'Extremos redondos'), num(l, 'segments', 'Segmentos', 0, 60, 1), num(l, 'ticks', 'Marcas', 0, 60, 1), l.ticks > 1 ? num(l, 'tickLength', 'Largo marcas', 2, 60, 1) : null));
    box.append(group('Pista', color(l, 'trackColor', 'Color'), num(l, 'trackOpacity', 'Opacidad', 0, 1, 0.01)));
    box.append(paintGroup(l, 'Color', false));
  } else if (l.type === 'value') {
    box.append(group('Dato', ...dataRows(l.paint.mode === 'value'), num(l, 'decimals', 'Decimales', 0, 3, 1), txt(l, 'prefix', 'Delante'), txt(l, 'unit', 'Unidad', '°, °C, %, rpm…')));
    box.append(textGroup(l), paintGroup(l, 'Color', true));
  } else if (l.type === 'text') {
    const hint = el('div', { class: 'sub', style: 'margin:0;font-size:11.5px' }, 'Datos: {liquid} {cpu} {gpu} {time} {date} {alert} {value} {sensor:id}');
    box.append(group('Texto', txt(l, 'text', 'Texto'), hint, l.text.includes('{value}') ? sel(l, 'sensor', 'Sensor {value}', sensorOptions()) : null, num(l, 'decimals', 'Decimales', 0, 3, 1)));
    box.append(textGroup(l), paintGroup(l, 'Color', true));
  } else if (l.type === 'card') {
    box.append(group('Forma', num(l, 'width', 'Ancho', 2, 480, 1), num(l, 'height', 'Alto', 2, 480, 1), num(l, 'corner', 'Esquinas', 0, 240, 1)));
    box.append(group('Borde', num(l, 'border', 'Grosor', 0, 20, 0.5), color(l, 'borderColor', 'Color'), num(l, 'borderOpacity', 'Opacidad', 0, 1, 0.01)));
    if (l.paint.mode === 'value') box.append(group('Dato', ...dataRows(true)));
    box.append(paintGroup(l, 'Relleno', true));
  }
}
function mediaPicker() {
  const w = el('div', { class: 'row', style: 'gap:8px;justify-content:flex-end' });
  const file = el('button', { class: 'btn ghost small' }, 'Elegir archivo…'); file.onclick = () => bridge.send({ type: 'lcdPickMedia', folder: false });
  const dir = el('button', { class: 'btn ghost small' }, 'Elegir carpeta…'); dir.onclick = () => bridge.send({ type: 'lcdPickMedia', folder: true });
  w.append(file, dir);
  return row('', w);
}
function animHelp() {
  const d = el('div', { class: 'sub', style: 'margin:0;font-size:11.5px' });
  d.innerHTML = '<span id="lcdAnimStatus"></span><br>GIF y carpetas de imágenes se usan tal cual; un vídeo se convierte una sola vez con ffmpeg (queda guardado). Los datos del diseño se dibujan encima. Menos fotogramas/s = menos carga del USB.';
  return d;
}
function renderBackground(box) {
  const bg = E.draft.background;
  box.append(el('div', { class: 'label' }, 'Fondo'));
  box.append(group('Diseño', txt(E.draft, 'name', 'Nombre')));
  box.append(group('Fondo',
    segRow(bg, 'type', 'Tipo', [['solid', 'Color'], ['linear', 'Degradado'], ['radial', 'Radial'], ['image', 'Imagen'], ['animation', 'Animación']], { props: true, list: true }),
    bg.type === 'linear' ? num(bg, 'angle', 'Ángulo', 0, 360, 5) : null,
    bg.type === 'image' ? txt(bg, 'image', 'Archivo', 'C:\\ruta\\imagen.jpg') : null,
    bg.type === 'animation' ? txt(bg, 'image', 'Origen', 'GIF, vídeo (mp4…) o carpeta de imágenes') : null,
    bg.type === 'animation' ? mediaPicker() : null,
    bg.type === 'animation' ? num(bg, 'fps', 'Fotogramas/s', 1, 30, 1) : null,
    bg.type === 'animation' ? num(bg, 'maxSeconds', 'Duración máx. (s)', 1, 120, 1) : null,
    bg.type === 'animation' ? animHelp() : null,
    num(bg, 'dim', 'Oscurecer', 0, 1, 0.05)));
  if (bg.type !== 'image' && bg.type !== 'animation') box.append(colorList(bg, bg.type === 'solid' ? 'Color' : bg.type === 'radial' ? 'Colores (centro → borde)' : 'Colores', bg.type === 'solid' ? 1 : 10));
  const halos = el('div', { class: 'pgrp' }, `<div class="row"><div class="label">Halos de luz</div><button class="btn ghost small" id="addHalo">+ Halo</button></div>`);
  bg.halos.forEach((h, i) => {
    const g = group(`Halo ${i + 1}`, color(h, 'color', 'Color'), num(h, 'x', 'X', -200, 680, 1), num(h, 'y', 'Y', -200, 680, 1), num(h, 'radius', 'Tamaño', 10, 600, 1), num(h, 'intensity', 'Intensidad', 0, 1, 0.01));
    const del = el('button', { class: 'btn danger small' }, 'Quitar halo'); del.onclick = () => { change(() => bg.halos.splice(i, 1)); renderProps(); };
    g.append(del); halos.append(g);
  });
  halos.querySelector('#addHalo').onclick = () => { change(() => bg.halos.push({ x: 240, y: 240, radius: 220, color: '#8b5cff', intensity: 0.3 })); renderProps(); };
  box.append(halos);
}

/* ---------------- screen settings ---------------- */
function renderLcd() {
  const l = S.lcd; const nav = $('.nav[data-view="lcd"]');
  nav.hidden = !l?.model; if (!l?.model) return;
  $('#lcdModel').textContent = `${l.model} · dibuja tu diseño; lo que ves es lo que se envía`;
  setSwitch($('#lcdOn'), l.enabled);
  const b = $('#lcdBright'); b.value = l.brightness; b.style.setProperty('--fill', l.brightness + '%'); $('#o-lcdBright').textContent = l.brightness + ' %';
  seg($('#lcdRot'), [0, 1, 2, 3].map(r => [r, `${r * 90}°`]), l.rotation, r => sendLcd({ rotation: r }));
  lcdState();
  if (E.layouts.length) fillPicker();
}
function sendLcd(change) { S.lcd = { ...S.lcd, ...change }; renderLcd(); bridge.send({ type: 'lcd', enabled: S.lcd.enabled, brightness: +S.lcd.brightness, rotation: S.lcd.rotation, layout: S.lcd.layout }); }
$('#lcdOn').onclick = () => sendLcd({ enabled: !S.lcd.enabled });
$('#lcdBright').oninput = e => { $('#o-lcdBright').textContent = e.target.value + ' %'; e.target.style.setProperty('--fill', e.target.value + '%'); };
$('#lcdBright').onchange = e => sendLcd({ brightness: +e.target.value });
window.addEventListener('beforeunload', e => { if (isDirty()) e.preventDefault(); });
