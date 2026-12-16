'use strict';
/* Lighting: ready-made scenes and layers.
   A layer is a whole lighting arrangement drawn over the base effect: it has its own groups, and each group its own
   effect, elements, order and direction, so one layer can run a comet one way and another layer the opposite way.
   Loaded after app.js (uses its globals: S, el, esc, seg, knob, setSwitch, toast, saveLighting, buildLighting, ...). */

const SCENE_COLORS = 10;
const padColors = c => { const o = [...c]; while (o.length < SCENE_COLORS) o.push('#ffffff'); return o; };
/** A complete element/group effect from the few fields a scene sets. */
const fxOf = (f = {}) => ({
  mode: 'static', colors: ['#ffffff'], colorCount: 1, animation: 'wave', across: true, period: 6, source: null, minTemp: 30, maxTemp: 40,
  kind: 'wave', sync: 'across', width: 30, mirror: false, reverse: false, ...f,
  ...(f.colors ? { colors: padColors(f.colors), colorCount: f.colorCount ?? f.colors.length } : { colors: padColors(['#ffffff']) }),
});
const groupOf2 = (fx, zones) => ({ gsrc: -1, dirty: true, editable: true, zones: [...zones], fx: fxOf(fx) });
const layerOf = (groups, extra = {}) => ({ src: -1, enabled: true, name: '', blend: 'add', opacity: 80, ...extra, groups });

/* scene layers: { blend, opacity, name?, groups: [{ fx, zones?: ids => ids }] } (or the short form { fx, blend, opacity }) */
const firstHalf = ids => ids.slice(0, Math.ceil(ids.length / 2));
const secondHalf = ids => ids.slice(Math.ceil(ids.length / 2));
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
    name: 'Cometas cruzados', desc: 'Una capa lanza un cometa cian en un sentido y otra uno magenta en el contrario',
    css: 'linear-gradient(90deg,#38e1ff,#0a0b14 50%,#ff2fd0)',
    base: { mode: 'static', colors: ['#05060f'] },
    layers: [
      { name: 'Ida', blend: 'add', opacity: 100, groups: [{ fx: { mode: 'motion', kind: 'comet', colors: ['#38e1ff'], width: 30, period: 3, sync: 'across' } }] },
      { name: 'Vuelta', blend: 'add', opacity: 100, groups: [{ fx: { mode: 'motion', kind: 'comet', colors: ['#ff2fd0'], width: 30, period: 3, sync: 'across', reverse: true } }] },
    ],
  },
  {
    name: 'Simetría', desc: 'Dos mitades que se miran: una ola va hacia un lado y la otra hacia el contrario',
    css: 'linear-gradient(90deg,#ffb347,#0a0b14 50%,#47c6ff)',
    base: { mode: 'static', colors: ['#04050c'] },
    layers: [{
      name: 'Mitades', blend: 'add', opacity: 100, groups: [
        { zones: firstHalf, fx: { mode: 'motion', kind: 'wave', colors: ['#ffb347'], width: 45, period: 3, sync: 'across' } },
        { zones: secondHalf, fx: { mode: 'motion', kind: 'wave', colors: ['#47c6ff'], width: 45, period: 3, sync: 'across', reverse: true } },
      ],
    }, { name: 'Brillos', blend: 'screen', opacity: 60, groups: [{ fx: { mode: 'motion', kind: 'sparkle', colors: ['#ffffff'], period: 2, sync: 'across' } }] }],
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
  const ids = elements().map(e => e.id);
  S.lighting.layers = sc.layers.map(l => {
    const groups = (l.groups ?? [{ fx: l.fx }]).map(g => groupOf2(g.fx, g.zones ? g.zones(ids) : ids));
    return layerOf(groups, { blend: l.blend, opacity: l.opacity, name: l.name ?? '' });
  });
  S.layerOpen = -1;
  buildLighting(); saveLighting();
  toast(`Escena «${sc.name}» aplicada`, 'ok');
}

/* ---------------- layers ---------------- */
const LAYER_FX = [['wave', 'Ola'], ['scanner', 'Escáner'], ['comet', 'Cometa'], ['sparkle', 'Destellos'], ['fire', 'Fuego'], ['rainbow', 'Arcoíris'], ['colors', 'Colores'], ['static', 'Fijo']];
const BLENDS = [['normal', 'Normal'], ['add', 'Suma'], ['screen', 'Pantalla'], ['multiply', 'Multiplicar'], ['lighten', 'Aclarar']];
const fxKey = g => g.fx.mode === 'motion' ? g.fx.kind : g.fx.mode;
const fxName = g => g.editable ? (LAYER_FX.find(([k]) => k === fxKey(g))?.[1] ?? 'Efecto') : 'Efecto de lighting.json';
const movesAlong = g => ['wave', 'scanner', 'comet', 'rainbow', 'colors'].includes(fxKey(g)) && !(fxKey(g) === 'colors' && g.fx.animation !== 'wave');
function setFx(g, v) {
  if (['wave', 'scanner', 'comet', 'sparkle', 'fire'].includes(v)) { g.fx.mode = 'motion'; g.fx.kind = v; }
  else { g.fx.mode = v; if (v === 'colors') { g.fx.animation = 'wave'; g.fx.colorCount = Math.max(2, g.fx.colorCount); } if (v === 'static') g.fx.colorCount = 1; }
}
const nameOfEl = id => elById(id)?.name ?? id;
const layerSummary = l => {
  const parts = l.groups.map(g => fxName(g) + (g.fx.reverse && movesAlong(g) ? ' ◂' : ''));
  const label = l.name || [...new Set(parts)].join(' + ');
  const n = new Set(l.groups.flatMap(g => g.zones)).size, all = n === elements().length;
  return `${esc(label)}<small>${l.groups.length > 1 ? l.groups.length + ' grupos · ' : ''}${all ? 'todos' : n + ' elem.'} · ${(BLENDS.find(([k]) => k === l.blend)?.[1] ?? l.blend).toLowerCase()} ${l.opacity} %</small>`;
};

function renderLightLayers() {
  const box = $('#layersCard'); if (!box || !S.lighting) return;
  S.lighting.layers ??= [];
  const layers = S.lighting.layers;
  box.innerHTML = `<div class="row"><div><div class="label">Capas</div><div class="sub" style="margin:2px 0 0">Cada capa es como una iluminación completa dibujada <b>encima</b> del efecto base, con sus propios grupos, orden y dirección: una puede ir hacia un lado y otra hacia el contrario. La de abajo queda arriba del todo.</div></div><div class="row" style="gap:8px"><button class="btn ghost small" id="layerFromBase" title="Crea una capa con los mismos grupos, orden y efectos que tiene ahora la base, para cambiarlos después">+ Capa desde la base</button><button class="btn small" id="addLayer">+ Nueva capa</button></div></div><div class="layer-list" style="display:grid;gap:10px"></div>`;
  const list = box.querySelector('.layer-list');
  if (!layers.length) list.append(el('div', { class: 'sub', style: 'margin:0' }, 'Sin capas. Prueba una escena de arriba o pulsa «Nueva capa».'));
  const touch = (l, effectGroup) => { if (effectGroup) effectGroup.dirty = true; saveLighting(); renderLightLayers(); };
  layers.forEach((l, i) => {
    const row = el('div', { class: 'lrow', 'data-off': String(!l.enabled) });
    const sw = el('button', { class: 'switch', role: 'switch', 'aria-label': 'Capa activa' }); setSwitch(sw, l.enabled);
    sw.onclick = () => { l.enabled = !l.enabled; touch(l); };
    const name = el('div', { class: 'lname' }, layerSummary(l)); name.onclick = () => { S.layerOpen = S.layerOpen === i ? -1 : i; renderLightLayers(); };
    const up = el('button', { class: 'btn ghost small', 'aria-label': 'Subir' }, '↑'), down = el('button', { class: 'btn ghost small', 'aria-label': 'Bajar' }, '↓');
    const move = d => { const j = i + d; if (j < 0 || j >= layers.length) return; [layers[i], layers[j]] = [layers[j], layers[i]]; S.layerOpen = j; touch(layers[j]); };
    up.onclick = () => move(-1); down.onclick = () => move(1);
    const dup = el('button', { class: 'btn ghost small', 'aria-label': 'Duplicar capa', title: 'Duplicar: una copia completa que puedes cambiar' }, '⧉'); dup.onclick = () => { layers.splice(i + 1, 0, cloneLayer(l)); S.layerOpen = i + 1; touch(l); };
    const del = el('button', { class: 'btn danger small', 'aria-label': 'Quitar capa' }, '✕'); del.onclick = () => { layers.splice(i, 1); S.layerOpen = -1; touch(l); };
    row.append(sw, name, up, down, dup, del); list.append(row);
    if (S.layerOpen === i) list.append(layerEditor(l, touch));
  });
  box.querySelector('#layerFromBase').onclick = () => {
    layers.push(layerFromBase()); S.layerOpen = layers.length - 1; saveLighting(); renderLightLayers();
    toast('Capa creada con la configuración de la base: cámbiala a tu gusto', 'ok');
  };
  box.querySelector('#addLayer').onclick = () => {
    layers.push(layerOf([groupOf2({ mode: 'motion', kind: 'wave', colors: ['#ffffff'], width: 30, period: 4, sync: 'across' }, elements().map(e => e.id))]));
    S.layerOpen = layers.length - 1; saveLighting(); renderLightLayers();
  };
}

/** A complete copy of a layer (groups, elements, order, effects): everything counts as new and edited. */
function cloneLayer(l) {
  const c = JSON.parse(JSON.stringify(l));
  c.src = -1; c.name = (l.name || '').trim() ? `${l.name} (copia)` : '';
  c.groups.forEach(g => { g.gsrc = -1; g.dirty = true; });
  return c;
}
/** A layer that starts as a copy of how the base is set up now (same groups, same order, same effects). */
function layerFromBase() {
  const byGroup = new Map(), groups = [];
  elements().forEach(e => {
    const key = e.group || ('solo:' + e.id);
    if (!byGroup.has(key)) { const g = { first: e, ids: [] }; byGroup.set(key, g); groups.push(g); }
    byGroup.get(key).ids.push(e.id);
  });
  const supported = ['rainbow', 'colors', 'static', 'motion'];
  return layerOf(groups.map(({ first, ids }) => {
    const fx = fxOf({ ...settingsOf(first) });
    if (!supported.includes(fx.mode)) { fx.mode = 'static'; fx.colorCount = 1; }
    return { gsrc: -1, dirty: true, editable: true, zones: ids, fx };
  }), { blend: 'normal', opacity: 100 });
}

const field = (label, ctl) => { const f = el('div', { class: 'field' }, `<div class="label">${esc(label)}</div>`); f.append(ctl); return f; };
function range(min, max, val, fmt, on) {
  const wrap = el('div', { class: 'knob' }); const out = el('output'); const inp = el('input', { type: 'range', min, max, value: val });
  wrap.append(out, inp); knob(inp, out, fmt); inp.addEventListener('change', () => on(+inp.value)); return wrap;
}
function toggle(text, on, set) {
  const row = el('div', { class: 'row' }, `<span class="sub" style="margin:0">${esc(text)}</span>`);
  const sw = el('button', { class: 'switch', role: 'switch', 'aria-label': text }); setSwitch(sw, on); sw.onclick = set; row.append(sw); return row;
}

function layerEditor(l, touch) {
  const box = el('div', { class: 'ledit' });
  // the layer as a whole
  const nameInp = el('input', { type: 'text', value: l.name, placeholder: 'Nombre (opcional)', 'aria-label': 'Nombre de la capa' });
  nameInp.onchange = () => { l.name = nameInp.value.trim(); touch(l); };
  box.append(field('Nombre', nameInp));
  const blendSel = el('div', { class: 'seg' }); seg(blendSel, BLENDS, l.blend, v => { l.blend = v; touch(l); });
  const two = el('div', { class: 'two' });
  two.append(field('Mezcla', blendSel), field('Opacidad', range(0, 100, l.opacity, v => `${v} %`, v => { l.opacity = v; touch(l); })));
  box.append(two);
  // its groups
  l.groups.forEach((g, gi) => box.append(groupEditor(l, g, gi, touch)));
  const add = el('button', { class: 'btn small', type: 'button' }, '+ Añadir grupo a esta capa');
  add.onclick = () => {
    const used = new Set(l.groups.flatMap(x => x.zones));
    const last = l.groups.at(-1);
    l.groups.push(groupOf2(last ? { ...last.fx, reverse: !last.fx.reverse } : { mode: 'motion', kind: 'wave', colors: ['#ffffff'], period: 4 }, elements().map(e => e.id).filter(id => !used.has(id))));
    touch(l);
  };
  box.append(add);
  return box;
}

function groupEditor(l, g, gi, touch) {
  const fx = g.fx;
  const card = el('div', { class: 'lgroup' });
  const head = el('div', { class: 'row' }, `<div class="label">Grupo ${gi + 1} · ${esc(fxName(g))}${g.fx.reverse && movesAlong(g) ? ' (al revés)' : ''}</div>`);
  if (l.groups.length > 1) { const del = el('button', { class: 'btn danger small', type: 'button' }, 'Quitar grupo'); del.onclick = () => { l.groups.splice(gi, 1); touch(l); }; head.append(del); }
  card.append(head);

  // elements of this group, in the order the pattern runs across them
  const zl = el('div', { class: 'zlist' });
  if (!g.zones.length) zl.append(el('div', { class: 'sub', style: 'margin:0' }, 'Sin elementos: añade alguno abajo.'));
  g.zones.forEach((id, k) => {
    const r = el('div', { class: 'zrow' }, `<span class="zn">${k + 1}</span><span class="zt">${esc(nameOfEl(id))}</span>`);
    const mv = d => { const j = k + d; if (j < 0 || j >= g.zones.length) return; [g.zones[k], g.zones[j]] = [g.zones[j], g.zones[k]]; touch(l, g.editable ? g : null); };
    const up = el('button', { class: 'btn ghost small', type: 'button', 'aria-label': 'Antes' }, '↑'), down = el('button', { class: 'btn ghost small', type: 'button', 'aria-label': 'Después' }, '↓');
    up.onclick = () => mv(-1); down.onclick = () => mv(1);
    const rm = el('button', { class: 'btn ghost small', type: 'button', 'aria-label': 'Quitar del grupo' }, '✕'); rm.onclick = () => { g.zones.splice(k, 1); touch(l); };
    r.append(up, down, rm); zl.append(r);
  });
  card.append(field('Elementos y orden (el primero va delante)', zl));
  const others = elements().filter(e => !g.zones.includes(e.id));
  if (others.length) {
    const chips = el('div', { class: 'zchips' });
    others.forEach(e => {
      const owner = l.groups.findIndex(x => x !== g && x.zones.includes(e.id));
      const b = el('button', { type: 'button', class: 'chip', title: owner >= 0 ? `Está en el grupo ${owner + 1}: se mueve a este` : 'Añadir a este grupo' }, `+ ${esc(e.name)}${owner >= 0 ? ` <small style="opacity:.6">(g${owner + 1})</small>` : ''}`);
      b.onclick = () => { l.groups.forEach(x => { x.zones = x.zones.filter(id => id !== e.id); }); g.zones.push(e.id); touch(l); };
      chips.append(b);
    });
    const all = el('button', { type: 'button', class: 'chip' }, '+ Todos'); all.onclick = () => { l.groups.forEach(x => { x.zones = x.zones.filter(id => !others.some(o => o.id === id)); }); g.zones.push(...others.map(o => o.id)); touch(l); };
    chips.prepend(all); card.append(field('Añadir elementos', chips));
  }

  // its effect
  if (!g.editable) {
    card.append(el('div', { class: 'sub', style: 'margin:0' }, 'Este efecto viene de lighting.json y no se edita aquí; se conserva tal cual. Puedes cambiar sus elementos y su orden.'));
    return card;
  }
  const fxSel = el('div', { class: 'seg' }); seg(fxSel, LAYER_FX, fxKey(g), v => { setFx(g, v); touch(l, g); });
  card.append(field('Efecto', fxSel));
  const isMotion = fx.mode === 'motion';
  if (fx.mode !== 'rainbow') {
    const n = fx.mode === 'static' ? 1 : Math.min(3, Math.max(1, fx.colorCount));
    const sw = el('div', { class: 'swatches', style: 'flex-wrap:wrap' });
    for (let k = 0; k < n; k++) {
      const lab = el('label', { class: 'sw', style: `--c:${fx.colors[k]}` }); const inp = el('input', { type: 'color', value: fx.colors[k], 'aria-label': `Color ${k + 1}` });
      inp.oninput = () => { lab.style.setProperty('--c', inp.value); fx.colors[k] = inp.value; g.dirty = true; saveLighting(); };
      lab.append(inp); sw.append(lab);
    }
    const minN = fx.mode === 'colors' ? 2 : 1;
    if (fx.mode !== 'static') {
      if (n < 3) { const add = el('button', { type: 'button', class: 'sw', style: '--c:transparent;display:grid;place-items:center;border-style:dashed;font-size:22px;color:var(--muted)', 'aria-label': 'Añadir color' }, '+'); add.onclick = () => { fx.colorCount = n + 1; touch(l, g); }; sw.append(add); }
      if (n > minN) { const rm = el('button', { type: 'button', class: 'btn ghost small' }, 'Quitar último'); rm.onclick = () => { fx.colorCount = n - 1; touch(l, g); }; sw.append(rm); }
    }
    card.append(field('Colores', sw));
  }
  if (isMotion) {
    const sy = el('div', { class: 'seg' }); seg(sy, [['together', 'Juntos'], ['across', 'Continuo'], ['stagger', 'Escalonado']], fx.sync, v => { fx.sync = v; touch(l, g); });
    card.append(field('Reparto entre elementos', sy));
    if (['wave', 'scanner', 'comet'].includes(fx.kind)) {
      card.append(field('Longitud', range(5, 100, fx.width, v => `${v} % del recorrido`, v => { fx.width = v; touch(l, g); })));
      card.append(toggle('Espejo: del centro hacia fuera', fx.mirror, () => { fx.mirror = !fx.mirror; touch(l, g); }));
    }
  }
  if (movesAlong(g)) card.append(toggle('Invertir la dirección (al revés a lo largo del orden)', fx.reverse, () => { fx.reverse = !fx.reverse; touch(l, g); }));
  if (fx.mode !== 'static') card.append(field('Velocidad', range(1, 30, fx.period, v => `Ciclo de ${v} s`, v => { fx.period = v; touch(l, g); })));
  return card;
}
