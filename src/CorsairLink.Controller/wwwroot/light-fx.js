'use strict';
/* Lighting: ready-made scenes and layers (effects drawn over the base effect of the elements).
   Loaded after app.js (uses its globals: S, el, esc, seg, knob, setSwitch, edit-free helpers, saveLighting, buildLighting). */

const SCENE_COLORS = 10;
const padColors = c => { const o = [...c]; while (o.length < SCENE_COLORS) o.push('#ffffff'); return o; };
/** A complete element/layer effect from the few fields a scene sets. */
const fxOf = (f = {}) => ({
  mode: 'static', colors: ['#ffffff'], colorCount: 1, animation: 'wave', across: true, period: 6, source: null, minTemp: 30, maxTemp: 40,
  kind: 'wave', sync: 'across', width: 30, mirror: false, ...f,
  ...(f.colors ? { colors: padColors(f.colors), colorCount: f.colorCount ?? f.colors.length } : { colors: padColors(['#ffffff']) }),
});
const layerOf = (f, extra = {}) => ({ src: -1, dirty: true, enabled: true, editable: true, blend: 'add', opacity: 80, ...extra, fx: fxOf(f) });

const SCENES = [
  {
    name: 'Aurora boreal', desc: 'Verdes y violetas que ondulan, con una ola de luz y destellos',
    css: 'linear-gradient(90deg,#00ff87,#60efff,#8b5cff,#ff4fd8)',
    base: { mode: 'colors', animation: 'wave', colors: ['#00ff87', '#60efff', '#8b5cff', '#ff4fd8', '#00ff87'], period: 14 },
    layers: [
      { fx: { mode: 'motion', kind: 'wave', colors: ['#ffffff'], width: 40, period: 6, sync: 'across' }, blend: 'add', opacity: 55 },
      { fx: { mode: 'motion', kind: 'sparkle', colors: ['#ffffff'], period: 2, sync: 'across' }, blend: 'screen', opacity: 70 },
    ],
  },
  {
    name: 'Reactor', desc: 'Núcleo azul oscuro con cometas cian que salen del centro',
    css: 'radial-gradient(circle,#38e1ff,#0a2a6b 55%,#050914)',
    base: { mode: 'colors', animation: 'still', colors: ['#020a24', '#06307a'], period: 10 },
    layers: [
      { fx: { mode: 'motion', kind: 'comet', colors: ['#38e1ff'], width: 32, period: 2, sync: 'stagger', mirror: true }, blend: 'add', opacity: 100 },
      { fx: { mode: 'motion', kind: 'sparkle', colors: ['#b8f2ff'], period: 2, sync: 'together' }, blend: 'add', opacity: 60 },
    ],
  },
  {
    name: 'Lava', desc: 'Llamas que parpadean con chispas doradas',
    css: 'linear-gradient(90deg,#6e0000,#ff4600,#ffbe1e)',
    base: { mode: 'motion', kind: 'fire', colors: ['#ff4600'], colorCount: 1, period: 2, sync: 'across' },
    layers: [{ fx: { mode: 'motion', kind: 'sparkle', colors: ['#ffd000'], period: 1, sync: 'across' }, blend: 'add', opacity: 80 }],
  },
  {
    name: 'Arcoíris pulsante', desc: 'Arcoíris continuo con un pulso blanco que pasa de ventilador en ventilador',
    css: 'linear-gradient(90deg,red,yellow,lime,cyan,blue,magenta)',
    base: { mode: 'rainbow', period: 8 },
    layers: [{ fx: { mode: 'motion', kind: 'wave', colors: ['#ffffff'], width: 50, period: 4, sync: 'stagger' }, blend: 'screen', opacity: 55 }],
  },
  {
    name: 'Radar', desc: 'Fondo verde casi apagado y un barrido que va y viene',
    css: 'linear-gradient(90deg,#021a0a,#00ff6a,#021a0a)',
    base: { mode: 'static', colors: ['#021a0a'] },
    layers: [{ fx: { mode: 'motion', kind: 'scanner', colors: ['#00ff6a'], width: 20, period: 3, sync: 'across' }, blend: 'add', opacity: 100 }],
  },
  {
    name: 'Océano', desc: 'Degradado marino con olas blancas desde el centro',
    css: 'linear-gradient(90deg,#00c6ff,#0072ff,#3a1c71,#00f5d4)',
    base: { mode: 'colors', animation: 'wave', colors: ['#00c6ff', '#0072ff', '#3a1c71', '#00f5d4'], period: 16 },
    layers: [
      { fx: { mode: 'motion', kind: 'wave', colors: ['#ffffff'], width: 40, period: 7, sync: 'across', mirror: true }, blend: 'add', opacity: 40 },
      { fx: { mode: 'motion', kind: 'sparkle', colors: ['#b8f2ff'], period: 2, sync: 'across' }, blend: 'add', opacity: 50 },
    ],
  },
  {
    name: 'Discoteca', desc: 'Colores que cambian a la vez, con destellos y un escáner magenta',
    css: 'linear-gradient(90deg,#ff00e5,#00e5ff,#fffb00)',
    base: { mode: 'colors', animation: 'fade', colors: ['#ff00e5', '#00e5ff', '#fffb00'], period: 3 },
    layers: [
      { fx: { mode: 'motion', kind: 'sparkle', colors: ['#ffffff'], period: 1, sync: 'together' }, blend: 'add', opacity: 90 },
      { fx: { mode: 'motion', kind: 'scanner', colors: ['#ffffff'], width: 18, period: 2, sync: 'across' }, blend: 'screen', opacity: 70 },
    ],
  },
];

function renderScenes() {
  const box = $('#scenes'); if (!box || !S.lighting) return;
  box.innerHTML = `<div class="row"><div><div class="label">Escenas listas</div><div class="sub" style="margin:2px 0 0">Un clic aplica el efecto a todas las luces (base + capas). Luego puedes retocar lo que quieras.</div></div><button class="btn ghost small" id="sceneUndo" hidden>↶ Deshacer escena</button></div><div class="scene-grid"></div>`;
  const grid = box.querySelector('.scene-grid');
  SCENES.forEach(sc => {
    const b = el('button', { type: 'button', class: 'scene' }, `<i style="background:${sc.css}"></i><b>${esc(sc.name)}</b><small>${esc(sc.desc)}</small>`);
    b.onclick = () => applyScene(sc);
    grid.append(b);
  });
  const undo = box.querySelector('#sceneUndo');
  undo.hidden = !S.sceneUndo;
  undo.onclick = () => {
    const u = JSON.parse(S.sceneUndo); S.sceneUndo = null;
    S.lighting.groups = u.groups; S.lighting.layers = u.layers;
    u.elements.forEach(({ id, s, group }) => { const e = elById(id); if (e) { Object.assign(e, s); e.group = group; } });
    buildLighting(); saveLighting(); toast('Escena deshecha', 'ok');
  };
}

function applyScene(sc) {
  S.lighting.layers ??= [];
  S.sceneUndo = JSON.stringify({ elements: elements().map(e => ({ id: e.id, s: settingsOf(e), group: e.group })), groups: S.lighting.groups, layers: S.lighting.layers });
  const gid = 'escena';
  S.lighting.groups = [{ id: gid, name: sc.name }];
  elements().forEach(e => { Object.assign(e, fxOf(sc.base)); e.group = gid; });
  const zones = elements().map(e => e.id);
  S.lighting.layers = sc.layers.map(l => layerOf(l.fx, { blend: l.blend, opacity: l.opacity, zones: [...zones] }));
  S.layerOpen = -1;
  buildLighting(); saveLighting();
  toast(`Escena «${sc.name}» aplicada`, 'ok');
}

/* ---------------- layers ---------------- */
const LAYER_FX = [['wave', 'Ola'], ['scanner', 'Escáner'], ['comet', 'Cometa'], ['sparkle', 'Destellos'], ['fire', 'Fuego'], ['rainbow', 'Arcoíris'], ['colors', 'Colores'], ['static', 'Fijo']];
const BLENDS = [['normal', 'Normal'], ['add', 'Suma'], ['screen', 'Pantalla'], ['multiply', 'Multiplicar'], ['lighten', 'Aclarar']];
const layerFx = l => l.fx.mode === 'motion' ? l.fx.kind : l.fx.mode;
function setLayerFx(l, v) {
  if (['wave', 'scanner', 'comet', 'sparkle', 'fire'].includes(v)) { l.fx.mode = 'motion'; l.fx.kind = v; }
  else { l.fx.mode = v; if (v === 'colors') { l.fx.animation = 'wave'; l.fx.colorCount = Math.max(2, l.fx.colorCount); } if (v === 'static') l.fx.colorCount = 1; }
}
const layerSummary = l => {
  const name = l.editable ? (LAYER_FX.find(([k]) => k === layerFx(l))?.[1] ?? 'Efecto') : 'Efecto de lighting.json';
  const n = (l.zones || []).length, all = n === elements().length;
  return `${esc(name)}<small>${all ? 'todos' : n + ' elem.'} · ${(BLENDS.find(([k]) => k === l.blend)?.[1] ?? l.blend).toLowerCase()} ${l.opacity} %</small>`;
};

function renderLightLayers() {
  const box = $('#layersCard'); if (!box || !S.lighting) return;
  S.lighting.layers ??= [];
  const layers = S.lighting.layers;
  box.innerHTML = `<div class="row"><div><div class="label">Capas</div><div class="sub" style="margin:2px 0 0">Efectos que se dibujan <b>encima</b> del efecto base, como en iCUE. La de abajo queda arriba del todo. «Suma» y «Pantalla» dejan ver el fondo.</div></div><button class="btn small" id="addLayer">+ Nueva capa</button></div><div class="layer-list" style="display:grid;gap:10px"></div>`;
  const list = box.querySelector('.layer-list');
  if (!layers.length) list.append(el('div', { class: 'sub', style: 'margin:0' }, 'Sin capas. Prueba una escena de arriba o pulsa «Nueva capa».'));
  const touch = (l, effect) => { if (effect) l.dirty = true; saveLighting(); renderLightLayers(); };
  layers.forEach((l, i) => {
    const row = el('div', { class: 'lrow', 'data-off': String(!l.enabled) });
    const sw = el('button', { class: 'switch', role: 'switch', 'aria-label': 'Capa activa' }); setSwitch(sw, l.enabled);
    sw.onclick = () => { l.enabled = !l.enabled; touch(l, false); };
    const name = el('div', { class: 'lname' }, layerSummary(l)); name.onclick = () => { S.layerOpen = S.layerOpen === i ? -1 : i; renderLightLayers(); };
    const up = el('button', { class: 'btn ghost small', 'aria-label': 'Subir' }, '↑'), down = el('button', { class: 'btn ghost small', 'aria-label': 'Bajar' }, '↓');
    const move = d => { const j = i + d; if (j < 0 || j >= layers.length) return; [layers[i], layers[j]] = [layers[j], layers[i]]; S.layerOpen = j; touch(layers[j], false); };
    up.onclick = () => move(-1); down.onclick = () => move(1);
    const del = el('button', { class: 'btn danger small', 'aria-label': 'Quitar capa' }, '✕'); del.onclick = () => { layers.splice(i, 1); S.layerOpen = -1; touch(l, false); };
    row.append(sw, name, up, down, del); list.append(row);
    if (S.layerOpen === i) list.append(layerEditor(l, touch));
  });
  box.querySelector('#addLayer').onclick = () => {
    layers.push(layerOf({ mode: 'motion', kind: 'wave', colors: ['#ffffff'], width: 30, period: 4, sync: 'across' }, { zones: elements().map(e => e.id) }));
    S.layerOpen = layers.length - 1; saveLighting(); renderLightLayers();
  };
}

function layerEditor(l, touch) {
  const box = el('div', { class: 'ledit' });
  const fx = l.fx;
  const field = (label, ctl) => { const f = el('div', { class: 'field' }, `<div class="label">${esc(label)}</div>`); f.append(ctl); return f; };
  const range = (min, max, val, fmt, on) => {
    const wrap = el('div', { class: 'knob' }); const out = el('output'); const inp = el('input', { type: 'range', min, max, value: val });
    wrap.append(out, inp); const upd = knob(inp, out, fmt); inp.addEventListener('change', () => on(+inp.value)); return wrap;
  };
  // elements
  const z = el('div', { class: 'zchips' });
  elements().forEach(e => {
    const on = l.zones.includes(e.id);
    const b = el('button', { type: 'button', class: 'chip', 'aria-pressed': String(on) }, esc(e.name));
    b.onclick = () => { l.zones = on ? l.zones.filter(x => x !== e.id) : elements().map(x => x.id).filter(id => id === e.id || l.zones.includes(id)); touch(l, false); };
    z.append(b);
  });
  const all = el('button', { type: 'button', class: 'chip' }, 'Todos'); all.onclick = () => { l.zones = elements().map(x => x.id); touch(l, false); };
  z.prepend(all);
  box.append(field('Elementos', z));

  if (!l.editable) {
    box.append(el('div', { class: 'sub', style: 'margin:0' }, 'Este efecto viene de lighting.json y no se edita aquí; se conserva tal cual. Puedes cambiar elementos, mezcla y opacidad.'));
  } else {
    const fxSel = el('div', { class: 'seg' });
    seg(fxSel, LAYER_FX, layerFx(l), v => { setLayerFx(l, v); touch(l, true); });
    box.append(field('Efecto', fxSel));
    const isMotion = fx.mode === 'motion', usesColors = fx.mode !== 'rainbow';
    if (usesColors) {
      const n = fx.mode === 'static' ? 1 : Math.min(3, Math.max(1, fx.colorCount));
      const sw = el('div', { class: 'swatches', style: 'flex-wrap:wrap' });
      for (let k = 0; k < n; k++) {
        const lab = el('label', { class: 'sw', style: `--c:${fx.colors[k]}` }); const inp = el('input', { type: 'color', value: fx.colors[k], 'aria-label': `Color ${k + 1}` });
        inp.oninput = () => { lab.style.setProperty('--c', inp.value); fx.colors[k] = inp.value; l.dirty = true; saveLighting(); };
        lab.append(inp); sw.append(lab);
      }
      const minN = fx.mode === 'colors' ? 2 : 1;
      if (fx.mode !== 'static') {
        if (n < 3) { const add = el('button', { type: 'button', class: 'sw', style: '--c:transparent;display:grid;place-items:center;border-style:dashed;font-size:22px;color:var(--muted)', 'aria-label': 'Añadir color' }, '+'); add.onclick = () => { fx.colorCount = n + 1; touch(l, true); }; sw.append(add); }
        if (n > minN) { const rm = el('button', { type: 'button', class: 'btn ghost small' }, 'Quitar último'); rm.onclick = () => { fx.colorCount = n - 1; touch(l, true); }; sw.append(rm); }
      }
      box.append(field('Colores', sw));
    }
    if (isMotion) {
      const sy = el('div', { class: 'seg' }); seg(sy, [['together', 'Juntos'], ['across', 'Continuo'], ['stagger', 'Escalonado']], fx.sync, v => { fx.sync = v; touch(l, true); });
      box.append(field('Reparto entre elementos', sy));
      if (['wave', 'scanner', 'comet'].includes(fx.kind)) {
        box.append(field('Longitud', range(5, 100, fx.width, v => `${v} % del recorrido`, v => { fx.width = v; touch(l, true); })));
        const m = el('div', { class: 'row' }, `<span class="sub" style="margin:0">Espejo: del centro hacia fuera</span>`); const ms = el('button', { class: 'switch', role: 'switch', 'aria-label': 'Espejo' }); setSwitch(ms, fx.mirror); ms.onclick = () => { fx.mirror = !fx.mirror; touch(l, true); }; m.append(ms); box.append(m);
      }
    }
    if (fx.mode !== 'static') box.append(field('Velocidad', range(1, 30, fx.period, v => `Ciclo de ${v} s`, v => { fx.period = v; touch(l, true); })));
  }
  const blendSel = el('div', { class: 'seg' }); seg(blendSel, BLENDS, l.blend, v => { l.blend = v; touch(l, false); });
  const two = el('div', { class: 'two' });
  two.append(field('Mezcla', blendSel), field('Opacidad', range(0, 100, l.opacity, v => `${v} %`, v => { l.opacity = v; touch(l, false); })));
  box.append(two);
  return box;
}
