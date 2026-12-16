'use strict';
/* CorsairLink — interface. Talks to the app through WebView2 messages (see Ui/WebWindow.cs).
   Outside the app (a normal browser) mock.js provides demo data so the UI can be previewed. */

const $ = s => document.querySelector(s);
const $$ = s => [...document.querySelectorAll(s)];
const el = (tag, attrs = {}, html = '') => { const e = document.createElement(tag); Object.entries(attrs).forEach(([k, v]) => k in e && typeof v !== 'string' ? e[k] = v : e.setAttribute(k, v)); e.innerHTML = html; return e; };
const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
const reduce = matchMedia('(prefers-reduced-motion: reduce)').matches;
const clone = o => JSON.parse(JSON.stringify(o));
const clamp = (v, a, b) => Math.max(a, Math.min(b, v));

/* ---------------- bridge ---------------- */
const bridge = {
  send(msg) { window.chrome?.webview ? window.chrome.webview.postMessage(msg) : window.mockBridge?.receive(msg); },
  on(handler) { window.chrome?.webview ? window.chrome.webview.addEventListener('message', e => handler(e.data)) : (window.mockBridgeHandler = handler); },
};

/* ---------------- state ---------------- */
const S = {
  fans: null, savedFans: '', status: null, lighting: null, profiles: [], gradients: [], gpuRgb: null, startup: null, lcd: null,
  leds: {}, view: 'dash', drawer: -1, drawerCurve: null, curve: null,
  sel: new Set(), hist: { cpu: [], gpu: [], liq: [] }, minmax: {}, rpmHist: {}, drag: -1,
};
const dirty = () => S.fans && JSON.stringify(S.fans) !== S.savedFans;

bridge.on(msg => {
  switch (msg.type) {
    case 'init':
      S.fans = msg.fans; S.savedFans = JSON.stringify(msg.fans);
      S.lighting = msg.lighting; S.profiles = msg.profiles || []; S.gradients = msg.gradients || []; S.gpuRgb = msg.gpuRgb || null; S.startup = msg.startup || null; S.lcd = msg.lcd || null; renderLcd();
      if (!S.curve || !findCurve(S.curve)) S.curve = S.fans.curves.find(c => c.type === 'graph')?.name ?? S.fans.curves[0]?.name;
      S.sel = new Set(S.lighting.elements.slice(0, 1).map(e => e.id));
      buildFans(); buildCurveList(); renderEditor(); buildLighting(); renderProfiles(); renderStartup(); updateSaveBar(); ledStream();
      break;
    case 'status': { const first = !S.status; S.status = msg.status; S.calibrating = msg.calibrating ?? null; if (first && S.fans) buildCurveList(); onStatus(); newFansChanged(msg.newFans); break; }
    case 'calib': onCalib(msg); break;
    case 'calibDone': onCalibDone(msg); break;
    case 'leds': S.leds = msg.zones; drawAllLeds(); break;
    case 'saved':
      if (msg.ok) { S.fans = msg.fans; S.savedFans = JSON.stringify(msg.fans); toast('Ventiladores guardados', 'ok'); buildFans(); buildCurveList(); renderEditor(); }
      else toast('No se ha guardado:\n• ' + msg.errors.join('\n• '), 'error');
      updateSaveBar(); break;
    case 'profiles': S.profiles = msg.profiles; renderProfiles(); break;
    case 'lcd': S.lcd = msg.lcd; renderLcd(); break;
    case 'lcdPreview': lcdState(msg.state); lcdAnim(msg.anim); break;
    case 'lcdMedia': lcdOnMedia(msg); break;
    case 'perf': S.perf = msg; renderPerf(); break;
    case 'lcdLayouts': lcdOnLayouts(msg); break;
    case 'lcdRendered': lcdOnRendered(msg); break;
    case 'startup': S.startup = msg.startup; renderStartup(); break;
    case 'gradients': S.gradients = msg.gradients; if (S.lighting) renderLightPanel(); break;
    case 'toast': toast(msg.text, msg.kind); break;
    case 'version': S.app = msg; setVersion(msg.version); if (msg.update) showUpdate(msg.update); renderSettings(); break;
    case 'update': showUpdate(msg.update); break;
    case 'updateChecked': checkingUpdate = false; S.app = { ...S.app, version: msg.version, lastChecked: msg.lastChecked }; setVersion(msg.version); if (msg.update) { updLater = false; showUpdate(msg.update); toast('Hay una versión nueva: ' + msg.update.version, 'ok'); } else toast('Ya tienes la última versión (v' + msg.version + ')', 'ok'); renderSettings(); break;
    case 'updateProgress': updProgress(msg); break;
    case 'updateError': updFail(msg.text); break;
    case 'identified': $('#identify').disabled = false; break;
    case 'colorTest': $('#colorTest').disabled = true; toast(`Prueba de color ${msg.step}/${msg.total}: todas las luces en ${msg.name}`); break;
    case 'colorTestDone': $('#colorTest').disabled = false; toast('Prueba terminada: tus luces vuelven a su configuración', 'ok'); break;
  }
});

/* ---------------- updates (GitHub releases) ---------------- */
let updLater = false, checkingUpdate = false, updInfo = null;
const setVersion = v => { $('#ver').textContent = 'v' + v; };
// release notes are Markdown-ish: headings, bullets, plain lines. Everything is escaped first.
function notesHtml(md) {
  const out = []; let inList = false;
  const close = () => { if (inList) { out.push('</ul>'); inList = false; } };
  for (const raw of String(md || '').split(/\r?\n/)) {
    const line = raw.trim();
    if (!line) { close(); continue; }
    const li = line.match(/^[-*+]\s+(.*)/), h = line.match(/^#{1,6}\s+(.*)/);
    const inline = t => esc(t).replace(/\*\*(.+?)\*\*/g, '<b>$1</b>').replace(/`(.+?)`/g, '<code>$1</code>');
    if (li) { if (!inList) { out.push('<ul>'); inList = true; } out.push('<li>' + inline(li[1]) + '</li>'); }
    else { close(); out.push(h ? '<h4>' + inline(h[1]) + '</h4>' : '<p>' + inline(line) + '</p>'); }
  }
  close(); return out.join('') || '<p class="muted">Sin notas de versión.</p>';
}
function showUpdate(u) {
  updInfo = u; if (updLater) return;
  $('#updTitle').textContent = `Nueva versión ${u.version} disponible` + (u.name && u.name !== u.version && u.name !== 'v' + u.version ? ` · ${u.name}` : '');
  $('#updWhen').textContent = (u.publishedAt ? 'Publicada el ' + new Date(u.publishedAt).toLocaleDateString('es-ES') + ' · ' : '') + (u.size ? (u.size / 1048576).toFixed(1) + ' MB' : '');
  $('#updNotes').innerHTML = notesHtml(u.notes);
  $('#upd').hidden = false; renderSettings();
}
function updProgress(m) {
  $('#updBar').hidden = false; $('#updBar i').style.width = m.pct + '%';
  $('#updGo').textContent = m.restarting ? 'Reiniciando…' : `Descargando ${m.pct} %`;
}
function updFail(text) {
  $('#updErr').textContent = 'No se pudo actualizar: ' + text; $('#updBar').hidden = true;
  $('#updGo').disabled = false; $('#updLater').disabled = false; $('#updGo').textContent = 'Reintentar';
}
$('#updGo').onclick = () => {
  $('#updGo').disabled = true; $('#updLater').disabled = true; $('#updErr').textContent = ''; $('#updGo').textContent = 'Descargando 0 %';
  bridge.send({ type: 'installUpdate' });
};
$('#updLater').onclick = () => { updLater = true; $('#upd').hidden = true; };
$('#ver').onclick = () => show('settings');
function checkUpdateNow() { if (checkingUpdate) return; checkingUpdate = true; toast('Buscando actualizaciones…'); bridge.send({ type: 'checkUpdate' }); }

/* ---------------- settings view ---------------- */
/* ---------------- performance (Settings) ---------------- */
function renderPerf() {
  const p = S.perf, c = $('#perfCard'); if (!p || !c) return;
  const forced = p.forced?.length ? p.forced.join(' y ') : 'ninguno';
  const slowable = (p.hardware || []).filter(h => !(p.forced || []).includes(h));
  c.innerHTML = `<div class="label">Rendimiento</div>
    <div class="sub" style="margin:2px 0 8px">Menos lecturas y menos fotogramas gastan menos CPU. Los valores por defecto (1 s y 20 fps) ya son muy ligeros.</div>
    <div class="knob"><div class="label">Lectura de sensores de CPU y GPU</div><output id="o-perfSens"></output><input type="range" id="perfSens" min="1" max="5" step="1" value="${p.sensorSeconds}"></div>
    <div class="flow ${p.sensorSeconds > 1 && !slowable.length ? 'bad' : ''}" style="margin:8px 0 14px">
      <b>El radiador no se toca:</b> los ventiladores y la bomba del iCUE LINK, y el líquido, se leen siempre cada segundo.
      Ahora mismo se leen cada segundo por alimentar al radiador: <b>${esc(forced)}</b>.
      ${slowable.length ? `Con este ajuste solo se alargaría la lectura de: <b>${esc(slowable.join(', '))}</b>.` : '<b>Con tu configuración actual este ajuste no ahorra nada</b>, porque todo lo que se lee influye en el radiador.'}
      Si la temperatura pasa de 75 °C o salta 3 °C, todo vuelve a leerse cada segundo.</div>
    <div class="knob"><div class="label">Fotogramas por segundo de las luces (máximo)</div><output id="o-perfFps"></output><input type="range" id="perfFps" min="${p.minFps}" max="${p.maxFps}" step="1" value="${p.lightingFps}"></div>
    <div class="sub" style="margin:8px 0 0">Las animaciones de la pantalla LCD tienen su propio ajuste en el editor de diseños.</div>`;
  knob($('#perfSens'), $('#o-perfSens'), v => v === 1 ? 'cada 1 s (normal)' : `cada ${v} s`);
  knob($('#perfFps'), $('#o-perfFps'), v => `${v} fps`);
  $('#perfSens').addEventListener('change', e => bridge.send({ type: 'setPerf', sensorSeconds: +e.target.value }));
  $('#perfFps').addEventListener('change', e => bridge.send({ type: 'setPerf', lightingFps: +e.target.value }));
}

function renderSettings() {
  const a = S.app, c = $('#updateCard'); if (!a || !c) return;
  const when = a.lastChecked ? 'Última comprobación: ' + new Date(a.lastChecked).toLocaleString('es-ES') : 'Aún sin comprobar';
  c.innerHTML = `<div class="row"><div><div class="label">Actualizaciones</div>
      <div style="font-size:15px;font-weight:600;margin-top:3px">Versión ${esc(a.version)} ${updInfo ? `<span class="tag ok">Nueva: ${esc(updInfo.version)}</span>` : '<span class="tag">Estás al día</span>'}</div>
      <div class="sub" style="margin:2px 0 0">${esc(when)} · fuente: github.com/${esc(a.repo)}</div></div>
      <div class="acts">${updInfo ? '<button class="btn small" id="setShowUpd">Ver cambios</button>' : ''}<button class="btn ghost small" id="setCheck">Buscar ahora</button></div></div>
    <div class="row"><div><div style="font-size:14px;font-weight:600">Buscar automáticamente</div>
      <div class="sub" style="margin:2px 0 0">Al arrancar y cada 6 horas. Solo consulta GitHub; instalar siempre lo decides tú.</div></div>
      <button class="switch" role="switch" id="autoUpdSw" aria-label="Buscar actualizaciones automáticamente"></button></div>`;
  setSwitch($('#autoUpdSw'), !!a.autoUpdate);
  $('#autoUpdSw').onclick = () => bridge.send({ type: 'setAutoUpdate', on: !S.app.autoUpdate });
  $('#setCheck').onclick = checkUpdateNow;
  $('#setShowUpd') && ($('#setShowUpd').onclick = () => { updLater = false; showUpdate(updInfo); show('dash'); $('main').scrollTop = 0; });
  $('#dataCard').innerHTML = `<div class="row"><div><div class="label">Datos</div>
      <div style="font-size:15px;font-weight:600;margin-top:3px">Configuración y registro</div>
      <div class="sub" style="margin:2px 0 0"><code>${esc(a.dataDir)}</code></div></div>
      <div class="acts"><button class="btn ghost small" id="openData">Abrir carpeta</button><button class="btn ghost small" id="openLog">Ver registro</button><button class="btn ghost small" id="openRepo">GitHub</button></div></div>`;
  $('#openData').onclick = () => bridge.send({ type: 'openData' });
  $('#openLog').onclick = () => bridge.send({ type: 'openLog' });
  $('#openRepo').onclick = () => bridge.send({ type: 'openRepo' });
  renderPerf();
}

/* ---------------- helpers ---------------- */
const findCurve = name => S.fans?.curves.find(c => c.name.toLowerCase() === String(name).toLowerCase());
const sensorList = () => S.status?.allSensors ?? [];
const sensorById = id => sensorList().find(s => s.id.toLowerCase() === String(id).toLowerCase());
const sensorName = id => sensorById(id)?.name ?? id ?? '—';
const ctrlStatus = name => S.status?.controls.find(c => c.name.toLowerCase() === name.toLowerCase());
const curveValue = name => { const v = S.status?.curves ?? {}; const k = Object.keys(v).find(x => x.toLowerCase() === String(name).toLowerCase()); return k ? v[k] : null; };
const interp = (pts, t) => { if (!pts.length) return 0; if (t <= pts[0][0]) return pts[0][1]; for (let i = 1; i < pts.length; i++) if (t <= pts[i][0]) return pts[i - 1][1] + (pts[i][1] - pts[i - 1][1]) * (t - pts[i - 1][0]) / (pts[i][0] - pts[i - 1][0] || 1); return pts.at(-1)[1]; };
const fmt = (v, d = 0) => v == null || Number.isNaN(v) ? '—' : Number(v).toFixed(d);
const deviceLabel = c => c.device === 'core' ? `Commander CORE · puerto ${c.channel}` : c.device === 'gpu' ? `RTX 4090 · ventilador ${c.channel + 1}` : `iCUE LINK · canal ${c.channel}`;
const zoneOf = c => c.device === 'core' ? `core.port${c.channel}` : c.device === 'link' ? (c.isPump ? `link.ch${c.channel}.pump` : `link.ch${c.channel}`) : null;
const kindOf = c => c.isPump ? 'pump' : c.device === 'gpu' ? 'gpu' : 'fan';

function toast(text, kind = 'info') {
  const t = el('div', { class: `toast ${kind}` }); t.textContent = text; $('#toasts').append(t);
  setTimeout(() => t.remove(), kind === 'error' ? 9000 : 3500);
}

function knob(input, output, format) {
  const upd = () => { input.style.setProperty('--fill', (input.value - input.min) / (input.max - input.min) * 100 + '%'); if (output) output.textContent = format(+input.value); };
  input.addEventListener('input', upd); upd(); return upd;
}
function setSwitch(btn, on) { btn.setAttribute('aria-checked', on ? 'true' : 'false'); }
function seg(container, options, current, onPick) {
  container.innerHTML = '';
  options.forEach(([value, label]) => {
    const b = el('button', { type: 'button', 'aria-pressed': String(value === current) }, esc(label));
    b.onclick = () => onPick(value); container.append(b);
  });
}

/* ---------------- navigation ---------------- */
function show(view) {
  S.view = view;
  $$('.nav').forEach(n => n.dataset.view === view ? n.setAttribute('aria-current', 'page') : n.removeAttribute('aria-current'));
  $$('.view').forEach(v => v.classList.toggle('on', v.id === view));
  if (view === 'curves') renderEditor();
  ledStream();
  lcdViewChanged();
}
$$('.nav').forEach(b => b.addEventListener('click', () => show(b.dataset.view)));
function ledStream() { bridge.send({ type: 'leds', on: S.view === 'dash' || S.view === 'light' || S.drawer >= 0 }); }

/* ---------------- gauges ---------------- */
function gaugeHTML(id, title, color1, color2) {
  return `<div class="ring"><svg viewBox="0 0 120 120" width="118" height="118" aria-hidden="true">
    <defs><linearGradient id="gr-${id}" x1="0" y1="0" x2="1" y2="1"><stop offset="0" stop-color="${color1}"/><stop offset="1" stop-color="${color2}"/></linearGradient></defs>
    <circle cx="60" cy="60" r="50" fill="none" stroke="rgba(255,255,255,.07)" stroke-width="10" stroke-dasharray="235.6 314.2" stroke-linecap="round"/>
    <circle class="arc" cx="60" cy="60" r="50" fill="none" stroke="url(#gr-${id})" stroke-width="10" stroke-dasharray="0 314.2" stroke-linecap="round" style="transition:stroke-dasharray .9s cubic-bezier(.2,.8,.2,1);filter:drop-shadow(0 0 8px ${color2}88)"/>
  </svg><div class="val"><div><b>--</b><small>°C</small></div></div></div>
  <div class="meta"><div class="label gt">${title}</div><div class="big"></div><svg class="trend" viewBox="0 0 170 38" preserveAspectRatio="none" aria-hidden="true"><path fill="none" stroke="${color1}" stroke-width="2"/></svg></div>`;
}
$('#g-cpu').innerHTML = gaugeHTML('cpu', 'CPU', '#ffb547', '#ff5468');
$('#g-gpu').innerHTML = gaugeHTML('gpu', 'GPU', '#3dffb0', '#38e1ff');
$('#g-liq').innerHTML = gaugeHTML('liq', 'Líquido', '#38e1ff', '#8b5cff');

function pickSensors() {
  const all = sensorList().filter(s => s.value != null);
  const cpu = all.find(s => /cpu\//i.test(s.id) && /package/i.test(s.name)) ?? all.find(s => /cpu\//i.test(s.id));
  const gpu = all.find(s => /^\/gpu-/i.test(s.id) && /core/i.test(s.name) && !/hot/i.test(s.name)) ?? all.find(s => /^\/gpu-/i.test(s.id));
  const liq = all.find(s => /^corsair\/link\/temperature\//i.test(s.id)) ?? all.find(s => /^corsair\//i.test(s.id));
  return { cpu, gpu, liq };
}
function setGauge(id, sensor, min, max, title) {
  const g = $('#g-' + id);
  g.querySelector('.gt').textContent = title;
  if (!sensor) { g.querySelector('.val b').textContent = '--'; g.querySelector('.big').textContent = 'sin sensor'; return; }
  const val = sensor.value, f = clamp((val - min) / (max - min), 0, 1);
  g.querySelector('.arc').setAttribute('stroke-dasharray', `${235.6 * f} 314.2`);
  g.querySelector('.val b').textContent = fmt(val, id === 'liq' ? 1 : 0);
  const mm = S.minmax[id] ??= { min: val, max: val }; mm.min = Math.min(mm.min, val); mm.max = Math.max(mm.max, val);
  g.querySelector('.big').innerHTML = `${esc(sensor.name.replace(/^(12th Gen |NVIDIA GeForce )/, ''))}<br>sesión <b style="color:var(--text)">${fmt(mm.min, id === 'liq' ? 1 : 0)} – ${fmt(mm.max, id === 'liq' ? 1 : 0)} °C</b>`;
  const h = S.hist[id]; h.push(val); if (h.length > 60) h.shift();
  const lo = Math.min(...h) - 1, hi = Math.max(...h) + 1;
  g.querySelector('.trend path').setAttribute('d', h.map((v, i) => `${i ? 'L' : 'M'}${i * 170 / 59},${38 - (v - lo) / (hi - lo) * 36}`).join(''));
}

/* ---------------- fan cards ---------------- */
function bladesSVG(kind) {
  if (kind === 'pump') return `<svg class="blades" viewBox="0 0 54 54" aria-hidden="true"><circle cx="27" cy="27" r="20" fill="rgba(255,255,255,.08)" stroke="rgba(255,255,255,.3)"/><circle cx="27" cy="27" r="8" fill="rgba(255,255,255,.25)"/><path d="M27 12v6M27 36v6M12 27h6M36 27h6" stroke="rgba(255,255,255,.35)" stroke-width="2"/></svg>`;
  const n = kind === 'gpu' ? 11 : 7;
  return `<svg class="blades" viewBox="0 0 54 54" aria-hidden="true">${Array.from({ length: n }, (_, k) => `<path transform="rotate(${k * 360 / n} 27 27)" d="M27 27 C 27 15, 34 9, 40 10 C 36 16, 33 22, 27 27Z" fill="rgba(235,240,255,${kind === 'gpu' ? .6 : .75})"/>`).join('')}<circle cx="27" cy="27" r="6" fill="#1a1d2e" stroke="rgba(255,255,255,.35)"/></svg>`;
}
function buildFans() {
  const box = $('#fans'); box.innerHTML = '';
  S.fans.controls.forEach((c, i) => {
    const card = el('div', { class: 'card fan', role: 'button', tabindex: '0', 'aria-label': `${c.name}: ver curva y detalle` });
    card.innerHTML = `<div class="fanviz"><canvas class="leds" width="156" height="156"></canvas>${bladesSVG(kindOf(c))}</div>
      <div style="min-width:0"><div class="name">${esc(c.name)}</div><div class="rpm"><span>—</span><small>RPM</small></div>
      <div class="bar"><i></i></div><div class="foot"><span class="cv">${esc(c.manual != null ? 'Manual' : c.curve)}</span><span class="pct">—</span></div></div>`;
    card.onclick = () => openDrawer(i);
    card.onkeydown = e => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); openDrawer(i); } };
    box.append(card);
  });
  onStatus();
}

function onStatus() {
  const st = S.status; if (!st || !S.fans) return;
  const { cpu, gpu, liq } = pickSensors();
  setGauge('cpu', cpu, 25, 100, 'CPU'); setGauge('gpu', gpu, 25, 90, 'GPU'); setGauge('liq', liq, 25, 45, 'Líquido');

  // health pill + guardian
  const alerts = st.alerts ?? [];
  const bad = st.problem || alerts.some(a => a.level !== 'info' && a.level !== 0);
  $('#health').classList.toggle('bad', !!bad);
  $('#health div').innerHTML = bad ? `<b>${esc(alerts[0]?.title ?? st.problem)}</b><br>${esc(alerts[0]?.action ?? '')}` : `Controlando<br><b>${esc(st.devices.map(d => d.replace(/\s*\(.*\)/, '')).join(' · ') || '—')}</b>`;
  renderGuardian(alerts, st.events ?? []);
  renderBeast(st.beast);

  let failsafe = 0;
  $$('#fans .fan').forEach((card, i) => {
    const c = S.fans.controls[i], s = ctrlStatus(c.name);
    if (!s) { card.classList.add('off'); card.querySelector('.pct').textContent = c.enabled ? 'guarda para aplicar' : 'sin controlar'; return; }
    card.classList.remove('off');
    card.classList.toggle('failsafe', s.failSafe || !!s.boost);
    if (s.failSafe) failsafe++;
    card.querySelector('.rpm span').textContent = s.rpm ?? '—';
    card.querySelector('.pct').textContent = (s.boost ? '⚡ ' : '') + fmt(s.percent) + ' %';
    card.querySelector('.bar i').style.setProperty('--p', s.percent + '%');
    card.querySelector('.blades').style.setProperty('--dur', spinDuration(s.rpm));
    (S.rpmHist[c.name] ??= []).push(s.rpm ?? 0); if (S.rpmHist[c.name].length > 60) S.rpmHist[c.name].shift();
  });
  $('#fanSummary').textContent = `${S.status.controls.length} controlados · ${failsafe} en fail-safe · pulsa uno para ver su curva`;
  if (S.view === 'curves' && S.drag < 0) renderEditorLive();
  updateDrawer();
}
const spinDuration = rpm => reduce || !rpm ? '0s' : Math.max(.12, 60 / rpm * 3).toFixed(2) + 's';

/* ---------------- guardian card ---------------- */
function renderGuardian(alerts, events) {
  let box = $('#guardian');
  if (!box) {
    box = el('div', { class: 'card', id: 'guardian', style: 'padding:18px 22px;margin-bottom:22px;display:grid;grid-template-columns:auto 1fr auto;gap:18px;align-items:center' });
    $('#dash .gauges').after(box);
  }
  const g = S.fans?.guardian ?? {};
  const ok = alerts.length === 0;
  box.style.borderColor = ok ? '' : alerts.some(a => a.level === 'critical' || a.level === 2) ? 'rgba(255,84,104,.5)' : 'rgba(255,181,71,.45)';
  box.innerHTML = `<div style="width:46px;height:46px;border-radius:14px;display:grid;place-items:center;background:${ok ? 'rgba(61,255,176,.12)' : 'rgba(255,84,104,.14)'}">
      <svg width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="${ok ? '#3dffb0' : '#ff5468'}" stroke-width="2"><path d="M12 3l8 3v6c0 5-3.5 8-8 9-4.5-1-8-4-8-9V6l8-3Z"/>${ok ? '<path d="m8.5 12 2.5 2.5 4.5-5"/>' : '<path d="M12 8v5M12 16.5v.5"/>'}</svg></div>
    <div><div class="label">Vigilante ${g.enabled === false ? '· desactivado' : ''}</div>
      ${ok ? `<div style="font-size:15px;font-weight:600;margin-top:3px">Todo correcto</div><div class="sub" style="margin:2px 0 0">Modo bestia si CPU ≥ ${g.beastCpu ?? 92} °C o GPU ≥ ${g.beastGpu ?? 80} °C durante ${g.beastTriggerSeconds ?? 8} s, líquido ≥ ${g.beastLiquid ?? 38} °C, bomba lenta o controlador caído${events[0] ? ` · último: ${esc(events[0])}` : ''}</div>`
        : alerts.map(a => `<div style="margin-top:4px"><b>${esc(a.title)}</b> · ${esc(a.detail)} ${a.action ? `<span class="tag hot" style="margin-left:6px">${esc(a.action)}</span>` : ''}</div>`).join('')}</div>
    <div class="row" style="gap:10px"><span class="sub" style="margin:0">Activo</span><button class="switch" role="switch" id="guardOn" aria-label="Vigilante activo"></button></div>`;
  setSwitch($('#guardOn'), g.enabled !== false);
  $('#guardOn').onclick = () => { S.fans.guardian = { ...(S.fans.guardian ?? {}), enabled: S.fans.guardian?.enabled === false }; updateSaveBar(); renderGuardian(alerts, events); };
}

/* ---------------- beast mode ---------------- */
function renderBeast(b) {
  const box = $('#beast'), btn = $('#beastBtn');
  btn.hidden = !!b?.manual; // while manual, the banner has the "back to normal" button
  box.hidden = !b?.active;
  if (!b?.active) return;
  const mins = b.since ? Math.max(0, Math.round((Date.now() - new Date(b.since)) / 1000)) : 0;
  box.innerHTML = `<div class="bolt" aria-hidden="true">⚡</div>
    <div><b class="big">MODO BESTIA</b><div style="margin-top:3px">${esc(b.reason ?? '')}</div>
      <div class="sub" style="margin:2px 0 0;color:#ffd0d6">Toda la ventilación al 100 % (sin topes) · activo ${mins >= 60 ? Math.floor(mins / 60) + ' min ' : ''}${mins % 60} s${b.manual ? '' : ' · vuelve solo a normal cuando todo se calma (mín. 1 min)'}</div></div>
    ${b.manual ? '<button class="btn small" id="beastOff">Volver a normal</button>' : ''}`;
  $('#beastOff') && ($('#beastOff').onclick = () => bridge.send({ type: 'beast', on: false }));
}
$('#beastBtn').onclick = () => bridge.send({ type: 'beast', on: !S.status?.beast?.manual });

/* ---------------- LEDs ---------------- */
function hexColors(hex) { const out = []; for (let i = 0; i + 6 <= hex.length; i += 6) out.push([parseInt(hex.substr(i, 2), 16), parseInt(hex.substr(i + 2, 2), 16), parseInt(hex.substr(i + 4, 2), 16)]); return out; }
function drawRing(cv, colors, radiusFrac = .42, size = 4.4) {
  if (colors.length === 1) colors = Array(16).fill(colors[0]); // single-color devices (graphics card): draw a ring
  const ctx = cv.getContext('2d'), w = cv.width, r = w * radiusFrac, n = colors.length || 8;
  const boost = 100 / Math.max(15, S.lighting?.brightness ?? 100); // show the color, not the dimming
  ctx.clearRect(0, 0, w, w);
  for (let k = 0; k < n; k++) {
    const a = k / n * Math.PI * 2 - Math.PI / 2, x = w / 2 + Math.cos(a) * r, y = w / 2 + Math.sin(a) * r;
    let [R, G, B] = colors[k] ?? [40, 44, 60]; R = Math.min(255, R * boost) | 0; G = Math.min(255, G * boost) | 0; B = Math.min(255, B * boost) | 0;
    const lit = R + G + B > 20;
    if (lit) { const g = ctx.createRadialGradient(x, y, 0, x, y, size * 3.2); g.addColorStop(0, `rgba(${R},${G},${B},.95)`); g.addColorStop(.35, `rgba(${R},${G},${B},.45)`); g.addColorStop(1, `rgba(${R},${G},${B},0)`); ctx.fillStyle = g; ctx.beginPath(); ctx.arc(x, y, size * 3.2, 0, 7); ctx.fill(); }
    ctx.fillStyle = lit ? `rgb(${R},${G},${B})` : 'rgba(255,255,255,.12)'; ctx.beginPath(); ctx.arc(x, y, size * .6, 0, 7); ctx.fill();
  }
}
function drawAllLeds() {
  if (!S.fans) return;
  if (S.view === 'dash') $$('#fans .fan').forEach((card, i) => { const z = zoneOf(S.fans.controls[i]); drawRing(card.querySelector('.leds'), z && S.leds[z] ? hexColors(S.leds[z]) : [], .44, 4.6); });
  if (S.view === 'light') $$('#stage .el').forEach(b => { const hex = S.leds[b.dataset.id]; drawRing(b.querySelector('canvas'), hex ? hexColors(hex) : [], .4, hex && hex.length > 140 ? 5.5 : 7); });
  if (S.drawer >= 0) { const z = zoneOf(S.fans.controls[S.drawer]); drawRing($('#dviz .leds'), z && S.leds[z] ? hexColors(S.leds[z]) : [], .44, 5.6); }
}

/* ---------------- shared curve chart ---------------- */
function chart(svg, pts, liveT, o) {
  const { W, H, L, R, T, B } = o, tmin = 20, tmax = 100;
  const gx = t => L + (clamp(t, tmin, tmax) - tmin) / (tmax - tmin) * (W - L - R), gy = p => H - B - clamp(p, 0, 100) / 100 * (H - T - B);
  const id = svg.id;
  let h = `<defs><linearGradient id="${id}-a" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#8b5cff" stop-opacity=".45"/><stop offset="1" stop-color="#38e1ff" stop-opacity="0"/></linearGradient>
    <linearGradient id="${id}-s" x1="0" x2="1"><stop offset="0" stop-color="#38e1ff"/><stop offset="1" stop-color="#ff4fd8"/></linearGradient></defs>`;
  for (let t = 20; t <= 100; t += o.small ? 20 : 10) h += `<line x1="${gx(t)}" x2="${gx(t)}" y1="${T}" y2="${H - B}" stroke="rgba(255,255,255,.06)"/><text x="${gx(t)}" y="${H - B + 18}" fill="#5b6077" font-size="${o.small ? 11 : 12}" text-anchor="middle">${t}°</text>`;
  for (let p = 0; p <= 100; p += o.small ? 50 : 25) h += `<line x1="${L}" x2="${W - R}" y1="${gy(p)}" y2="${gy(p)}" stroke="rgba(255,255,255,.06)"/><text x="${L - 8}" y="${gy(p) + 4}" fill="#5b6077" font-size="${o.small ? 11 : 12}" text-anchor="end">${p}%</text>`;
  if (!pts.length) { svg.innerHTML = h; return null; }
  const line = [[tmin, pts[0][1]], ...pts, [tmax, pts.at(-1)[1]]].map(([t, p]) => `${gx(t)},${gy(p)}`).join(' L');
  h += `<path d="M${gx(tmin)},${gy(0)} L${line} L${gx(tmax)},${gy(0)}Z" fill="url(#${id}-a)"/><path d="M${line}" fill="none" stroke="url(#${id}-s)" stroke-width="${o.small ? 3 : 3.5}" stroke-linejoin="round" style="filter:drop-shadow(0 0 10px rgba(139,92,255,.6))"/>`;
  let lp = null;
  if (liveT != null) {
    lp = interp(pts, liveT);
    h += `<line x1="${gx(liveT)}" x2="${gx(liveT)}" y1="${T}" y2="${H - B}" stroke="#ff5468" stroke-dasharray="4 5" stroke-width="1.5"/><line x1="${L}" x2="${W - R}" y1="${gy(lp)}" y2="${gy(lp)}" stroke="#ff5468" stroke-dasharray="4 5" stroke-width="1.5" opacity=".6"/><circle cx="${gx(liveT)}" cy="${gy(lp)}" r="${o.small ? 6 : 7}" fill="#ff5468" style="filter:drop-shadow(0 0 8px #ff5468)"/>`;
    if (o.small) h += `<text x="${Math.min(gx(liveT) + 10, W - R - 110)}" y="${T + 14}" fill="#ff8a98" font-size="12.5">${fmt(liveT, 1)} °C → ${fmt(lp)} %</text>`;
  }
  if (o.editable) {
    pts.forEach(([t, p], i) => h += `<circle class="pt${S.drag === i ? ' drag' : ''}" data-i="${i}" cx="${gx(t)}" cy="${gy(p)}" r="7" fill="#0d1020" stroke="#fff" stroke-width="2.5"><title>${t} °C · ${p} %</title></circle>`);
    if (S.drag >= 0 && pts[S.drag]) h += `<g transform="translate(${Math.min(gx(pts[S.drag][0]) + 12, W - 110)},${Math.max(gy(pts[S.drag][1]) - 34, 4)})"><rect width="92" height="26" rx="8" fill="rgba(13,16,32,.92)" stroke="rgba(255,255,255,.2)"/><text x="46" y="17" fill="#fff" font-size="12.5" text-anchor="middle">${pts[S.drag][0]} °C · ${pts[S.drag][1]} %</text></g>`;
  } else pts.forEach(([t, p]) => h += `<circle cx="${gx(t)}" cy="${gy(p)}" r="4" fill="#0d1020" stroke="rgba(255,255,255,.8)" stroke-width="2"/>`);
  svg.innerHTML = h;
  return lp;
}

/* ---------------- fan drawer ---------------- */
function openDrawer(i) {
  S.drawer = i; S.drawerCurve = null;
  const c = S.fans.controls[i];
  $('#dname').textContent = c.name; $('#dkind').textContent = deviceLabel(c) + (c.isPump ? ' · mínimo 50 %' : '');
  $('#dviz').innerHTML = `<canvas class="leds" width="192" height="192"></canvas>${bladesSVG(kindOf(c))}`;
  $('#drawer').classList.add('on'); $('#scrim').classList.add('on'); $('#drawer').setAttribute('aria-hidden', 'false');
  $$('#fans .fan').forEach((x, k) => x.classList.toggle('selected', k === i));
  syncQuick(); updateDrawer(); drawerTools(); ledStream(); $('#dclose').focus();
}
function closeDrawer() { S.drawer = -1; $('#drawer').classList.remove('on'); $('#scrim').classList.remove('on'); $('#drawer').setAttribute('aria-hidden', 'true'); $$('#fans .fan').forEach(x => x.classList.remove('selected')); ledStream(); }
$('#dclose').onclick = closeDrawer; $('#scrim').onclick = closeDrawer;
addEventListener('keydown', e => { if (e.key === 'Escape' && S.drawer >= 0) closeDrawer(); });
$('#dedit').onclick = () => { const n = S.drawerCurve; closeDrawer(); S.curve = n; show('curves'); buildCurveList(); renderEditor(); };

const qUpd = { min: knob($('#qmin'), $('#o-qmin'), v => v + ' %'), max: knob($('#qmax'), $('#o-qmax'), v => v + ' %'), man: knob($('#qman'), $('#o-qman'), v => $('#qmanSw').getAttribute('aria-checked') === 'true' ? `Fijo ${v} %` : 'Auto') };
function syncQuick() {
  const c = S.fans.controls[S.drawer]; if (!c) return;
  $('#qmin').value = c.minPercent; $('#qmax').value = c.maxPercent; $('#qman').value = c.manual ?? 60;
  setSwitch($('#qmanSw'), c.manual != null); $('#qman').disabled = c.manual == null;
  qUpd.min(); qUpd.max(); qUpd.man();
}
$('#qmin').addEventListener('input', e => { const c = S.fans.controls[S.drawer]; c.minPercent = +e.target.value; if (c.maxPercent < c.minPercent) { c.maxPercent = c.minPercent; syncQuick(); } updateSaveBar(); });
$('#qmax').addEventListener('input', e => { const c = S.fans.controls[S.drawer]; c.maxPercent = +e.target.value; if (c.minPercent > c.maxPercent) { c.minPercent = c.maxPercent; syncQuick(); } updateSaveBar(); });
$('#qman').addEventListener('input', e => { const c = S.fans.controls[S.drawer]; if (c.manual != null) c.manual = +e.target.value; updateSaveBar(); });
$('#qmanSw').onclick = () => { const c = S.fans.controls[S.drawer]; c.manual = c.manual == null ? +$('#qman').value : null; syncQuick(); updateSaveBar(); buildFansFoot(); };
function buildFansFoot() { $$('#fans .fan').forEach((card, i) => card.querySelector('.cv').textContent = S.fans.controls[i].manual != null ? 'Manual' : S.fans.controls[i].curve); }

function updateDrawer() {
  if (S.drawer < 0 || !S.status) return;
  const c = S.fans.controls[S.drawer], s = ctrlStatus(c.name);
  $('#drpm').textContent = s?.rpm ?? '—';
  $('#dviz .blades')?.style.setProperty('--dur', spinDuration(s?.rpm));

  const flow = $('#dflow'); flow.classList.toggle('bad', !!(s?.failSafe || s?.boost));
  if (!s) flow.innerHTML = 'Este ventilador no está controlado ahora mismo (guarda los cambios para aplicarlo).';
  else if (s.failSafe) flow.innerHTML = `<b>100 % fail-safe</b><span class="arrow">←</span>${esc(s.reason)}`;
  else flow.innerHTML = (c.manual != null ? `Manual <b>${fmt(c.manual)} %</b>` : `Curva <b>${fmt(s.curvePercent)} %</b>`)
    + (c.isPump && (s.curvePercent ?? 100) < 50 ? `<span class="arrow">→</span>mínimo bomba <b>50 %</b>` : '')
    + (s.boost ? `<span class="arrow">→</span>vigilante <b>${esc(s.boost)}</b>` : '')
    + `<span class="arrow">→</span>aplicado <b>${fmt(s.percent)} %</b><span class="arrow">→</span><b>${s.rpm ?? '—'} RPM</b>`;

  // why: the curve, or the curves of its mix with the winner
  const curve = findCurve(c.curve), why = $('#dwhy'); why.innerHTML = '';
  const parts = !curve ? [] : curve.type === 'mix' ? curve.curves.map(findCurve).filter(Boolean) : [curve];
  const fn = curve?.type === 'mix' ? (curve.mix ?? 'max') : 'max';
  $('#dmix').textContent = curve?.type === 'mix' ? `${curve.name} · ${fn === 'min' ? 'gana la más baja' : fn === 'average' ? 'media de todas' : 'gana la más alta'}` : (curve ? 'curva única' : '—');
  const values = parts.map(p => ({ p, v: curveValue(p.name) }));
  const best = fn === 'average' ? null : values.filter(x => x.v).reduce((a, b) => !a || (fn === 'min' ? b.v.percent < a.v.percent : b.v.percent > a.v.percent) ? b : a, null);
  S.drawerCurve ??= (best?.p ?? parts[0])?.name ?? null;
  values.sort((a, b) => (b.v?.percent ?? -1) - (a.v?.percent ?? -1)).forEach(({ p, v }) => {
    const b = el('button', { type: 'button', class: 'src' + (best && best.p === p && parts.length > 1 ? ' win' : ''), 'aria-pressed': String(p.name === S.drawerCurve) });
    b.innerHTML = `<b>${esc(p.name)}${best && best.p === p && parts.length > 1 ? '<span class="win-badge">GANA</span>' : ''}</b><div class="v">${v ? fmt(v.percent) + ' %' : '—'}</div>
      <span>${esc(p.type === 'mix' ? 'mezcla' : sensorName(p.source))}</span><span style="text-align:right">${v?.temperature != null ? fmt(v.temperature, 1) + ' °C' : v?.failSafe ? 'sin dato' : ''}</span>`;
    b.onclick = () => { S.drawerCurve = p.name; updateDrawer(); };
    why.append(b);
  });

  const shown = findCurve(S.drawerCurve);
  $('#dchartBox').hidden = !shown || shown.type !== 'graph';
  if (shown?.type === 'graph') {
    $('#dcurveTitle').textContent = `${shown.name} · ${sensorName(shown.source)}`;
    chart($('#dgraph'), shown.points, sensorById(shown.source)?.value ?? null, { W: 460, H: 210, L: 40, R: 14, T: 14, B: 30, small: true });
  }
  const h = S.rpmHist[c.name] ?? [], hi = Math.max(500, ...h), w = 460;
  $('#dhist').innerHTML = `<defs><linearGradient id="hg" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#38e1ff" stop-opacity=".35"/><stop offset="1" stop-color="#38e1ff" stop-opacity="0"/></linearGradient></defs>`
    + (h.length > 1 ? `<path d="M0,70 ${h.map((v, k) => `L${k * w / 59},${68 - v / hi * 62}`).join(' ')} L${(h.length - 1) * w / 59},70Z" fill="url(#hg)"/><path d="${h.map((v, k) => `${k ? 'L' : 'M'}${k * w / 59},${68 - v / hi * 62}`).join(' ')}" fill="none" stroke="#38e1ff" stroke-width="2"/>` : '');
}

/* ---------------- curves view ---------------- */
const G = { W: 900, H: 360, L: 46, R: 16, T: 16, B: 34 };
function curveUsers(name) {
  const n = name.toLowerCase();
  return [...S.fans.controls.filter(c => c.curve?.toLowerCase() === n).map(c => c.name), ...S.fans.curves.filter(m => m.type === 'mix' && m.curves.some(x => x.toLowerCase() === n)).map(m => 'mezcla ' + m.name)];
}
function buildCurveList() {
  const box = $('#clist'); box.innerHTML = '';
  const sorted = [...S.fans.curves].sort((a, b) => (a.type === 'mix' ? 0 : 1) - (b.type === 'mix' ? 0 : 1) || a.name.localeCompare(b.name));
  sorted.forEach(c => {
    const b = el('button', { type: 'button', class: 'citem' + (c.type === 'mix' ? ' mix' : ''), role: 'option', 'aria-selected': String(c.name === S.curve) });
    b.innerHTML = `<b>${esc(c.name)}</b><span>${c.type === 'mix' ? `mezcla · ${c.curves.length} curvas` : c.type === 'flat' ? 'fija' : `${esc(sensorName(c.source).split(' ').slice(-2).join(' '))} · ${c.points.length} puntos`}</span>`;
    b.onclick = () => { S.curve = c.name; buildCurveList(); renderEditor(); };
    box.append(b);
  });
}
function renderEditor() {
  const c = findCurve(S.curve); if (!c) { $('#editor').innerHTML = '<div class="empty">No hay curvas</div>'; return; }
  $('#cname').value = c.name;
  const users = curveUsers(c.name);
  $('#cusers').textContent = users.length ? `La usan: ${users.join(', ')}` : 'No la usa ningún ventilador ni mezcla.';
  const graph = c.type === 'graph';
  $('#csrc').hidden = !graph; $('#graph').style.display = graph ? '' : 'none'; $('#knobs').hidden = !graph; $('#mixedit').hidden = c.type !== 'mix';
  if (graph) {
    const opts = sensorList().map(s => [s.id, `${s.name} (${fmt(s.value, 1)} °C)`]);
    if (c.source && !opts.some(o => o[0].toLowerCase() === c.source.toLowerCase())) opts.unshift([c.source, `${c.source} (sin dato)`]);
    $('#csrc').innerHTML = opts.map(([id, n]) => `<option value="${esc(id)}"${id.toLowerCase() === (c.source ?? '').toLowerCase() ? ' selected' : ''}>${esc(n)}</option>`).join('');
    const h = c.hysteresis;
    $('#hup').value = h.up; $('#hdown').value = h.down; $('#rup').value = h.responseUpSeconds; $('#rdown').value = h.responseDownSeconds;
    setSwitch($('#ignoreLimits'), h.ignoreAtLimits);
    kUpd.forEach(f => f());
  } else if (c.type === 'mix') {
    seg($('#mixfn'), [['max', 'Máximo'], ['min', 'Mínimo'], ['average', 'Media']], c.mix ?? 'max', v => { c.mix = v; updateSaveBar(); renderEditor(); });
    const chips = $('#mixchildren'); chips.innerHTML = '';
    S.fans.curves.filter(o => o !== c).forEach(o => {
      const on = c.curves.some(x => x.toLowerCase() === o.name.toLowerCase());
      const b = el('button', { type: 'button', class: 'chip', 'aria-pressed': String(on) }, esc(o.name));
      b.onclick = () => { c.curves = on ? c.curves.filter(x => x.toLowerCase() !== o.name.toLowerCase()) : [...c.curves, o.name]; updateSaveBar(); renderEditor(); };
      chips.append(b);
    });
  }
  renderEditorLive();
}
function renderEditorLive() {
  const c = findCurve(S.curve); if (!c) return;
  const v = curveValue(c.name);
  if (c.type === 'graph') {
    const t = sensorById(c.source)?.value ?? null;
    const lp = chart($('#graph'), c.points, t, { ...G, editable: true });
    $('#cliveText').innerHTML = t == null ? 'sensor sin dato' : `Ahora <b>${fmt(t, 1)} °C</b> → <b>${fmt(lp)} %</b>`;
  } else $('#cliveText').innerHTML = v ? `Ahora <b>${fmt(v.percent)} %</b>` : 'sin usar';
}
const kUpd = [
  knob($('#hup'), $('#o-hup'), v => v + ' °C'), knob($('#hdown'), $('#o-hdown'), v => v + ' °C'),
  knob($('#rup'), $('#o-rup'), v => v + ' s'), knob($('#rdown'), $('#o-rdown'), v => v + ' s'),
];
[['hup', 'up'], ['hdown', 'down'], ['rup', 'responseUpSeconds'], ['rdown', 'responseDownSeconds']].forEach(([id, key]) =>
  $('#' + id).addEventListener('input', e => { findCurve(S.curve).hysteresis[key] = +e.target.value; updateSaveBar(); }));
$('#ignoreLimits').onclick = () => { const h = findCurve(S.curve).hysteresis; h.ignoreAtLimits = !h.ignoreAtLimits; setSwitch($('#ignoreLimits'), h.ignoreAtLimits); updateSaveBar(); };
$('#csrc').onchange = e => { findCurve(S.curve).source = e.target.value; updateSaveBar(); renderEditorLive(); };
$('#cname').addEventListener('change', e => renameCurve(findCurve(S.curve), e.target.value.trim()));
$('#cname').addEventListener('keydown', e => { if (e.key === 'Enter') e.target.blur(); });

function renameCurve(c, name) {
  if (!c || !name || name === c.name) { $('#cname').value = c?.name ?? ''; return; }
  if (S.fans.curves.some(o => o !== c && o.name.toLowerCase() === name.toLowerCase())) { toast(`Ya hay una curva llamada "${name}"`, 'error'); $('#cname').value = c.name; return; }
  const old = c.name.toLowerCase();
  S.fans.controls.forEach(x => { if (x.curve?.toLowerCase() === old) x.curve = name; });
  S.fans.curves.forEach(m => { if (m.type === 'mix') m.curves = m.curves.map(x => x.toLowerCase() === old ? name : x); });
  c.name = name; S.curve = name; buildCurveList(); renderEditor(); buildFansFoot(); updateSaveBar();
}
const uniqueName = base => { let n = base, i = 2; while (findCurve(n)) n = `${base} ${i++}`; return n; };
$('#newGraph').onclick = () => { const src = pickSensors().cpu?.id ?? sensorList()[0]?.id; const c = { name: uniqueName('Nueva curva'), type: 'graph', source: src, points: [[40, 30], [70, 60], [85, 100]], hysteresis: { up: 1, down: 3, responseUpSeconds: 1, responseDownSeconds: 5, ignoreAtLimits: true }, curves: [], mix: 'max' }; S.fans.curves.push(c); S.curve = c.name; buildCurveList(); renderEditor(); updateSaveBar(); };
$('#newMix').onclick = () => { const c = { name: uniqueName('Nueva mezcla'), type: 'mix', points: [], hysteresis: { up: 1, down: 1, responseUpSeconds: 1, responseDownSeconds: 1, ignoreAtLimits: true }, curves: [], mix: 'max' }; S.fans.curves.push(c); S.curve = c.name; buildCurveList(); renderEditor(); updateSaveBar(); };
$('#dupCurve').onclick = () => { const c = findCurve(S.curve); if (!c) return; const d = clone(c); d.name = uniqueName(c.name + ' copia'); S.fans.curves.push(d); S.curve = d.name; buildCurveList(); renderEditor(); updateSaveBar(); };
$('#delCurve').onclick = () => { const c = findCurve(S.curve); if (!c) return; const users = curveUsers(c.name); if (users.length) { toast(`No se puede eliminar "${c.name}": la usan ${users.join(', ')}`, 'error'); return; } S.fans.curves = S.fans.curves.filter(x => x !== c); S.curve = S.fans.curves[0]?.name; buildCurveList(); renderEditor(); updateSaveBar(); };

// graph point editing
const svgG = $('#graph');
function toVal(e) { const r = svgG.getBoundingClientRect(), x = (e.clientX - r.left) * G.W / r.width, y = (e.clientY - r.top) * G.H / r.height; return [Math.round(20 + (x - G.L) / (G.W - G.L - G.R) * 80), Math.round(clamp((G.H - G.B - y) / (G.H - G.T - G.B) * 100, 0, 100))]; }
svgG.addEventListener('pointerdown', e => { const i = e.target.dataset?.i; if (i === undefined) return; const pts = findCurve(S.curve).points;
  if (e.button === 2) { if (pts.length > 1) { pts.splice(+i, 1); updateSaveBar(); renderEditorLive(); } return; }
  S.drag = +i; svgG.setPointerCapture(e.pointerId); renderEditorLive(); });
svgG.addEventListener('pointermove', e => { if (S.drag < 0) return; const pts = findCurve(S.curve).points; const [t, p] = toVal(e);
  const lo = S.drag ? pts[S.drag - 1][0] + 1 : 20, hi = S.drag < pts.length - 1 ? pts[S.drag + 1][0] - 1 : 100;
  pts[S.drag] = [clamp(t, lo, Math.max(lo, hi)), p]; updateSaveBar(); renderEditorLive(); });
svgG.addEventListener('pointerup', () => { S.drag = -1; renderEditorLive(); });
svgG.addEventListener('dblclick', e => { const pts = findCurve(S.curve).points; const [t, p] = toVal(e); if (pts.some(x => x[0] === t)) return; pts.push([t, p]); pts.sort((a, b) => a[0] - b[0]); updateSaveBar(); renderEditorLive(); });
svgG.addEventListener('contextmenu', e => e.preventDefault());

/* ---------------- save bar ---------------- */
function updateSaveBar() { const d = dirty(); $('#savebar').classList.toggle('on', d); }
$('#save').onclick = () => bridge.send({ type: 'saveFans', config: S.fans });
$('#discard').onclick = () => { S.fans = JSON.parse(S.savedFans); buildFans(); buildCurveList(); renderEditor(); if (S.drawer >= 0) syncQuick(); updateSaveBar(); };

/* ---------------- lighting ---------------- */
const EFFECTS = [
  ['rainbow', 'Arcoíris', 'conic-gradient(red,yellow,lime,cyan,blue,magenta,red)'],
  ['colors', 'Degradado', 'linear-gradient(135deg,#ff2a6d,#8b5cff,#38e1ff)'],
  ['static', 'Fijo', '#ff8000'],
  ['motion', 'Movimiento', 'conic-gradient(from 90deg,#8b5cff,#38e1ff,#0b0c14 55%,#8b5cff)'],
  ['temperature', 'Temperatura', 'linear-gradient(90deg,#38e1ff,#ff5468)'],
  ['off', 'Apagado', '#1b1d2a'],
];
const PRESETS = {
  'Atardecer': ['#ff5e62', '#ff9966', '#ffcc33', '#ff2a6d'],
  'Océano': ['#00c6ff', '#0072ff', '#3a1c71', '#00f5d4'],
  'Fuego': ['#ff0000', '#ff4d00', '#ff9a00', '#ffd000'],
  'Aurora': ['#00ff87', '#60efff', '#8b5cff', '#ff4fd8', '#00ff87'],
  'Neón': ['#ff00e5', '#00e5ff', '#fffb00', '#00ff6a', '#7a00ff', '#ff2a00'],
  'Hielo': ['#ffffff', '#b8f2ff', '#38e1ff', '#2a6bff'],
};
const elements = () => S.lighting?.elements ?? [];
const elById = id => elements().find(e => e.id === id);
const groupOf = e => e.group ? S.lighting.groups.find(g => g.id === e.group) : null;
/** Elements edited together: the selection, expanded to whole groups. */
function targets() { const ids = new Set(); S.sel.forEach(id => { const e = elById(id); if (!e) return; if (e.group) elements().filter(x => x.group === e.group).forEach(x => ids.add(x.id)); else ids.add(id); }); return [...ids].map(elById); }
let lightTimer = 0;
function saveLighting() {
  clearTimeout(lightTimer);
  lightTimer = setTimeout(() => {
    bridge.send({ type: 'saveLighting', state: S.lighting });
    // the app now holds the layers in this order: later saves refer to them by position
    (S.lighting.layers || []).forEach((l, i) => { l.src = i; l.dirty = false; l.groups.forEach((g, gi) => { g.gsrc = gi; g.dirty = false; }); });
  }, 220);
}

function buildLighting() {
  if (!S.lighting) return;
  setSwitch($('#lightsOn'), S.lighting.enabled);
  $('#gpuRgbBox').hidden = !S.gpuRgb;
  if (S.gpuRgb) { $('#gpuRgbLabel').title = S.gpuRgb; setSwitch($('#gpuRgb'), !!S.lighting.gpuLighting); }
  $('#bright').value = S.lighting.brightness; bUpd();
  const stage = $('#stage'); stage.innerHTML = '';
  // groups first (as blocks), then independent elements
  const blocks = [...S.lighting.groups.map(g => ({ g, items: elements().filter(e => e.group === g.id) })).filter(b => b.items.length), { g: null, items: elements().filter(e => !e.group) }];
  blocks.forEach(({ g, items }) => {
    if (!items.length) return;
    const head = el('div', { class: 'label', style: 'grid-column:1/-1;margin-top:10px;display:flex;align-items:center;gap:10px' },
      g ? `<span style="width:10px;height:10px;border-radius:3px;background:var(--accent)"></span>${esc(g.name)} <span class="tag">${items.length} vinculados · mismo efecto</span>` : `Independientes <span class="tag">cada uno con su propio patrón</span>`);
    stage.append(head);
    items.forEach(e => {
      const big = /\.(pump|lcd)$/.test(e.id);
      const b = el('button', { type: 'button', class: 'el', 'data-id': e.id, 'aria-pressed': String(S.sel.has(e.id)) });
      b.innerHTML = `<canvas width="${big ? 240 : 200}" height="${big ? 240 : 200}"></canvas><span>${esc(e.name)}</span><small>${esc(effectLabel(e))}</small>`;
      b.onclick = ev => {
        if (ev.ctrlKey || ev.shiftKey || ev.metaKey) S.sel.has(e.id) ? S.sel.delete(e.id) : S.sel.add(e.id);
        else S.sel = new Set([e.id]);
        if (!S.sel.size) S.sel.add(e.id);
        $$('#stage .el').forEach(x => x.setAttribute('aria-pressed', String(S.sel.has(x.dataset.id))));
        renderLightPanel();
      };
      b.draggable = true;
      b.addEventListener('dragstart', ev => { S.dragId = e.id; ev.dataTransfer.effectAllowed = 'move'; ev.dataTransfer.setData('text/plain', e.id); b.classList.add('dragging'); });
      b.addEventListener('dragend', () => { S.dragId = null; $$('#stage .dragging, #stage .drop-before, #stage .drop-after, #stage .drop-head').forEach(x => x.classList.remove('dragging', 'drop-before', 'drop-after', 'drop-head')); });
      b.addEventListener('dragover', ev => {
        if (!S.dragId || S.dragId === e.id) return;
        ev.preventDefault(); ev.dataTransfer.dropEffect = 'move';
        const r = b.getBoundingClientRect(), after = ev.clientX > r.left + r.width / 2;
        b.classList.toggle('drop-before', !after); b.classList.toggle('drop-after', after);
      });
      b.addEventListener('dragleave', () => b.classList.remove('drop-before', 'drop-after'));
      b.addEventListener('drop', ev => {
        ev.preventDefault(); const after = b.classList.contains('drop-after');
        b.classList.remove('drop-before', 'drop-after'); placeElement(S.dragId, e.id, after);
      });
      stage.append(b);
    });
    // dropping on the block title puts the element at the end of that group (or takes it out of its group, for "Independientes")
    head.addEventListener('dragover', ev => { if (!S.dragId) return; ev.preventDefault(); head.classList.add('drop-head'); });
    head.addEventListener('dragleave', () => head.classList.remove('drop-head'));
    head.addEventListener('drop', ev => { ev.preventDefault(); head.classList.remove('drop-head'); const last = items[items.length - 1]; if (last) placeElement(S.dragId, last.id, true); });
  });
  renderLightPanel(); drawAllLeds();
  if (typeof renderScenes === 'function') { renderScenes(); renderLightLayers(); }
}
const KIND_LABEL = { wave: 'Ola', scanner: 'Escáner', comet: 'Cometa', sparkle: 'Destellos', fire: 'Fuego' };
const effectLabel = e => e.mode === 'motion' ? (KIND_LABEL[e.kind] ?? 'Movimiento') : ({ rainbow: 'Arcoíris', colors: e.animation === 'fade' ? 'Fundido' : e.animation === 'still' ? 'Degradado fijo' : 'Degradado en onda', static: 'Fijo', temperature: 'Según temperatura', off: 'Apagado', fanControl: 'FanControl' }[e.mode] ?? e.mode);

function renderLightPanel() {
  const list = targets(); if (!list.length) return;
  const first = list[0], single = list.length === 1, g = groupOf(first);
  const allSameGroup = first.group && list.every(x => x.group === first.group);
  // header: names, group actions
  $('#lname').value = allSameGroup ? g.name : single ? first.name : `${list.length} elementos`;
  $('#lname').disabled = !single && !allSameGroup;
  $('#orderBtns').hidden = S.sel.size !== 1; // one element picked (also inside a group): move it among its group-mates
  let gbar = $('#groupBar');
  if (!gbar) { gbar = el('div', { id: 'groupBar', class: 'field' }); $('#lpanel').children[0].after(gbar); }
  const selIds = [...S.sel], selEls = selIds.map(elById);
  const independents = selEls.filter(x => !x.group);
  gbar.innerHTML = allSameGroup
    ? `<div class="flow">Grupo <b>${esc(g.name)}</b> · ${list.length} elementos con el mismo efecto y onda continua</div>
       <div class="row" style="justify-content:flex-start;gap:8px">${single || selIds.length === 1 ? `<button class="btn ghost small" id="unlinkOne">Separar "${esc(selEls[0].name)}"</button>` : ''}<button class="btn danger small" id="dissolve">Disolver grupo</button></div>`
    : selIds.length > 1
      ? `<div class="flow">${independents.length === selIds.length ? 'Editas varios a la vez pero <b>cada uno sigue su propio patrón</b>.' : 'Selección mixta: los grupos completos se editan juntos.'}</div>
         <div class="row" style="justify-content:flex-start;gap:8px"><button class="btn small" id="linkSel">Vincular en un grupo</button></div>`
      : `<div class="flow">Independiente: su propio patrón. Ctrl+clic en otros para vincularlos.</div>`;
  $('#unlinkOne') && ($('#unlinkOne').onclick = () => { selEls[0].group = null; tidyGroups(); buildLighting(); saveLighting(); });
  $('#dissolve') && ($('#dissolve').onclick = () => { elements().filter(x => x.group === first.group).forEach(x => x.group = null); tidyGroups(); buildLighting(); saveLighting(); });
  $('#linkSel') && ($('#linkSel').onclick = () => {
    const id = 'g' + Date.now().toString(36), n = S.lighting.groups.length + 1;
    S.lighting.groups.push({ id, name: `Grupo ${n}` });
    const tmpl = list[0];
    list.forEach(x => { Object.assign(x, settingsOf(tmpl)); x.group = id; });
    tidyGroups(); buildLighting(); saveLighting(); toast(`Grupo ${n} creado: ponle nombre arriba`, 'ok');
  });

  // effect buttons
  const fx = $('#effects'); fx.innerHTML = '';
  EFFECTS.forEach(([mode, label, bg]) => {
    const b = el('button', { type: 'button', class: 'fx', 'aria-pressed': String(first.mode === mode || (mode === 'colors' && first.mode === 'fanControl' && false)) }, `<i style="background:${bg}"></i>${label}`);
    b.onclick = () => edit(x => { x.mode = mode; if ((mode === 'temperature') && x.colorCount < 2) x.colorCount = 2; if (mode === 'temperature' && !x.source) x.source = pickSensors().liq?.id ?? sensorList()[0]?.id; });
    fx.append(b);
  });

  const m = first.mode;
  $('#f-colors').hidden = !['colors', 'static', 'temperature', 'fanControl', 'motion'].includes(m);
  $('#f-motion').hidden = m !== 'motion';
  if (m === 'motion') {
    seg($('#mkind'), Object.entries(KIND_LABEL), first.kind, v => edit(x => x.kind = v));
    seg($('#msync'), [['together', 'Juntos'], ['across', 'Continuo'], ['stagger', 'Escalonado']], first.sync, v => edit(x => x.sync = v));
    const hasWidth = ['wave', 'scanner', 'comet'].includes(first.kind);
    $('#f-width').hidden = !hasWidth; $('#f-mirror').hidden = !hasWidth;
    $('#mwidth').value = first.width; wUpd();
    setSwitch($('#mmirror'), first.mirror);
  }
  $('#f-anim').hidden = m !== 'colors';
  $('#f-temp').hidden = m !== 'temperature';
  $('#f-speed').hidden = !(m === 'rainbow' || m === 'motion' || (m === 'colors' && first.animation !== 'still'));
  $('#speed').min = m === 'motion' ? 1 : 2;
  $('#f-reverse').hidden = !(m === 'rainbow' || (m === 'motion' && ['wave', 'scanner', 'comet'].includes(first.kind)) || (m === 'colors' && first.animation === 'wave'));
  setSwitch($('#reverse'), !!first.reverse);
  $('#f-across').hidden = !(m === 'rainbow' || (m === 'colors' && first.animation !== 'fade'));
  renderGradient(first);
  seg($('#anim'), [['wave', 'Onda'], ['fade', 'Fundido'], ['still', 'Quieto']], first.animation, v => edit(x => x.animation = v));
  $('#speed').value = first.period; sUpd();
  setSwitch($('#across'), first.across);
  if (m === 'temperature') {
    $('#lsrc').innerHTML = sensorList().map(s => `<option value="${esc(s.id)}"${s.id === first.source ? ' selected' : ''}>${esc(s.name)} (${fmt(s.value, 1)} °C)</option>`).join('');
    $('#tmin').value = first.minTemp; $('#tmax').value = first.maxTemp;
  }
}
function settingsOf(e) { return { mode: e.mode, colors: [...e.colors], colorCount: e.colorCount, animation: e.animation, across: e.across, period: e.period, source: e.source, minTemp: e.minTemp, maxTemp: e.maxTemp, kind: e.kind, sync: e.sync, width: e.width, mirror: e.mirror, reverse: e.reverse }; }
function tidyGroups() { const used = new Set(elements().map(e => e.group).filter(Boolean)); S.lighting.groups = S.lighting.groups.filter(g => used.has(g.id)); }
function edit(fn) { targets().forEach(fn); saveLighting(); renderLightPanel(); $$('#stage .el').forEach(b => b.querySelector('small').textContent = effectLabel(elById(b.dataset.id))); }

function renderGradient(e) {
  const max = e.mode === 'static' ? 1 : 10, min = ['temperature', 'fanControl'].includes(e.mode) ? 2 : 1;
  const n = e.mode === 'static' ? 1 : clamp(e.colorCount, min, max);
  const sw = $('#swatches'); sw.innerHTML = ''; sw.style.flexWrap = 'wrap';
  for (let i = 0; i < n; i++) {
    const lab = el('label', { class: 'sw', style: `--c:${e.colors[i]}`, title: `Color ${i + 1}` });
    const inp = el('input', { type: 'color', value: e.colors[i], 'aria-label': `Color ${i + 1}` });
    inp.oninput = () => { lab.style.setProperty('--c', inp.value); targets().forEach(x => x.colors[i] = inp.value); paintBar(targets()[0]); saveLighting(); };
    lab.append(inp);
    if (n > min) { const x = el('button', { type: 'button', 'aria-label': `Quitar color ${i + 1}`, style: 'all:unset;position:absolute;top:-2px;right:1px;z-index:2;font-size:12px;cursor:pointer;color:#fff;text-shadow:0 0 4px #000' }, '×'); x.onclick = ev => { ev.preventDefault(); edit(t => { t.colors.splice(i, 1); t.colors.push('#ffffff'); t.colorCount = Math.max(min, t.colorCount - 1); }); }; lab.append(x); }
    sw.append(lab);
  }
  if (n < max) { const add = el('button', { type: 'button', class: 'sw', style: '--c:transparent;display:grid;place-items:center;border-style:dashed;font-size:22px;color:var(--muted)', 'aria-label': 'Añadir color' }, '+'); add.onclick = () => edit(t => t.colorCount = Math.min(max, t.colorCount + 1)); sw.append(add); }
  // presets
  let pr = $('#presets');
  if (!pr) { pr = el('div', { id: 'presets', class: 'chips' }); $('#pbar').after(pr); }
  pr.hidden = e.mode === 'static';
  pr.innerHTML = '';
  const chip = (name, cols, mine) => {
    const b = el('button', { type: 'button', class: 'chip', title: mine ? 'Tu degradado' : 'Predefinido', style: `background:linear-gradient(90deg,${cols.length > 1 ? cols.join(',') : cols[0] + ',' + cols[0]});color:#fff;text-shadow:0 1px 3px #000;${mine ? 'box-shadow:inset 0 0 0 2px rgba(255,255,255,.55)' : ''}` }, esc(name) + (mine ? ' <span aria-hidden="true" style="opacity:.8;margin-left:4px">★</span>' : ''));
    b.onclick = () => edit(t => { cols.forEach((c, i) => t.colors[i] = c); t.colorCount = Math.max(e.mode === 'temperature' ? 2 : 1, cols.length); });
    if (mine) b.oncontextmenu = ev => { ev.preventDefault(); if (confirm(`¿Eliminar tu degradado "${name}"?`)) bridge.send({ type: 'deleteGradient', name }); };
    pr.append(b);
  };
  Object.entries(PRESETS).forEach(([name, cols]) => chip(name, cols, false));
  S.gradients.forEach(g => chip(g.name, g.colors, true));
  if (e.mode !== 'static') {
    const save = el('button', { type: 'button', class: 'chip', style: 'border-style:dashed' }, '＋ Guardar degradado');
    save.onclick = () => { const name = prompt('Nombre para tu degradado:'); if (name?.trim()) bridge.send({ type: 'saveGradient', name: name.trim(), colors: e.colors.slice(0, e.colorCount) }); };
    pr.append(save);
    const hint = el('div', { class: 'sub', style: 'margin:0;width:100%' }, S.gradients.length ? 'Los tuyos llevan ★ · clic derecho para eliminar uno' : '');
    pr.append(hint);
  }
  $('#ccount').innerHTML = `<span class="sub" style="margin:0 6px 0 0">${n} / ${max}</span>`;
  paintBar(e);
}
function paintBar(e) { const n = e.mode === 'static' ? 1 : e.colorCount, cols = e.colors.slice(0, Math.max(1, n)); $('#pbar').style.background = cols.length > 1 ? `linear-gradient(90deg,${cols.join(',')})` : cols[0]; }

const sUpd = knob($('#speed'), $('#o-speed'), v => `Ciclo de ${v} s`);
const wUpd = knob($('#mwidth'), $('#o-width'), v => `${v} % del recorrido`);
$('#mwidth').addEventListener('change', e => edit(x => x.width = +e.target.value));
$('#mmirror').onclick = () => edit(x => x.mirror = !targets()[0].mirror);
$('#speed').addEventListener('change', e => edit(x => x.period = +e.target.value));
$('#across').onclick = () => edit(x => x.across = !targets()[0].across);
$('#reverse').onclick = () => edit(x => x.reverse = !targets()[0].reverse);
$('#lsrc').onchange = e => edit(x => x.source = e.target.value);
$('#tmin').onchange = e => edit(x => x.minTemp = +e.target.value);
$('#tmax').onchange = e => edit(x => x.maxTemp = +e.target.value);
const bUpd = knob($('#bright'), $('#o-bright'), v => v + ' %');
$('#bright').addEventListener('change', e => { S.lighting.brightness = +e.target.value; saveLighting(); });
$('#gpuRgb').onclick = () => {
  const on = !S.lighting.gpuLighting;
  if (on && !confirm(`Activar la luz de la ${S.gpuRgb}.\n\nSe escriben solo registros volátiles (color y modo) por I²C; nunca se guarda nada en la tarjeta. Se apagará sola si hay errores.\n\n¿Continuar?`)) return;
  S.lighting.gpuLighting = on; setSwitch($('#gpuRgb'), on); saveLighting();
  setTimeout(() => bridge.send({ type: 'reinit' }), 1500); // the element appears/disappears
  toast(on ? 'Luz de la gráfica activada: aparece como elemento "RTX 4090"' : 'Luz de la gráfica desactivada (se queda con el último color)');
};
$('#lightsOn').onclick = () => { S.lighting.enabled = !S.lighting.enabled; setSwitch($('#lightsOn'), S.lighting.enabled); saveLighting(); };
$('#selAll').onclick = () => { S.sel = new Set(elements().map(e => e.id)); $$('#stage .el').forEach(x => x.setAttribute('aria-pressed', 'true')); renderLightPanel(); };
$('#colorTest').onclick = () => { if (confirm('Durante unos 18 segundos todas las luces cambiarán a rojo, verde, azul, blanco y rojo de efecto, para que compares unos ventiladores con otros.\n\nDespués vuelven a tu configuración. ¿Empezar?')) bridge.send({ type: 'colorTest' }); };
$('#identify').onclick = () => { bridge.send({ type: 'identify', zones: targets().map(e => e.id) }); $('#identify').disabled = true; toast('Solo lo seleccionado se enciende en blanco 3 s'); };
$('#lname').addEventListener('change', e => {
  const v = e.target.value.trim(); const list = targets(); if (!v) return;
  const first = list[0];
  if (first.group && list.every(x => x.group === first.group)) groupOf(first).name = v;
  else if (list.length === 1) first.name = v;
  buildLighting(); saveLighting();
});
$('#lname').addEventListener('keydown', e => { if (e.key === 'Enter') e.target.blur(); });
/** Moves the element one place along the wave, swapping with the next/previous one of its own group (or of the independents). */
function moveSel(d) {
  const id = [...S.sel][0], arr = S.lighting.elements, e = arr.find(x => x.id === id);
  if (!e) return;
  const same = x => (x.group || null) === (e.group || null);
  const i = arr.indexOf(e); let j = i + d;
  while (j >= 0 && j < arr.length && !same(arr[j])) j += d;
  if (j < 0 || j >= arr.length) return;
  [arr[i], arr[j]] = [arr[j], arr[i]]; buildLighting(); saveLighting();
}
/**
 * Drag and drop: puts `dragId` before/after `targetId`. Inside a group this reorders the wave; onto another group
 * the element joins it (and takes its effect), onto the independents it leaves its group.
 */
function placeElement(dragId, targetId, after) {
  const arr = S.lighting.elements, a = arr.find(x => x.id === dragId), t = arr.find(x => x.id === targetId);
  if (!a || !t || a === t) return;
  const from = a.group || null, to = t.group || null;
  if (from !== to) {
    if (to) Object.assign(a, settingsOf(t));
    a.group = to;
  }
  arr.splice(arr.indexOf(a), 1);
  arr.splice(arr.indexOf(t) + (after ? 1 : 0), 0, a);
  S.sel = new Set([a.id]);
  tidyGroups(); buildLighting(); saveLighting();
  if (from !== to) toast(to ? `«${a.name}» ahora está en el grupo «${groupOf(a)?.name}»` : `«${a.name}» sale del grupo y va por su cuenta`, 'ok');
}
$('#moveUp').onclick = () => moveSel(-1); $('#moveDown').onclick = () => moveSel(1);

/* ---------------- profiles ---------------- */
function renderProfiles() {
  let view = $('#profiles');
  if (!view) {
    $('.nav[data-view="light"]').after(el('button', { class: 'nav', 'data-view': 'profiles' }, `<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8"><path d="M4 6h16M4 12h16M4 18h10"/><circle cx="19" cy="18" r="2.5"/></svg>Perfiles`));
    $('.nav[data-view="profiles"]').addEventListener('click', () => show('profiles'));
    view = el('section', { class: 'view', id: 'profiles', 'aria-labelledby': 't-prof' });
    view.innerHTML = `<div class="head"><div><h1 id="t-prof">Perfiles</h1><div class="sub">Guarda y recupera toda la configuración o solo la iluminación</div></div></div>
      <div class="card" style="padding:22px;margin-bottom:22px;display:flex;gap:14px;align-items:center;flex-wrap:wrap">
        <input type="text" id="pname" placeholder="Nombre del perfil (p. ej. Silencio, Juego, Noche)" style="flex:1;min-width:260px" aria-label="Nombre del perfil">
        <div class="seg" id="pkind"></div><button class="btn" id="psave">Guardar perfil actual</button></div>
      <div id="plists"></div>`;
    $('main').append(view);
    let kind = 'full';
    const drawKind = () => seg($('#pkind'), [['full', 'Todo'], ['lighting', 'Solo iluminación']], kind, v => { kind = v; drawKind(); });
    drawKind();
    $('#psave').onclick = () => {
      const name = $('#pname').value.trim(); if (!name) { toast('Escribe un nombre para el perfil', 'error'); return; }
      if (kind === 'full' && dirty()) { toast('Guarda antes los cambios de ventiladores: el perfil usa la configuración guardada', 'error'); return; }
      bridge.send({ type: 'saveProfile', name, kind }); $('#pname').value = '';
    };
  }
  const box = $('#plists'); box.innerHTML = '';
  [['full', 'Completos', 'Ventiladores, curvas, vigilante e iluminación'], ['lighting', 'Solo iluminación', 'Efectos, colores y grupos']].forEach(([k, title, desc]) => {
    const items = S.profiles.filter(p => p.kind === k);
    const sec = el('div', { style: 'margin-bottom:22px' }, `<div class="section-title"><h2>${title}</h2><span class="tag">${desc}</span></div>`);
    const grid = el('div', { class: 'fans' });
    if (!items.length) grid.innerHTML = `<div class="card empty" style="grid-column:1/-1">Aún no hay perfiles ${k === 'full' ? 'completos' : 'de iluminación'}</div>`;
    items.forEach(p => {
      const card = el('div', { class: 'card', style: 'padding:18px;display:grid;gap:12px' });
      card.innerHTML = `<div class="row"><b style="font-size:15px">${esc(p.name)}</b><span class="tag">${k === 'full' ? 'todo' : 'luces'}</span></div><div class="sub" style="margin:0">${new Date(p.created).toLocaleString()}</div>
        <div class="row" style="justify-content:flex-start;gap:8px"><button class="btn small">Aplicar</button><button class="btn danger small">Eliminar</button></div>`;
      const [apply, del] = card.querySelectorAll('button');
      apply.onclick = () => { if (k === 'full' && dirty() && !confirm('Hay cambios de ventiladores sin guardar que se perderán. ¿Aplicar el perfil?')) return; bridge.send({ type: 'applyProfile', id: p.id }); };
      del.onclick = () => { if (confirm(`¿Eliminar el perfil "${p.name}"?`)) bridge.send({ type: 'deleteProfile', id: p.id }); };
      grid.append(card);
    });
    sec.append(grid); box.append(sec);
  });
}

/* ---------------- startup with Windows ---------------- */
function renderStartup() {
  const card = $('#startupCard'); if (!card || !S.startup) return;
  const st = S.startup;
  card.innerHTML = `<div class="row"><div><div class="label">Arranque</div><div style="font-size:15px;font-weight:600;margin-top:3px">Iniciar con Windows</div>
      <div class="sub" style="margin:2px 0 0">Al iniciar sesión, en la bandeja, sin preguntar permisos (tarea programada con privilegios)</div></div>
      <button class="switch" role="switch" id="autostartSw" aria-label="Iniciar con Windows"></button></div>
    ${st.fanControl === 'enabled' ? `<div class="flow bad">FanControl también arranca con Windows y competiría por los ventiladores.
       <button class="btn small" id="fcOff" style="margin-left:auto">Desactivar el arranque de FanControl</button></div>`
      : st.fanControl === 'disabled' ? `<div class="flow">El arranque de FanControl está desactivado. <button class="linkbtn" id="fcOn" style="margin-left:auto">Volver a activarlo</button></div>` : ''}
    ${st.icue === 'enabled' ? `<div class="flow bad">iCUE arranca con Windows y competiría por los controladores. Desactívalo en Configuración → Aplicaciones → Inicio.</div>`
      : st.icue === 'disabled' ? `<div class="sub" style="margin:0">iCUE no arranca con Windows ✓</div>` : ''}`;
  setSwitch($('#autostartSw'), st.enabled);
  $('#autostartSw').onclick = () => bridge.send({ type: 'autostart', on: !S.startup.enabled });
  $('#fcOff') && ($('#fcOff').onclick = () => bridge.send({ type: 'fanControlStartup', on: false }));
  $('#fcOn') && ($('#fcOn').onclick = () => bridge.send({ type: 'fanControlStartup', on: true }));
}

/* ---------------- start ---------------- */
if (!window.chrome?.webview) {
  const s = document.createElement('script'); s.src = 'mock.js'; s.onload = () => bridge.send({ type: 'ready' }); document.body.append(s);
} else bridge.send({ type: 'ready' });
