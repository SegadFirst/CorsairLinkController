'use strict';
/* New fan notice + direction test + calibration (also for fans already configured, from their drawer). */

const W = { snoozed: new Set(), open: null, calib: {}, results: {} };
const fanKey = f => `${f.device}:${f.channel}`;
const devLabel = f => f.device === 'link' ? `iCUE LINK · canal ${f.channel}` : `Commander CORE · puerto ${f.channel}`;

const dlg = el('dialog', { id: 'newFanDlg', class: 'card nf', 'aria-labelledby': 'nfTitle' });
document.body.append(dlg);

/* called on every status: shows the notice for the first fan not yet answered */
function newFansChanged(list) {
  S.newFans = list || [];
  if (W.open && !S.newFans.some(f => fanKey(f) === W.open)) { dlg.close(); W.open = null; }
  if (W.open || !S.fans) return;
  const next = S.newFans.find(f => !W.snoozed.has(fanKey(f)));
  if (next) openNewFan(next);
}

function openNewFan(f) {
  W.open = fanKey(f);
  const sibling = S.fans.controls.find(c => c.device === f.device && !c.isPump) ?? S.fans.controls.find(c => !c.isPump);
  const st = { name: f.device === 'link' ? `Ventilador LINK ${f.channel}` : `Ventilador puerto ${f.channel}`, dir: 'out', curve: f.suggested || sibling?.curve, copy: sibling?.name, light: '', profiles: true };
  const zone = f.device === 'link' ? `link.ch${f.channel}` : `core.port${f.channel}`;
  const curves = S.fans.curves.map(c => c.name);
  const others = S.fans.controls.filter(c => !c.isPump && c.device !== 'gpu');
  const lightEls = (S.lighting?.elements ?? []).filter(e => e.id !== zone);

  dlg.innerHTML = `
    <div class="nf-head"><div class="nf-ico">${bladesSVG('fan')}</div>
      <div><div class="label">Nuevo dispositivo</div><h2 id="nfTitle">Ventilador nuevo detectado</h2>
        <div class="sub" style="margin:2px 0 0">${esc(devLabel(f))} · <b id="nfRpm">${f.rpm ?? '—'}</b> rpm · todavía sin curva</div></div></div>
    <div class="nf-body">
      <div class="prow"><span>Nombre</span><input type="text" id="nfName" value="${esc(st.name)}" aria-label="Nombre"></div>
      <div class="prow"><span>Aire</span><div class="seg" id="nfDir"></div></div>
      <div class="pgrp"><div class="row"><div class="label">Comprobar</div></div>
        <div class="row" style="justify-content:flex-start;gap:8px;flex-wrap:wrap">
          <button class="btn ghost small" id="nfTest">Probar sentido · 15 s al 100 %</button>
          <button class="btn ghost small" id="nfCal">Calibrar · ~4 min</button></div>
        <div class="sub" style="margin:0" id="nfCalText">Calibrar mide a qué % arranca, a cuál se para y sus RPM máximas.</div>
        <div class="nf-prog" hidden><i id="nfBar"></i></div></div>
      <div class="prow"><span>Curva</span><select id="nfCurve" aria-label="Curva">${curves.map(c => `<option${c === st.curve ? ' selected' : ''}>${esc(c)}</option>`).join('')}</select></div>
      <div class="prow"><span>Ajustes como</span><select id="nfCopy" aria-label="Copiar ajustes de">${others.map(c => `<option${c.name === st.copy ? ' selected' : ''}>${esc(c.name)}</option>`).join('')}</select></div>
      <div class="prow"><span>Iluminación</span><select id="nfLight" aria-label="Iluminación"><option value="">Como está (color por defecto)</option>${lightEls.map(e => `<option value="${esc(e.id)}">Igual que ${esc(e.name)}</option>`).join('')}</select></div>
      <div class="prow"><span>Perfiles</span><div class="row" style="justify-content:flex-start;gap:10px"><button class="switch" role="switch" id="nfProf" aria-label="Añadir a los perfiles completos"></button><span class="sub" style="margin:0">Añadir también a los perfiles completos</span></div></div>
    </div>
    <div class="nf-foot"><button class="linkbtn" id="nfIgnore">No volver a avisar</button><div class="spacer"></div>
      <button class="btn ghost" id="nfLater">Ahora no</button><button class="btn" id="nfAdd">Añadir ventilador</button></div>`;

  const dir = () => seg($('#nfDir'), [['in', 'Entra'], ['out', 'Sale']], st.dir, v => { st.dir = v; dir(); });
  dir();
  setSwitch($('#nfProf'), st.profiles);
  $('#nfProf').onclick = () => { st.profiles = !st.profiles; setSwitch($('#nfProf'), st.profiles); };
  $('#nfTest').onclick = () => testFan(f, $('#nfTest'));
  $('#nfCal').onclick = () => calibrate(f);
  $('#nfLater').onclick = () => { W.snoozed.add(fanKey(f)); dlg.close(); W.open = null; newFansChanged(S.newFans); };
  $('#nfIgnore').onclick = () => { if (!confirm('No se volverá a avisar de este ventilador y seguirá sin curva. ¿Seguro?')) return; bridge.send({ type: 'fanIgnore', device: f.device, channel: f.channel }); W.snoozed.add(fanKey(f)); dlg.close(); W.open = null; };
  $('#nfAdd').onclick = () => {
    const name = $('#nfName').value.trim() || st.name;
    const base = S.fans.controls.find(c => c.name === $('#nfCopy').value) ?? {};
    const cal = W.results[fanKey(f)];
    const fullName = /entrada|salida/i.test(name) ? name : `${name} (${st.dir === 'in' ? 'entrada' : 'salida'})`;
    const control = { ...clone(base), name: uniqueControlName(fullName), device: f.device, channel: f.channel, curve: $('#nfCurve').value, enabled: true, isPump: false, manual: null,
      ...(cal ? { start: cal.startPercent, stop: cal.stopPercent } : {}) };
    S.fans.controls.push(control);
    bridge.send({ type: 'saveFans', config: S.fans });
    if (st.profiles) bridge.send({ type: 'addFanToProfiles', control });
    const light = $('#nfLight').value;
    if (light && S.lighting) {
      const src = elById(light), me = elById(zone);
      if (src && me) { if (src.group) me.group = src.group; else Object.assign(me, settingsOf(src)); saveLighting(); if (S.view === 'light') buildLighting(); }
    }
    W.snoozed.add(fanKey(f)); dlg.close(); W.open = null;
    toast(`«${control.name}» añadido`, 'ok');
  };
  dlg.showModal();
}
function uniqueControlName(base) { let n = base, i = 2; while (S.fans.controls.some(c => c.name.toLowerCase() === n.toLowerCase())) n = `${base} ${i++}`; return n; }

/* 100 % for 15 s, then back to its curve */
function testFan(f, btn) {
  bridge.send({ type: 'fanTest', device: f.device, channel: f.channel, percent: 100, seconds: 15 });
  let left = 15; btn.disabled = true;
  const t = setInterval(() => { btn.textContent = `Al 100 % · ${--left} s`; if (left <= 0) { clearInterval(t); btn.disabled = false; btn.textContent = 'Probar sentido · 15 s al 100 %'; } }, 1000);
  btn.textContent = `Al 100 % · ${left} s`;
}

function calibrate(f, onDone) {
  if (S.calibrating) { toast('Ya hay una calibración en marcha', 'info'); return; }
  W.calib[fanKey(f)] = onDone ?? null;
  bridge.send({ type: 'fanCalibrate', device: f.device, channel: f.channel, isPump: !!f.isPump });
  calibUi(fanKey(f), 'Empezando…', 0);
}
function calibUi(key, text, pct) {
  const inDlg = W.open === key;
  const tEl = inDlg ? $('#nfCalText') : $('#dcalText'), bar = inDlg ? $('#nfBar') : $('#dcalBar');
  if (tEl) tEl.textContent = text;
  if (bar) { bar.parentElement.hidden = false; bar.style.width = pct + '%'; }
  ['#nfCal', '#dcal'].forEach(s => { const b = $(s); if (b) b.disabled = pct < 100; });
}
function onCalib(msg) { calibUi(msg.key, msg.text, msg.pct); }
function onCalibDone(msg) {
  const r = msg.result;
  if (msg.error || !r) { calibUi(msg.key, 'No se pudo calibrar: ' + (msg.error ?? ''), 100); return; }
  W.results[msg.key] = r;
  calibUi(msg.key, `Arranca al ${r.startPercent} % · sigue girando hasta el ${r.stopPercent} % · máximo ${r.maxRpm} rpm · más lento ${r.minRpm} rpm`, 100);
  const tEl = W.open === msg.key ? $('#nfCalText') : $('#dcalText');
  if (tEl && r.points?.length > 1) {
    const pts = r.points, mx = Math.max(...pts.map(p => p[1]), 1);
    const line = pts.map(p => `${(p[0] * 2.4).toFixed(1)},${(70 - p[1] / mx * 64).toFixed(1)}`).join(' ');
    tEl.insertAdjacentHTML('afterend', `<svg viewBox="0 0 240 74" class="calchart" role="img" aria-label="RPM según el porcentaje"><polyline points="${line}" fill="none" stroke="#38e1ff" stroke-width="2"/>${pts.map(p => `<circle cx="${p[0] * 2.4}" cy="${70 - p[1] / mx * 64}" r="2" fill="#8b5cff"><title>${p[0]} % → ${p[1]} rpm</title></circle>`).join('')}<text x="2" y="10" fill="#8a90a6" font-size="9">${mx} rpm</text><text x="210" y="72" fill="#8a90a6" font-size="9">100 %</text></svg>`);
  }
  const done = W.calib[msg.key]; delete W.calib[msg.key];
  if (done) done(r);
}

/* drawer of an existing fan: test and calibrate */
function drawerTools() {
  if (S.drawer < 0 || !S.fans) return;
  const c = S.fans.controls[S.drawer];
  let box = $('#dtools');
  if (!box) {
    box = el('div', { id: 'dtools', class: 'pgrp' });
    $('#qmin').closest('.knob').parentElement.after(box);
  }
  box.hidden = false;
  box.innerHTML = `<div class="row"><div class="label">Comprobar</div><span class="sub" style="margin:0">arranca ${c.start} % · se para ${c.stop} %</span></div>
    <div class="row" style="justify-content:flex-start;gap:8px;flex-wrap:wrap"><button class="btn ghost small" id="dtest">Probar · 15 s al 100 %</button><button class="btn ghost small" id="dcal">Calibrar · ~4 min</button></div>
    <div class="sub" style="margin:0" id="dcalText"></div><div class="nf-prog" hidden><i id="dcalBar"></i></div>`;
  const f = { device: c.device, channel: c.channel, isPump: !!c.isPump };
  $('#dtest').onclick = () => testFan(f, $('#dtest'));
  $('#dcal').onclick = () => calibrate(f, r => {
    const ctl = S.fans.controls.find(x => x.device === r.device && x.channel === r.channel);
    if (!ctl) return;
    ctl.start = r.startPercent; ctl.stop = r.stopPercent;
    updateSaveBar(); drawerTools();
    toast('Calibrado: guarda los cambios para aplicarlo', 'ok');
  });
}
