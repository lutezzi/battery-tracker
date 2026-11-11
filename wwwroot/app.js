import { DeviceStage } from './scene.js';

const $ = (s) => document.querySelector(s);
const host = window.chrome?.webview;
const send = (msg) => host?.postMessage(msg);

const COLORS = { good: '#00e5a0', warn: '#ffb020', bad: '#ff4d5e', charge: '#3aa0ff', off: '#5b6170' };
const cards = new Map(); // id -> { el, stage }
let state = null;
let lowThreshold = 20;

// ---------- yardımcılar ----------

function level(d) {
  if (!d.connected) return 'off';
  if (d.charging) return 'charge';
  if (d.percent == null) return 'off';
  if (d.percent <= lowThreshold) return 'bad';
  if (d.percent <= 50) return 'warn';
  return 'good';
}

function ago(iso) {
  if (!iso) return '';
  const s = (Date.now() - new Date(iso).getTime()) / 1000;
  if (s < 60) return 'az önce';
  if (s < 3600) return `${Math.floor(s / 60)} dk önce`;
  if (s < 86400) return `${Math.floor(s / 3600)} sa önce`;
  return `${Math.floor(s / 86400)} gün önce`;
}

function prettyName(n) {
  // "G305 Lightspeed Wireless Gaming Mouse" -> "G305 Lightspeed"
  return n.replace(/\s+Wireless Gaming Mouse$/i, '').replace(/^JBL\s+TUNE\s*/i, 'JBL Tune ');
}

function subline(d) {
  const parts = [];
  if (!d.connected) {
    parts.push('Bağlı değil');
    if (d.percent != null && d.lastKnownAt) parts.push(`son okuma ${ago(d.lastKnownAt)}`);
  } else {
    if (d.charging) parts.push('Şarj oluyor');
    if (d.note && d.note !== 'Bağlı değil') parts.push(d.note);
    if (d.stale && d.lastKnownAt) parts.push(`son okuma ${ago(d.lastKnownAt)}`);
    if (d.approximate) parts.push('yaklaşık değer');
    if (!parts.length) parts.push(d.percent >= 80 ? 'Pil iyi durumda' : d.percent <= lowThreshold ? 'Şarja tak' : 'Kullanımda');
  }
  return parts.join(' · ');
}

function statusChip(d, lv) {
  if (lv === 'off') return 'Çevrimdışı';
  if (lv === 'charge') return '⚡ Şarjda';
  if (lv === 'bad') return 'Düşük pil';
  return '';
}

// ---------- kartlar ----------

function createCard(d) {
  const el = $('#card-tpl').content.firstElementChild.cloneNode(true);
  el.style.animationDelay = `${cards.size * 70}ms`;
  const bar = el.querySelector('.bar');
  for (let i = 0; i < 20; i++) bar.appendChild(document.createElement('i'));
  el.querySelector('.model-hint').addEventListener('click', () => send({ type: 'openModels' }));
  $('#grid').appendChild(el);
  const stage = new DeviceStage(el.querySelector('canvas'), d.kind);
  const c = { el, stage };
  cards.set(d.id, c);
  return c;
}

function updateCard(c, d) {
  const { el, stage } = c;
  const lv = level(d);
  el.dataset.level = lv;
  el.querySelector('.name').textContent = prettyName(d.name);
  el.querySelector('.name').title = d.name;
  el.querySelector('.sub').textContent = subline(d);
  el.querySelector('.chip.source').textContent = d.source;
  el.querySelector('.chip.status').textContent = statusChip(d, lv);

  const num = el.querySelector('.num');
  const target = d.percent ?? null;
  animateNumber(num, target, d.approximate);

  const on = target == null ? 0 : Math.max(target > 0 ? 1 : 0, Math.round(target / 5));
  el.querySelectorAll('.bar i').forEach((seg, i) => seg.classList.toggle('on', i < on));

  stage.setAccent(COLORS[lv], { pulse: lv === 'charge' || lv === 'bad', active: d.connected });

  const hint = el.querySelector('.model-hint');
  hint.querySelector('span').innerHTML = `Gerçek model ekle: <code>${d.modelHint}</code>`;
  let transform = null;
  try { transform = d.modelTransform ? JSON.parse(d.modelTransform) : null; } catch { /* hatalı json -> yok say */ }
  const loading = el.querySelector('.loading');
  stage.setModel(d.model, transform, (s) => {
    loading.hidden = s !== 'loading';
    hint.hidden = s === 'model' || s === 'loading';
    if (s === 'error') hint.querySelector('span').innerHTML = `Model açılamadı: <code>${d.modelHint}</code>`;
  });
  if (d.modelPreparing) {
    // Uygulama büyük modeli arka planda küçültüyor; bitince yeni durumla gerçek model gelecek.
    loading.hidden = false;
    hint.hidden = true;
  } else if (!d.model) {
    loading.hidden = true;
    hint.hidden = false;
  }
}

function animateNumber(el, target, approx) {
  if (target == null) { el.textContent = '—'; el.dataset.v = ''; el.nextElementSibling.hidden = true; return; }
  el.nextElementSibling.hidden = false;
  const from = el.dataset.v === '' || el.dataset.v == null ? 0 : Number(el.dataset.v);
  el.dataset.v = target;
  const prefix = approx ? '~' : '';
  if (from === target) { el.textContent = prefix + target; return; }
  const t0 = performance.now(), dur = 900;
  const step = (now) => {
    const k = Math.min(1, (now - t0) / dur);
    const e = 1 - Math.pow(1 - k, 3);
    el.textContent = prefix + Math.round(from + (target - from) * e);
    if (k < 1 && el.dataset.v == target) requestAnimationFrame(step);
  };
  requestAnimationFrame(step);
}

// ---------- durum ----------

function render(s) {
  state = s;
  lowThreshold = s.settings.lowThreshold;
  $('#refresh').classList.remove('spin');

  const ids = new Set(s.devices.map((d) => d.id));
  for (const [id, c] of cards) {
    if (!ids.has(id)) { c.stage.dispose(); c.el.remove(); cards.delete(id); }
  }
  for (const d of s.devices) updateCard(cards.get(d.id) ?? createCard(d), d);

  // sıralama: önce bağlı olanlar
  s.devices.forEach((d) => $('#grid').appendChild(cards.get(d.id).el));

  const connected = s.devices.filter((d) => d.connected && d.percent != null);
  $('#empty').hidden = s.devices.length > 0 || !s.updated;
  $('#subtitle').textContent = !s.updated ? 'Cihazlar aranıyor…'
    : connected.length ? `${connected.length} cihaz bağlı` + (s.devices.length > connected.length ? ` · ${s.devices.length - connected.length} çevrimdışı` : '')
    : 'Bağlı cihaz yok';

  const low = connected.filter((d) => !d.charging).sort((a, b) => a.percent - b.percent)[0];
  const pill = $('#lowest');
  pill.hidden = !low;
  if (low) {
    pill.style.setProperty('--c', COLORS[level(low)]);
    pill.innerHTML = `<i></i>En düşük: <b>${prettyName(low.name)}</b> ${low.approximate ? '~' : ''}${low.percent}%`;
  }

  $('#updated').textContent = s.updated
    ? `Son güncelleme ${new Date(s.updated).toLocaleTimeString('tr-TR', { hour: '2-digit', minute: '2-digit', second: '2-digit' })} · 5 saniyede bir yenilenir`
    : '';

  $('#threshold').value = lowThreshold;
  $('#threshold-out').textContent = `%${lowThreshold}`;
  $('#autostart').checked = s.settings.autostart;
  $('#models-dir').textContent = s.modelsDir;
}

// "son okuma 5 dk önce" yazıları güncel kalsın
setInterval(() => state && state.devices.forEach((d) => {
  const c = cards.get(d.id);
  if (c) c.el.querySelector('.sub').textContent = subline(d);
}), 30_000);

// ---------- olaylar ----------

host?.addEventListener('message', (e) => {
  const m = e.data;
  if (m.type === 'state') render(m);
  else if (m.type === 'polling') $('#refresh').classList.add('spin');
});

$('#refresh').addEventListener('click', () => { $('#refresh').classList.add('spin'); send({ type: 'refresh' }); });

const drawer = $('#drawer'), scrim = $('#scrim');
const openDrawer = (open) => {
  drawer.classList.toggle('open', open);
  drawer.setAttribute('aria-hidden', String(!open));
  scrim.hidden = !open;
  if (open) $('#close-settings').focus();
};
$('#open-settings').addEventListener('click', () => openDrawer(true));
$('#close-settings').addEventListener('click', () => openDrawer(false));
scrim.addEventListener('click', () => openDrawer(false));
addEventListener('keydown', (e) => { if (e.key === 'Escape') openDrawer(false); if (e.key === 'F5') { e.preventDefault(); send({ type: 'refresh' }); } });

$('#threshold').addEventListener('input', (e) => ($('#threshold-out').textContent = `%${e.target.value}`));
$('#threshold').addEventListener('change', (e) => send({ type: 'setThreshold', value: Number(e.target.value) }));
$('#autostart').addEventListener('change', (e) => send({ type: 'setAutostart', value: e.target.checked }));
$('#open-models').addEventListener('click', () => send({ type: 'openModels' }));

send({ type: 'ready' });
