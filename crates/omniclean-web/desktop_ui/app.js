/* OmniClean — Neutral-Black Acrylic Desktop UI Controller */
'use strict';

const TAB_ORDER = [
  'dashboard', 'cleaner', 'largefiles', 'duplicates', 'startup',
  'debloat', 'uninstall', 'history', 'restore', 'settings',
];

const state = {
  tab: 'dashboard',
  vitals: null,
  cpuHistory: Array(24).fill(2),
  ramHistory: Array(24).fill(40),
  dashChartMode: 'both', // 'both' | 'cpu' | 'ram'
  selectedDrive: 'C:',
  groups: [],
  scanResults: new Map(),
  selectedTargets: new Set(),
  cleanerSearch: '',
  cleanerGroup: 'all',
  showTechPaths: false,
  dryRun: true,
  cleanLogs: ['OmniClean ready. Click Rescan or select targets to clean.'],
  largeFiles: [],
  largeMinMB: 100,
  largeSummary: 'Walks the whole volume (skipping reparse points & core system folders).',
  duplicates: [],
  dupesSummary: 'Two-phase SHA-256 duplicate finder across user folders.',
  startup: [],
  debloat: null,
  debloatFeatures: new Set(),
  debloatApps: new Set(),
  debloatSearch: '',
  debloatTier: 'all',
  showDebloatTech: false,
  debloatDryRun: true,
  debloatLog: [],
  uninstallApps: [],
  uninstallSearch: '',
  uninstallSort: 'name_asc',
  uninstallSelected: new Set(),
  leftovers: [],
  leftoverSelected: new Set(),
  uninstallMsg: '',
  history: [],
  historyType: 'all',
  historyDays: 0,
  historyManifest: '',
  restorePoints: [],
  restoreMsg: '',
  settings: null,
  scheduled: false,
  settingsMsg: '',
  updateInfo: null,
  updateStatus: 'Checking on launch...',
  tasks: {},
};

// ---- Native Window IPC (tao + wry) ----
function sendIpc(cmd) {
  if (window.ipc && typeof window.ipc.postMessage === 'function') {
    window.ipc.postMessage(cmd);
  }
}

document.getElementById('btn-min').addEventListener('click', () => sendIpc('minimize'));
document.getElementById('btn-max').addEventListener('click', () => sendIpc('maximize'));
document.getElementById('btn-close').addEventListener('click', () => sendIpc('close'));

const dragEl = document.getElementById('titlebar-drag');
dragEl.addEventListener('mousedown', (e) => {
  if (e.button === 0 && e.detail === 1) sendIpc('drag');
});
dragEl.addEventListener('dblclick', () => sendIpc('maximize'));

// ---- Keyboard Shortcuts ----
document.addEventListener('keydown', (e) => {
  if (e.key === 'Escape') {
    const modal = document.getElementById('confirm-modal');
    if (!modal.classList.contains('hidden')) {
      document.getElementById('modal-cancel').click();
    }
    return;
  }
  if (e.ctrlKey && !e.shiftKey && !e.altKey) {
    const num = e.key === '0' ? 9 : (e.key >= '1' && e.key <= '9' ? Number(e.key) - 1 : -1);
    if (num >= 0 && num < TAB_ORDER.length) {
      e.preventDefault();
      switchTab(TAB_ORDER[num]);
    }
  }
});

// ---- Toast Notifications ----
function showToast(message, tone = 'accent') {
  const stack = document.getElementById('toast-stack');
  const dotColor = tone === 'emerald' ? '#34d399'
    : tone === 'amber' ? '#fbbf24'
    : tone === 'rose' ? '#fb7185'
    : '#38BDF8';
  const el = document.createElement('div');
  el.className = 'toast';
  el.innerHTML = `<span class="toast-dot" style="background:${dotColor};"></span><span>${esc(message)}</span>`;
  stack.appendChild(el);
  setTimeout(() => {
    el.style.opacity = '0';
    el.style.transition = 'opacity 200ms ease';
    setTimeout(() => el.remove(), 220);
  }, 3000);
}

// ---- Helpers ----
function fmtBytes(bytes) {
  if (!bytes || bytes <= 0) return '0 B';
  const gb = 1024 ** 3, mb = 1024 ** 2, kb = 1024;
  if (bytes >= gb) return (bytes / gb).toFixed(1) + ' GB';
  if (bytes >= mb) return (bytes / mb).toFixed(1) + ' MB';
  if (bytes >= kb) return (bytes / kb).toFixed(1) + ' KB';
  return bytes + ' B';
}

function fmtMB(mb) {
  if (!mb || mb < 0.05) return '0.0 MB';
  return mb >= 1024 ? (mb / 1024).toFixed(2) + ' GB' : mb.toFixed(1) + ' MB';
}

function fmtUptime(secs) {
  const d = Math.floor(secs / 86400);
  const h = Math.floor((secs % 86400) / 3600);
  const m = Math.floor((secs % 3600) / 60);
  if (d > 0) return `${d}d ${h}h ${m}m`;
  if (h > 0) return `${h}h ${m}m`;
  return `${m}m`;
}

function esc(str) {
  return String(str ?? '')
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;');
}

async function apiGet(url) {
  const r = await fetch(url);
  return r.json();
}

async function apiPost(url, body) {
  const r = await fetch(url, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(body || {}),
  });
  return r.json();
}

// ---- Per-Task Animated Progress System ----
const TASK_SPINNER_SVG = `<svg class="spin" width="15" height="15" viewBox="0 0 24 24" fill="none"><circle cx="12" cy="12" r="9" stroke="rgba(255,255,255,0.14)" stroke-width="2.5"/><path d="M21 12a9 9 0 0 0-9-9" stroke="#38BDF8" stroke-width="2.5" stroke-linecap="round"/></svg>`;
const TASK_OK_SVG = `<svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="#34d399" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round"><polyline points="20 6 9 17 4 12"/></svg>`;
const TASK_ERR_SVG = `<svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="#fb7185" stroke-width="2.4" stroke-linecap="round"><line x1="18" y1="6" x2="6" y2="18"/><line x1="6" y1="6" x2="18" y2="18"/></svg>`;

function fmtElapsed(ms) {
  const s = Math.max(0, Math.floor(ms / 1000));
  return `${String(Math.floor(s / 60)).padStart(2, '0')}:${String(s % 60).padStart(2, '0')}`;
}

function isTaskBusy(taskId) {
  return Boolean(state.tasks[taskId]?.running);
}

function taskStart(taskId, title, detail = '', pct = null, count = '') {
  const prev = state.tasks[taskId];
  const startedAt = prev?.running ? prev.startedAt : Date.now();
  state.tasks[taskId] = {
    visible: true,
    running: true,
    failed: false,
    title,
    detail,
    pct,
    count,
    startedAt,
    elapsed: fmtElapsed(Date.now() - startedAt),
  };
  patchTaskBarDom(taskId);
}

function taskDone(taskId, title, detail = '', failed = false) {
  const prev = state.tasks[taskId];
  const elapsed = prev ? fmtElapsed(Date.now() - prev.startedAt) : '00:00';
  state.tasks[taskId] = {
    visible: true,
    running: false,
    failed,
    title,
    detail,
    pct: failed ? null : 100,
    count: prev?.count || '',
    startedAt: prev?.startedAt || Date.now(),
    elapsed,
  };
  patchTaskBarDom(taskId);
  setTimeout(() => {
    const cur = state.tasks[taskId];
    if (cur && !cur.running) {
      cur.visible = false;
      const el = document.getElementById(`task-bar-${taskId}`);
      if (el) el.classList.add('hidden');
    }
  }, 3200);
}

function renderTaskBarHtml(taskId) {
  const t = state.tasks[taskId];
  if (!t || !t.visible) {
    return `<div class="hub-strip hidden" id="task-bar-${taskId}"></div>`;
  }
  const icon = t.running ? TASK_SPINNER_SVG : (t.failed ? TASK_ERR_SVG : TASK_OK_SVG);
  const indet = t.running && (t.pct === null || t.pct < 0);
  const pctNum = t.pct === null || t.pct < 0 ? 0 : Math.max(2, Math.min(100, Math.round(t.pct)));
  const barCls = !t.running
    ? (t.failed ? 'bar-fill bar-error' : 'bar-fill bar-done')
    : (indet ? 'bar-fill bar-indeterminate' : 'bar-fill bar-animated');
  const widthStyle = indet ? '' : `width:${t.running ? pctNum : 100}%`;
  const pctLabel = t.running ? (indet ? '' : `${pctNum}%`) : (t.failed ? '' : '100%');

  return `<div class="hub-strip" id="task-bar-${taskId}">
    <div class="hub-row">
      <div class="hub-left">
        <span class="hub-icon">${icon}</span>
        <span class="hub-title">${esc(t.title)}</span>
        <span class="hub-detail muted">${esc(t.detail)}</span>
      </div>
      <div class="hub-right tabular">
        ${pctLabel ? `<span class="hub-pct">${pctLabel}</span>` : ''}
        ${t.count ? `<span class="hub-count muted">${esc(t.count)}</span>` : ''}
        <span class="hub-elapsed muted" id="task-elapsed-${taskId}">${esc(t.elapsed)}</span>
      </div>
    </div>
    <div class="bar-track"><div class="${barCls}" style="${widthStyle}"></div></div>
  </div>`;
}

function patchTaskBarDom(taskId) {
  const el = document.getElementById(`task-bar-${taskId}`);
  if (!el) return;
  const tmp = document.createElement('div');
  tmp.innerHTML = renderTaskBarHtml(taskId);
  el.replaceWith(tmp.firstElementChild);
}

// Live 500ms elapsed ticker for all running tasks
setInterval(() => {
  for (const [id, t] of Object.entries(state.tasks)) {
    if (t.running) {
      t.elapsed = fmtElapsed(Date.now() - t.startedAt);
      const el = document.getElementById(`task-elapsed-${id}`);
      if (el) el.textContent = t.elapsed;
    }
  }
}, 500);

function skeletonTableRows(cols, count = 4) {
  return Array.from({ length: count }, (_, i) => `
    <tr>${Array.from({ length: cols }, (__, j) =>
      `<td><div class="skeleton-row" style="width:${j === 0 ? 68 - (i * 6) : 45}%"></div></td>`
    ).join('')}</tr>`
  ).join('');
}

// ---- Confirmation Modal ----
function confirmModal(title, body, okLabel = 'Confirm', danger = false) {
  return new Promise((resolve) => {
    const modal = document.getElementById('confirm-modal');
    const okBtn = document.getElementById('modal-ok');
    const cancelBtn = document.getElementById('modal-cancel');
    document.getElementById('modal-title').textContent = title;
    document.getElementById('modal-body').textContent = body;
    okBtn.textContent = okLabel;
    okBtn.className = danger ? 'btn-danger' : 'btn-primary';
    modal.classList.remove('hidden');

    const cleanup = (val) => {
      modal.classList.add('hidden');
      okBtn.onclick = null;
      cancelBtn.onclick = null;
      resolve(val);
    };
    okBtn.onclick = () => cleanup(true);
    cancelBtn.onclick = () => cleanup(false);
  });
}

// ---- Navigation ----
function switchTab(tab) {
  state.tab = tab;
  document.querySelectorAll('.nav-item').forEach((btn) => {
    btn.classList.toggle('active', btn.dataset.tab === tab);
  });
  render(true);
  if (tab === 'startup' && state.startup.length === 0) loadStartup();
  if (tab === 'debloat' && !state.debloat) loadDebloat();
  if (tab === 'uninstall' && state.uninstallApps.length === 0) loadUninstall();
  if (tab === 'history') loadHistory();
  if (tab === 'restore') loadRestore();
  if (tab === 'settings') loadSettings();
}

document.querySelectorAll('.nav-item').forEach((btn) => {
  btn.addEventListener('click', () => switchTab(btn.dataset.tab));
});

// ---- Live Vitals Polling (2s, Flicker-Free In-Place Patch on Dashboard) ----
async function pollVitals() {
  try {
    const v = await apiGet('/api/vitals');
    const firstLoad = !state.vitals;
    state.vitals = v;
    state.cpuHistory.push(Number(v.cpuPct) || 0);
    if (state.cpuHistory.length > 24) state.cpuHistory.shift();
    state.ramHistory.push(Number(v.memory?.loadPct) || 0);
    if (state.ramHistory.length > 24) state.ramHistory.shift();

    document.getElementById('sb-version').textContent = v.version || 'v3.1.1';
    document.getElementById('sb-hostname').textContent = v.hostname || 'WINDOWS-PC';
    document.getElementById('pill-health').textContent = v.healthScore ?? 100;
    document.getElementById('sb-health-pct').textContent = `${v.healthScore ?? 100}%`;
    document.getElementById('pill-drives').textContent = (v.drives || []).length;
    document.getElementById('pill-startup').textContent = v.startupActive ?? 0;

    if (state.tab === 'dashboard') {
      if (firstLoad || !document.getElementById('dash-cpu-val')) {
        renderDashboard(false);
      } else {
        patchDashboardLive(v);
      }
    }
  } catch { /* ignore transient poll errors */ }
}

function patchDashboardLive(v) {
  const cpuEl = document.getElementById('dash-cpu-val');
  if (cpuEl) {
    cpuEl.textContent = state.dashChartMode === 'ram'
      ? `${v.memory?.loadPct || 0}%`
      : `${Number(v.cpuPct || 0).toFixed(1)}%`;
  }
  const sparkEl = document.getElementById('dash-cpu-spark');
  if (sparkEl) sparkEl.innerHTML = buildDualSparklineSvg(state.cpuHistory, state.ramHistory, state.dashChartMode);
  const legCpu = document.getElementById('dash-leg-cpu');
  if (legCpu) legCpu.textContent = `${Number(v.cpuPct || 0).toFixed(1)}%`;
  const legRam = document.getElementById('dash-leg-ram');
  if (legRam) legRam.textContent = `${v.memory?.loadPct || 0}%`;
  const ramPct = v.memory?.loadPct || 0;
  const ramBar = document.getElementById('dash-ram-bar');
  if (ramBar) ramBar.style.width = `${ramPct}%`;
  const ramTxt = document.getElementById('dash-ram-pct');
  if (ramTxt) ramTxt.textContent = `${ramPct}%`;
  const ramHdr = document.getElementById('dash-ram-hdr');
  if (ramHdr) ramHdr.textContent = `RAM: ${fmtBytes(v.memory?.usedBytes)} / ${fmtBytes(v.memory?.totalBytes)}`;
  const upEl = document.getElementById('dash-uptime');
  if (upEl) upEl.textContent = fmtUptime(v.system?.uptimeSecs || 0);
  const scoreEl = document.getElementById('dash-score-num');
  if (scoreEl) scoreEl.textContent = v.healthScore ?? 100;
  const ringEl = document.getElementById('dash-health-ring');
  if (ringEl) ringEl.innerHTML = buildHealthRingSvg(v.healthScore ?? 100);
  const reclEl = document.getElementById('dash-reclaim-val');
  if (reclEl) reclEl.textContent = fmtMB(v.reclaimableMB || 0);
}

// ---- Data Loaders (No auto-scan on startup — user clicks Scan when ready) ----
async function initMetadataOnly() {
  try {
    const [tax, safe, hist] = await Promise.all([
      apiGet('/api/taxonomy'),
      apiGet('/api/safe-targets'),
      apiGet('/api/history'),
    ]);
    state.groups = tax.groups || [];
    state.selectedTargets = new Set(safe.ids || []);
    state.history = hist.entries || [];
    if (state.tab === 'dashboard' || state.tab === 'cleaner') render(false);
  } catch { /* ignore */ }
}

async function rescanStorage(fresh = true) {
  taskStart('cleaner', `Scanning drive ${state.selectedDrive}`, 'Measuring cleanable caches across all targets...', null);
  if (state.tab === 'cleaner') render(false);
  try {
    const data = await apiGet(`/api/status?drive=${encodeURIComponent(state.selectedDrive)}&fresh=${fresh}`);
    state.scanResults.clear();
    for (const c of (data.categories || [])) {
      state.scanResults.set(c.id, c);
      if (!c.installed) state.selectedTargets.delete(c.id);
    }
    taskDone('cleaner', 'Storage scan complete', `${(data.categories || []).length} targets checked`);
    pollVitals();
    if (state.tab === 'cleaner') render(false);
  } catch (e) {
    taskDone('cleaner', 'Scan failed', String(e), true);
  }
}

async function runCleanStream(ids, dryRun) {
  taskStart('cleaner', dryRun ? 'Previewing cleanup' : 'Cleaning storage', `${ids.length} target(s)`, 5, `0 / ${ids.length}`);
  state.cleanLogs.push(`--- ${dryRun ? 'PREVIEW' : 'LIVE'} cleanup (${ids.length} targets on ${state.selectedDrive}) ---`);
  if (state.tab === 'cleaner') render(false);
  try {
    const res = await fetch('/api/clean/stream', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ categories: ids, dryRun, drive: state.selectedDrive }),
    });
    const reader = res.body.getReader();
    const dec = new TextDecoder();
    let buf = '';
    while (true) {
      const { value, done } = await reader.read();
      if (done) break;
      buf += dec.decode(value, { stream: true });
      const lines = buf.split('\n');
      buf = lines.pop() || '';
      for (const line of lines) {
        if (!line.trim()) continue;
        const ev = JSON.parse(line);
        if (ev.type === 'progress') {
          taskStart('cleaner', ev.label, ev.detail, (ev.step / Math.max(1, ev.total)) * 100, `${ev.step} / ${ev.total}`);
        } else if (ev.type === 'item') {
          state.cleanLogs.push(`[${ev.status.toUpperCase()}] ${ev.label}: ${ev.message}`);
        } else if (ev.type === 'done') {
          const msg = `${dryRun ? 'Preview' : 'Cleanup'} finished: ${fmtMB(ev.freedMB)} (${ev.processed} targets)`;
          state.cleanLogs.push(msg);
          taskDone('cleaner', dryRun ? 'Preview complete' : 'Cleanup complete', msg);
          showToast(msg, 'emerald');
        }
      }
      if (state.tab === 'cleaner') {
        const box = document.getElementById('cln-console');
        if (box) { box.textContent = state.cleanLogs.join('\n'); box.scrollTop = box.scrollHeight; }
      }
    }
    const hist = await apiGet('/api/history');
    state.history = hist.entries || [];
    pollVitals();
  } catch (e) {
    taskDone('cleaner', 'Cleanup error', String(e), true);
    showToast('Cleanup error', 'rose');
  }
}

async function loadStartup() {
  const data = await apiGet('/api/startup');
  state.startup = data.items || [];
  render(false);
}

async function loadDebloat() {
  state.debloat = await apiGet('/api/debloat/catalogue');
  render(false);
}

async function runDebloatStream(features, apps, dryRun, undo = false) {
  state.debloatLog = [];
  const total = features.length + apps.length;
  taskStart('debloat', undo ? 'Reverting tweaks' : (dryRun ? 'Previewing debloat' : 'Applying debloat'), '', 5, `0 / ${total}`);
  if (state.tab === 'debloat') render(false);
  try {
    const res = await fetch('/api/debloat/apply', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ features, apps, dryRun, undo }),
    });
    const reader = res.body.getReader();
    const dec = new TextDecoder();
    let buf = '';
    while (true) {
      const { value, done } = await reader.read();
      if (done) break;
      buf += dec.decode(value, { stream: true });
      const lines = buf.split('\n');
      buf = lines.pop() || '';
      for (const line of lines) {
        if (!line.trim()) continue;
        const ev = JSON.parse(line);
        if (ev.type === 'progress') {
          taskStart('debloat', ev.label, ev.detail || '', (ev.step / Math.max(1, ev.total)) * 100, `${ev.step} / ${ev.total}`);
        } else if (ev.type === 'item') {
          state.debloatLog.push(ev);
        } else if (ev.type === 'done') {
          const summary = `${ev.applied} applied, ${ev.skipped} skipped, ${ev.failed} failed`;
          taskDone('debloat', `Debloat (${ev.mode}) complete`, summary, ev.failed > 0);
          showToast(`Debloat finished: ${summary}`, ev.failed > 0 ? 'amber' : 'emerald');
        }
      }
      if (state.tab === 'debloat') render(false);
    }
  } catch (e) {
    taskDone('debloat', 'Debloat error', String(e), true);
    showToast('Debloat error', 'rose');
  }
}

async function loadUninstall() {
  taskStart('uninstall', 'Reading installed programs', 'Scanning HKLM, WOW6432Node & HKCU registry keys...', null);
  if (state.tab === 'uninstall') render(false);
  const data = await apiGet('/api/uninstall');
  state.uninstallApps = data.apps || [];
  taskDone('uninstall', 'Installed programs loaded', `${state.uninstallApps.length} programs found`);
  render(false);
}

async function loadHistory() {
  const data = await apiGet('/api/history');
  state.history = data.entries || [];
  render(false);
}

async function loadRestore() {
  const data = await apiGet('/api/restore');
  state.restorePoints = data.points || [];
  render(false);
}

async function loadSettings() {
  const data = await apiGet('/api/settings');
  state.settings = data.settings;
  state.scheduled = data.scheduled;
  render(false);
}

// ---- Render Router ----
function render(animate = false) {
  const root = document.getElementById('view-root');
  if (animate) {
    root.classList.remove('view-enter');
    void root.offsetWidth;
    root.classList.add('view-enter');
    root.scrollTop = 0;
  }
  switch (state.tab) {
    case 'dashboard': renderDashboard(); break;
    case 'cleaner': renderCleaner(); break;
    case 'largefiles': renderLargeFiles(); break;
    case 'duplicates': renderDuplicates(); break;
    case 'startup': renderStartup(); break;
    case 'debloat': renderDebloat(); break;
    case 'uninstall': renderUninstall(); break;
    case 'history': renderHistory(); break;
    case 'restore': renderRestore(); break;
    case 'settings': renderSettings(); break;
  }
}

function buildHealthRingSvg(score) {
  const r = 22, c = 2 * Math.PI * r;
  const pct = Math.max(0, Math.min(100, Number(score) || 0));
  const offset = c * (1 - pct / 100);
  const stroke = pct >= 80 ? '#34d399' : (pct >= 55 ? '#fbbf24' : '#fb7185');
  return `<svg width="54" height="54" viewBox="0 0 54 54">
    <circle cx="27" cy="27" r="${r}" fill="none" stroke="rgba(255,255,255,0.08)" stroke-width="4.5"/>
    <circle cx="27" cy="27" r="${r}" fill="none" stroke="${stroke}" stroke-width="4.5"
      stroke-dasharray="${c.toFixed(1)}" stroke-dashoffset="${offset.toFixed(1)}"
      stroke-linecap="round" transform="rotate(-90 27 27)"/>
  </svg>`;
}

function buildDualSparklineSvg(cpuPts, ramPts, mode) {
  const w = 260, h = 44;
  const toPath = (pts, maxVal) => {
    const coords = pts.map((v, i) => {
      const x = (i / Math.max(1, pts.length - 1)) * (w - 8) + 4;
      const y = h - 6 - ((Math.min(maxVal, v) / maxVal) * (h - 14));
      return [x.toFixed(1), y.toFixed(1)];
    });
    return {
      d: coords.map((c, i) => `${i === 0 ? 'M' : 'L'}${c[0]},${c[1]}`).join(' '),
      last: coords[coords.length - 1],
    };
  };
  const showCpu = mode === 'both' || mode === 'cpu';
  const showRam = mode === 'both' || mode === 'ram';
  const cpuMax = mode === 'both' ? 100 : Math.max(20, ...cpuPts);
  const cpu = toPath(cpuPts, cpuMax);
  const ram = toPath(ramPts, 100);

  return `<svg width="100%" height="${h}" viewBox="0 0 ${w} ${h}" preserveAspectRatio="none">
    ${showRam ? `<path d="${ram.d}" fill="none" stroke="rgba(212,212,216,0.45)" stroke-width="1.4" stroke-dasharray="3 3" stroke-linecap="round"/>` : ''}
    ${showCpu ? `<path d="${cpu.d}" fill="none" stroke="#38BDF8" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"/>
      <circle cx="${cpu.last[0]}" cy="${cpu.last[1]}" r="2.8" fill="#38BDF8"/>` : `<circle cx="${ram.last[0]}" cy="${ram.last[1]}" r="2.8" fill="#d4d4d8"/>`}
  </svg>`;
}

function buildStorageDonutSvg(usedPct, reclaimPct) {
  const r = 42, c = 2 * Math.PI * r;
  const u = Math.max(0, Math.min(100, usedPct));
  const rec = Math.max(0, Math.min(u, reclaimPct));
  const coreUsed = Math.max(0, u - rec);
  const coreLen = (coreUsed / 100) * c;
  const recLen = (rec / 100) * c;
  return `<svg width="104" height="104" viewBox="0 0 104 104">
    <circle cx="52" cy="52" r="${r}" fill="none" stroke="rgba(255,255,255,0.08)" stroke-width="9"/>
    <circle cx="52" cy="52" r="${r}" fill="none" stroke="rgba(255,255,255,0.28)" stroke-width="9"
      stroke-dasharray="${coreLen.toFixed(1)} ${(c - coreLen).toFixed(1)}" transform="rotate(-90 52 52)"/>
    ${recLen > 0.5 ? `<circle cx="52" cy="52" r="${r}" fill="none" stroke="#38BDF8" stroke-width="9"
      stroke-dasharray="${recLen.toFixed(1)} ${(c - recLen).toFixed(1)}"
      stroke-dashoffset="${(-coreLen).toFixed(1)}" transform="rotate(-90 52 52)"/>` : ''}
  </svg>`;
}

function fmtRelativeTime(iso) {
  const diffSec = Math.max(0, Math.floor((Date.now() - new Date(iso).getTime()) / 1000));
  if (diffSec < 60) return 'Just now';
  if (diffSec < 3600) return `${Math.floor(diffSec / 60)}m ago`;
  if (diffSec < 86400) return `${Math.floor(diffSec / 3600)}h ago`;
  return `${Math.floor(diffSec / 86400)}d ago`;
}

function factorTargetTab(label) {
  const l = String(label || '').toLowerCase();
  if (l.includes('startup')) return 'startup';
  if (l.includes('cache') || l.includes('space')) return 'cleaner';
  if (l.includes('memory')) return 'flush_ram';
  return 'dashboard';
}

// =========================================================================
// 1. DASHBOARD (12-Column OmniPC Bento Grid)
// =========================================================================
function renderDashboard() {
  const root = document.getElementById('view-root');
  const v = state.vitals;
  if (!v) {
    root.innerHTML = `<div class="page-head"><div><h1 class="page-title">Dashboard</h1><p class="page-sub">Loading live system telemetry...</p></div></div>`;
    return;
  }

  const score = v.healthScore ?? 100;
  const badgeCls = score >= 80 ? 'badge-emerald' : (score >= 55 ? 'badge-amber' : 'badge-rose');
  const badgeTxt = score >= 80 ? '↑ Optimal' : (score >= 55 ? '• Fair' : '↓ Action Needed');
  const factors = v.healthFactors || [];
  const primaryDrive = (v.drives || [])[0];
  const storagePct = primaryDrive ? Math.round(primaryDrive.usedPct) : 0;
  const freePct = primaryDrive ? Math.round(primaryDrive.freePct) : 0;
  const reclaimDrivePct = primaryDrive && primaryDrive.totalBytes > 0
    ? Math.min(storagePct, ((v.reclaimableMB || 0) * 1024 * 1024 / primaryDrive.totalBytes) * 100)
    : 0;
  const cachePct = Math.min(100, Math.round(((v.reclaimableMB || 0) / 4096) * 100));
  const disk0 = (v.disks || [])[0];
  const pwr = v.power || {};
  const pwrHero = !pwr.hasBattery ? 'AC' : `${pwr.batteryPct}%`;
  const pwrSub = !pwr.hasBattery
    ? 'Plugged in • Desktop Power'
    : (pwr.onAc ? (pwr.charging ? 'Plugged in • Charging' : 'Plugged in • Full') : 'On Battery');
  const osLabel = (v.system?.osBuild >= 22000 ? 'Windows 11' : 'Windows 10') + ` (${v.system?.osBuild || ''})`;
  const recentRuns = (state.history || []).slice(0, 4);

  root.innerHTML = `
    <div class="page-head">
      <div>
        <h1 class="page-title">Dashboard</h1>
        <p class="page-sub">Live System Health, Processor, Memory &amp; Storage Diagnostics</p>
      </div>
      <div class="head-actions">
        <button class="btn-secondary" id="dash-refresh" ${isTaskBusy('cleaner') ? 'disabled' : ''}>Refresh</button>
      </div>
    </div>
    ${renderTaskBarHtml('update')}
    ${renderTaskBarHtml('cleaner')}

    <div class="bento">
      <!-- Row 1: 3 Cards (4 + 4 + 4 = 12 cols) -->
      <div class="card span-4">
        <div class="card-label">Health Score</div>
        <div class="health-hero-row">
          <div id="dash-health-ring">${buildHealthRingSvg(score)}</div>
          <div>
            <div style="display:flex;align-items:baseline;gap:8px;">
              <span class="hero-num tabular" id="dash-score-num">${score}</span>
              <span class="badge ${badgeCls}">${badgeTxt}</span>
            </div>
          </div>
        </div>
        <div class="muted" style="font-size:12px;">
          ${factors.length === 0
            ? 'Your PC looks healthy — no cleanup needed right now.'
            : (v.reclaimableMB > 200
              ? `You can safely free ${fmtMB(v.reclaimableMB)} of temporary files with Quick Clean.`
              : `${factors.length} item(s) lowering your score — click a chip to fix.`)}
        </div>
        ${factors.length > 0 ? `<div class="factor-chips">
          ${factors.slice(0, 3).map((f) => `<button class="factor-chip" data-fix="${factorTargetTab(f.label)}" title="${esc(f.detail)}"><span>${esc(f.label)}</span><span style="color:var(--rose);" class="tabular">-${f.impact}</span></button>`).join('')}
        </div>` : ''}
        <div class="card-foot">
          <button class="btn-link" id="dash-see-report">See Report →</button>
          <button class="btn-primary" id="dash-quick-clean">Quick Clean</button>
        </div>
      </div>

      <div class="card span-4">
        <div class="card-header" style="margin-bottom:4px;">
          <span class="card-label">CPU &amp; Memory Live</span>
          <div class="filter-pills">
            ${[['both', 'Both'], ['cpu', 'CPU'], ['ram', 'RAM']].map(([m, lbl]) =>
              `<button class="pill-btn ${state.dashChartMode === m ? 'active' : ''}" data-cmode="${m}" style="padding:2px 8px;font-size:10.5px;">${lbl}</button>`
            ).join('')}
          </div>
        </div>
        <div class="metric-num tabular" id="dash-cpu-val" style="margin-bottom:2px;">${state.dashChartMode === 'ram' ? `${v.memory?.loadPct || 0}%` : `${Number(v.cpuPct || 0).toFixed(1)}%`}</div>
        <div class="chart-legend tabular">
          <span><span class="legend-dot" style="background:#38BDF8;"></span>CPU <strong id="dash-leg-cpu">${Number(v.cpuPct || 0).toFixed(1)}%</strong></span>
          <span><span class="legend-dot" style="background:rgba(212,212,216,0.55);"></span>RAM <strong id="dash-leg-ram">${v.memory?.loadPct || 0}%</strong></span>
        </div>
        <div id="dash-cpu-spark">${buildDualSparklineSvg(state.cpuHistory, state.ramHistory, state.dashChartMode)}</div>
        <div class="card-foot" style="padding-top:8px;">
          <span class="muted" style="font-size:11.5px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">${esc(v.system?.cpuModel || 'CPU')}</span>
          <span class="tabular" style="font-size:11.5px;font-weight:500;">${v.system?.logicalCores || 0} Threads</span>
        </div>
      </div>

      <div class="card span-4">
        <div class="card-header" style="margin-bottom:4px;">
          <span class="card-label">Power</span>
          <span class="badge badge-neutral">${pwr.onAc ? 'AC' : 'Battery'}</span>
        </div>
        <div class="metric-num tabular" style="margin-bottom:4px;">${pwrHero}</div>
        <div class="muted" style="font-size:12px;margin-bottom:14px;">${pwrSub}</div>
        <div class="card-foot" style="display:block;padding-top:8px;border-top:1px solid var(--divider);">
          <div class="kv-row"><span class="muted">OS</span><span class="tabular" style="font-weight:500;">${esc(osLabel)}</span></div>
          <div class="kv-row"><span class="muted">Uptime</span><span class="tabular" id="dash-uptime" style="font-weight:500;">${fmtUptime(v.system?.uptimeSecs || 0)}</span></div>
        </div>
      </div>

      <!-- Row 2: Storage & Resource Breakdown (7 cols) + Physical Storage (5 cols) -->
      <div class="card span-7">
        <div class="card-header">
          <span class="card-title">Storage &amp; Resource Breakdown</span>
          <span class="muted tabular" id="dash-ram-hdr" style="font-size:11.5px;">RAM: ${fmtBytes(v.memory?.usedBytes)} / ${fmtBytes(v.memory?.totalBytes)}</span>
        </div>
        <div class="donut-layout">
          <div class="donut-wrap">
            ${buildStorageDonutSvg(storagePct, reclaimDrivePct)}
            <div class="donut-center">
              <div class="donut-pct tabular">${freePct}%</div>
              <div class="donut-sub">Free</div>
            </div>
          </div>
          <div style="flex:1;min-width:0;">
            <div class="util-row">
              <span class="muted">Memory</span>
              <div class="bar-track"><div class="bar-fill" id="dash-ram-bar" style="width:${v.memory?.loadPct || 0}%"></div></div>
              <span class="util-pct tabular" id="dash-ram-pct">${v.memory?.loadPct || 0}%</span>
            </div>
            <div class="util-row">
              <span class="muted">Storage</span>
              <div class="bar-track"><div class="bar-fill" style="width:${storagePct}%"></div></div>
              <span class="util-pct tabular">${storagePct}%</span>
            </div>
            <div class="util-row">
              <span class="muted">Caches</span>
              <div class="bar-track"><div class="bar-fill" style="width:${cachePct}%"></div></div>
              <span class="util-pct tabular">${cachePct}%</span>
            </div>
            <div class="chart-legend tabular" style="margin-top:10px;margin-bottom:0;">
              <span><span class="legend-dot" style="background:rgba(255,255,255,0.28);height:6px;width:6px;border-radius:99px;"></span>Used ${primaryDrive ? fmtBytes(primaryDrive.usedBytes) : '—'}</span>
              <span><span class="legend-dot" style="background:#38BDF8;height:6px;width:6px;border-radius:99px;"></span>Reclaimable ${fmtMB(v.reclaimableMB || 0)}</span>
            </div>
          </div>
        </div>
      </div>

      <div class="card span-5">
        <div class="card-header" style="margin-bottom:8px;">
          <span class="card-title" style="overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">${esc(disk0 ? disk0.model : 'Physical Storage')}</span>
          <span class="badge ${disk0?.healthStatus === 'Healthy' ? 'badge-emerald' : 'badge-neutral'} tabular">${disk0?.tempC ? `${disk0.tempC}°C` : (disk0?.healthStatus || 'Healthy')}</span>
        </div>
        ${disk0 ? `<div class="filter-pills" style="margin-bottom:10px;">
          <span class="badge badge-neutral">${esc((disk0.busType ? disk0.busType + ' ' : '') + disk0.mediaType)}</span>
          ${disk0.sizeGb ? `<span class="badge badge-neutral tabular">${disk0.sizeGb} GB</span>` : ''}
          ${disk0.wearPct != null ? `<span class="badge badge-neutral tabular">Wear ${disk0.wearPct}%</span>` : ''}
        </div>` : ''}
        <div style="display:grid;grid-template-columns:1fr 1fr;gap:10px;margin-top:auto;">
          <div class="nested-card interactive" data-goto="cleaner">
            <div class="muted" style="font-size:11px;margin-bottom:4px;">↓ Reclaimable</div>
            <div class="tabular" id="dash-reclaim-val" style="font-size:16px;font-weight:500;">${fmtMB(v.reclaimableMB || 0)}</div>
          </div>
          <div class="nested-card interactive" data-goto="startup">
            <div class="muted" style="font-size:11px;margin-bottom:4px;">↑ Startup Apps</div>
            <div class="tabular" style="font-size:16px;font-weight:500;">${v.startupActive ?? 0} Active</div>
          </div>
        </div>
      </div>

      <!-- Row 3: Mounted Volumes (7 cols) + Quick Actions (5 cols) -->
      <div class="card span-7">
        <div class="card-header">
          <span class="card-title">Mounted Volumes</span>
          <button class="btn-link muted" id="dash-manage-vol">Manage →</button>
        </div>
        <div class="vol-grid">
          ${(v.drives || []).slice(0, 4).map((d) => `
            <div class="nested-card interactive" data-drive="${esc(d.letter)}">
              <div class="kv-row" style="margin-top:0;margin-bottom:8px;">
                <span style="font-weight:600;">${esc(d.letter)}\\ ${esc(d.label)}</span>
                <span class="muted tabular" style="font-size:11px;">${Math.round(d.usedPct)}% · NTFS</span>
              </div>
              <div class="bar-track" style="margin-bottom:8px;"><div class="bar-fill" style="width:${Math.round(d.usedPct)}%"></div></div>
              <div class="kv-row" style="font-size:11px;">
                <span class="muted tabular">${fmtBytes(d.usedBytes)} used</span>
                <span class="secondary tabular">${fmtBytes(d.freeBytes)} free</span>
              </div>
            </div>
          `).join('')}
        </div>
      </div>

      <div class="card span-5">
        <div class="card-header"><span class="card-title">Quick Actions</span></div>
        <div class="qa-grid">
          <button class="qa-tile" data-goto="cleaner" title="Remove safe temporary files and browser caches">
            <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7"><path d="M21 16V8a2 2 0 0 0-1-1.73l-7-4a2 2 0 0 0-2 0l-7 4A2 2 0 0 0 3 8v8a2 2 0 0 0 1 1.73l7 4a2 2 0 0 0 2 0l7-4A2 2 0 0 0 21 16z"/></svg>
            <span>Cleaner</span>
            <span class="qa-sub">Free disk space</span>
          </button>
          <button class="qa-tile" data-goto="largefiles" title="Find the biggest files taking up space on your drive">
            <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7"><path d="M22 19a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h5l2 3h9a2 2 0 0 1 2 2z"/></svg>
            <span>Large Files</span>
            <span class="qa-sub">Find big files</span>
          </button>
          <button class="qa-tile" data-goto="duplicates" title="Find and remove exact duplicate copies using SHA-256">
            <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7"><rect x="9" y="9" width="13" height="13" rx="2"/><path d="M5 15H4a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h9a2 2 0 0 1 2 2v1"/></svg>
            <span>Duplicates</span>
            <span class="qa-sub">Remove copies</span>
          </button>
          <button class="qa-tile" data-goto="startup" title="Disable apps that slow down Windows boot">
            <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7"><path d="M18.36 6.64a9 9 0 1 1-12.73 0"/><line x1="12" y1="2" x2="12" y2="12"/></svg>
            <span>Startup</span>
            <span class="qa-sub">Faster boot</span>
          </button>
          <button class="qa-tile" data-goto="debloat" title="Disable Windows ads, telemetry, and unwanted pre-installed apps">
            <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7"><path d="M12 2L15 8.5L22 9.5L17 14L18.5 21L12 17.5L5.5 21L7 14L2 9.5L9 8.5Z"/></svg>
            <span>Debloat</span>
            <span class="qa-sub">Stop ads &amp; bloat</span>
          </button>
          <button class="qa-tile" id="qa-flush-ram" title="Trim idle memory working sets without closing any apps">
            <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7"><polygon points="13 2 3 14 12 14 11 22 21 10 12 10 13 2"/></svg>
            <span>Flush RAM</span>
            <span class="qa-sub">Free memory</span>
          </button>
        </div>
      </div>

      <!-- Row 4: Recent Activity Feed (12 cols) -->
      <div class="card span-12">
        <div class="card-header">
          <span class="card-title">Recent Activity</span>
          <button class="btn-link muted" id="dash-view-history">View All →</button>
        </div>
        ${recentRuns.length === 0 ? `<div class="muted" style="font-size:12px;">No cleanup, debloat, or restore runs recorded yet. Try Quick Clean to run a safe preview.</div>` : `
        <div class="list-stack">
          ${recentRuns.map((e) => `
            <div class="activity-row">
              <div class="activity-left">
                <span class="badge badge-neutral">${esc(e.type.toUpperCase())}</span>
                <span class="badge ${e.dryRun ? 'badge-neutral' : 'badge-emerald'}">${e.dryRun ? 'PREVIEW' : 'LIVE'}</span>
                <span style="overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">${esc(e.summary)}</span>
              </div>
              <div class="activity-right tabular">
                ${e.freedMB > 0.05 ? `<span style="color:var(--accent);font-weight:500;">${fmtMB(e.freedMB)}</span>` : ''}
                <span class="muted" style="font-size:11.5px;">${fmtRelativeTime(e.timestamp)}</span>
              </div>
            </div>
          `).join('')}
        </div>`}
      </div>
    </div>
  `;

  document.getElementById('dash-refresh').onclick = async () => {
    await rescanStorage(true);
    await apiGet('/api/disks?refresh=true');
    await pollVitals();
    renderDashboard();
    showToast('System telemetry refreshed', 'accent');
  };
  document.getElementById('dash-see-report').onclick = () => switchTab('history');
  document.getElementById('dash-view-history').onclick = () => switchTab('history');
  document.getElementById('dash-manage-vol').onclick = () => switchTab('cleaner');
  root.querySelectorAll('[data-cmode]').forEach((b) => {
    b.onclick = () => { state.dashChartMode = b.dataset.cmode; renderDashboard(); };
  });
  root.querySelectorAll('[data-fix]').forEach((b) => {
    b.onclick = async () => {
      if (b.dataset.fix === 'flush_ram') {
        const res = await apiPost('/api/ram/flush');
        showToast(`Trimmed ${res.trimmed} processes · ~${fmtMB(res.reclaimedMB)} freed`, 'emerald');
        pollVitals();
      } else {
        switchTab(b.dataset.fix);
      }
    };
  });
  document.getElementById('dash-quick-clean').onclick = () => {
    state.dryRun = true;
    switchTab('cleaner');
    const ids = [...state.selectedTargets];
    if (ids.length > 0) runCleanStream(ids, true);
  };
  document.getElementById('qa-flush-ram').onclick = async () => {
    const res = await apiPost('/api/ram/flush');
    showToast(`Trimmed ${res.trimmed} processes · ~${fmtMB(res.reclaimedMB)} freed`, 'emerald');
    pollVitals();
  };
  root.querySelectorAll('[data-goto]').forEach((b) => {
    b.onclick = () => switchTab(b.dataset.goto);
  });
  root.querySelectorAll('[data-drive]').forEach((el) => {
    el.onclick = () => {
      state.selectedDrive = el.dataset.drive;
      switchTab('cleaner');
      rescanStorage(true);
    };
  });
}

// =========================================================================
// 2. STORAGE CLEANER
// =========================================================================
function buildCleanerRowsHtml() {
  const q = state.cleanerSearch.trim().toLowerCase();
  const rows = [];
  for (const g of state.groups) {
    if (state.cleanerGroup !== 'all' && g.id !== state.cleanerGroup) continue;
    for (const t of g.targets) {
      if (q && !t.name.toLowerCase().includes(q) && !t.desc.toLowerCase().includes(q)) continue;
      const scan = state.scanResults.get(t.id);
      const inst = scan ? scan.installed : true;
      const sz = scan ? scan.sizeMB : 0;
      const chk = inst && state.selectedTargets.has(t.id);
      const badge = !scan
        ? (isTaskBusy('cleaner') ? `<span class="badge badge-neutral">Scanning...</span>` : `<span class="muted" style="font-size:11.5px;">Not scanned</span>`)
        : !inst ? `<span class="badge badge-neutral">Not Detected</span>`
        : sz > 1024 ? `<span class="badge badge-amber tabular">${fmtMB(sz)}</span>`
        : sz > 0.05 ? `<span class="tabular" style="color:var(--accent);font-weight:500;">${fmtMB(sz)}</span>`
        : `<span class="badge badge-emerald">Clean</span>`;
      const tierBadge = t.tier === 'A'
        ? '<span class="badge badge-emerald" title="Safe to delete immediately (temp files &amp; crash dumps)">Safe</span>'
        : t.tier === 'C'
          ? '<span class="badge badge-amber" title="Review before cleaning — may need to re-download cached data">Review</span>'
          : '<span class="badge badge-neutral" title="Rebuildable cache — apps recreate this automatically if needed">Cache</span>';
      const techInfo = state.showTechPaths && scan
        ? `<div class="tech-path">id: ${esc(t.id)} · kind: ${esc(t.kind)}${scan.paths?.length ? ' · ' + esc(scan.paths.slice(0, 2).join('; ')) + (scan.paths.length > 2 ? ` (+${scan.paths.length - 2} more)` : '') : ''}</div>`
        : '';
      rows.push(`<tr>
        <td><input type="checkbox" data-tid="${esc(t.id)}" ${chk ? 'checked' : ''} ${!inst ? 'disabled' : ''}/></td>
        <td>
          <div class="list-row-title">${esc(t.name)} ${tierBadge} ${t.requires_admin ? '<span class="badge badge-amber" title="Run OmniClean as Administrator to clean system-wide files">Admin</span>' : ''}</div>
          <div class="list-row-sub">${esc(t.desc)}</div>
          ${techInfo}
        </td>
        <td class="muted">${esc(g.name)}</td>
        <td style="text-align:right;">${badge}</td>
      </tr>`);
    }
  }
  return rows.length > 0
    ? rows.join('')
    : `<tr><td colspan="4" class="muted" style="text-align:center;padding:24px;">No targets match this filter.</td></tr>`;
}

function getSelectedCleanerInfo() {
  let selMB = 0;
  const selIds = [];
  for (const g of state.groups) {
    for (const t of g.targets) {
      const scan = state.scanResults.get(t.id);
      const installed = scan ? scan.installed : true;
      if (installed && state.selectedTargets.has(t.id)) {
        selIds.push(t.id);
        if (scan) selMB += scan.sizeMB || 0;
      }
    }
  }
  return { selIds, selMB };
}

function wireCleanerCheckboxes() {
  document.querySelectorAll('[data-tid]').forEach((cb) => {
    cb.onchange = () => {
      if (cb.checked) state.selectedTargets.add(cb.dataset.tid);
      else state.selectedTargets.delete(cb.dataset.tid);
      const { selIds, selMB } = getSelectedCleanerInfo();
      const btn = document.getElementById('cln-run');
      if (btn) {
        btn.disabled = isTaskBusy('cleaner') || selIds.length === 0;
        btn.textContent = state.dryRun ? `Preview (${fmtMB(selMB)})` : `Clean Selected (${fmtMB(selMB)})`;
      }
    };
  });
}

function renderCleaner() {
  const root = document.getElementById('view-root');
  const drives = state.vitals?.drives || [];
  const activeDrive = drives.find((d) => d.letter === state.selectedDrive) || drives[0];
  const { selIds, selMB } = getSelectedCleanerInfo();

  root.innerHTML = `
    <div class="page-head">
      <div>
        <h1 class="page-title">Storage Cleaner</h1>
        <p class="page-sub">Inspect drives and safely purge temporary caches</p>
      </div>
      <div class="head-actions">
        <select class="select" id="cln-drive">
          ${drives.map((d) => `<option value="${esc(d.letter)}" ${d.letter === state.selectedDrive ? 'selected' : ''}>${esc(d.letter)} (${fmtBytes(d.totalBytes)})</option>`).join('')}
        </select>
        <button class="btn-secondary" id="cln-rescan" ${isTaskBusy('cleaner') ? 'disabled' : ''}>${state.scanResults.size === 0 ? 'Scan Drive' : 'Rescan'}</button>
        <button class="btn-primary" id="cln-run" ${isTaskBusy('cleaner') || selIds.length === 0 ? 'disabled' : ''}>
          ${state.dryRun ? `Preview (${fmtMB(selMB)})` : `Clean Selected (${fmtMB(selMB)})`}
        </button>
      </div>
    </div>
    ${renderTaskBarHtml('cleaner')}

    <div class="bento">
      <div class="card span-4">
        <div class="card-label">Local Disk Capacity</div>
        <div class="hero-num tabular" style="margin:8px 0 4px;">${activeDrive ? activeDrive.freePct.toFixed(1) : '0.0'}% <span style="font-size:15px;color:var(--text-muted);">Free</span></div>
        <div class="muted tabular" style="font-size:12px;margin-bottom:10px;">${activeDrive ? `${fmtBytes(activeDrive.freeBytes)} free / ${fmtBytes(activeDrive.totalBytes)} total` : ''}</div>
        <div class="bar-track" style="margin-bottom:12px;"><div class="bar-fill" style="width:${activeDrive ? Math.round(activeDrive.usedPct) : 0}%"></div></div>
        ${activeDrive ? `<div class="stat-3up" style="margin-bottom:4px;">
          <div class="nested-card" style="padding:9px 10px;"><div class="muted" style="font-size:10.5px;">Free</div><div class="tabular" style="font-weight:600;color:var(--emerald);">${fmtBytes(activeDrive.freeBytes)}</div></div>
          <div class="nested-card" style="padding:9px 10px;"><div class="muted" style="font-size:10.5px;">Used</div><div class="tabular" style="font-weight:600;color:var(--accent);">${fmtBytes(activeDrive.usedBytes)}</div></div>
          <div class="nested-card" style="padding:9px 10px;"><div class="muted" style="font-size:10.5px;">Total</div><div class="tabular" style="font-weight:600;">${fmtBytes(activeDrive.totalBytes)}</div></div>
        </div>` : ''}
        <div class="divider"></div>
        <div class="card-header" style="margin-bottom:8px;">
          <span class="card-title">Activity Console</span>
          <div class="head-actions">
            <button class="btn-link muted" id="cln-clear-log">Clear</button>
          </div>
        </div>
        <div class="console-box mono" id="cln-console">${esc(state.cleanLogs.join('\n'))}</div>
      </div>

      <div class="card span-8">
        <div class="card-header">
          <div>
            <div class="card-title">Temporary Files &amp; Caches</div>
            <div class="muted" style="font-size:11.5px;">Personal documents and browser passwords are never touched</div>
          </div>
          <div class="head-actions">
            <button class="btn-secondary" id="cln-safe" title="Selects only safe temporary files and rebuildable caches">Safe Preset</button>
            <button class="btn-secondary" id="cln-all">All</button>
            <button class="btn-secondary" id="cln-none">Clear</button>
            <label class="checkbox-label" title="Show resolved Windows folder paths and target IDs"><input type="checkbox" id="cln-tech" ${state.showTechPaths ? 'checked' : ''}/> Show Paths</label>
            <label class="checkbox-label" title="When checked, nothing is deleted — you only see what would be cleaned"><input type="checkbox" id="cln-dry" ${state.dryRun ? 'checked' : ''}/> Preview</label>
          </div>
        </div>

        <div style="display:flex;justify-content:space-between;align-items:center;gap:10px;margin:6px 0 10px;flex-wrap:wrap;">
          <div class="filter-pills">
            <button class="pill-btn ${state.cleanerGroup === 'all' ? 'active' : ''}" data-cgrp="all">All</button>
            ${state.groups.map((g) => `<button class="pill-btn ${state.cleanerGroup === g.id ? 'active' : ''}" data-cgrp="${esc(g.id)}">${esc(g.name.split(' ')[0])}</button>`).join('')}
          </div>
          <input class="input" id="cln-search" placeholder="Filter targets..." value="${esc(state.cleanerSearch)}" style="width:170px;"/>
        </div>

        <div class="table-wrap">
          <div class="table-scroll">
            <table class="data-table">
              <thead><tr><th style="width:36px;"></th><th>Target</th><th>Group</th><th style="text-align:right;">Size</th></tr></thead>
              <tbody id="cln-tbody">${buildCleanerRowsHtml()}</tbody>
            </table>
          </div>
        </div>
      </div>
    </div>
  `;

  document.getElementById('cln-drive').onchange = (e) => {
    state.selectedDrive = e.target.value;
    rescanStorage(true);
  };
  document.getElementById('cln-rescan').onclick = () => rescanStorage(true);
  document.getElementById('cln-dry').onchange = (e) => { state.dryRun = e.target.checked; renderCleaner(); };
  document.getElementById('cln-tech').onchange = (e) => {
    state.showTechPaths = e.target.checked;
    document.getElementById('cln-tbody').innerHTML = buildCleanerRowsHtml();
    wireCleanerCheckboxes();
  };
  document.getElementById('cln-clear-log').onclick = () => { state.cleanLogs = []; document.getElementById('cln-console').textContent = ''; };
  document.getElementById('cln-search').oninput = (e) => {
    state.cleanerSearch = e.target.value;
    document.getElementById('cln-tbody').innerHTML = buildCleanerRowsHtml();
    wireCleanerCheckboxes();
  };
  root.querySelectorAll('[data-cgrp]').forEach((b) => {
    b.onclick = () => { state.cleanerGroup = b.dataset.cgrp; renderCleaner(); };
  });
  document.getElementById('cln-safe').onclick = async () => {
    const safe = await apiGet('/api/safe-targets');
    state.selectedTargets = new Set(safe.ids || []);
    renderCleaner();
  };
  document.getElementById('cln-all').onclick = () => {
    state.selectedTargets = new Set(state.groups.flatMap((g) => g.targets).filter((t) => state.scanResults.get(t.id)?.installed !== false).map((t) => t.id));
    renderCleaner();
  };
  document.getElementById('cln-none').onclick = () => { state.selectedTargets.clear(); renderCleaner(); };
  wireCleanerCheckboxes();

  document.getElementById('cln-run').onclick = async () => {
    const cur = getSelectedCleanerInfo();
    const ok = await confirmModal(
      state.dryRun ? 'Confirm Preview Run' : 'Confirm Permanent Cleanup',
      state.dryRun
        ? `Preview Mode is ON — nothing will be deleted.\nSimulate cleanup of ${cur.selIds.length} targets (~${fmtMB(cur.selMB)})?`
        : `This will PERMANENTLY delete temporary files from ${cur.selIds.length} targets (~${fmtMB(cur.selMB)}).\nA deletion manifest will be saved.`,
      state.dryRun ? 'Run Preview' : 'Delete Permanently',
      !state.dryRun
    );
    if (ok) runCleanStream(cur.selIds, state.dryRun);
  };
}

// =========================================================================
// 3. LARGE FILES
// =========================================================================
function renderLargeFiles() {
  const root = document.getElementById('view-root');
  root.innerHTML = `
    <div class="page-head">
      <div>
        <h1 class="page-title">Large Files</h1>
        <p class="page-sub">${esc(state.largeSummary)}</p>
      </div>
      <div class="head-actions">
        ${[100, 500, 1024].map((mb) => `<button class="btn-secondary ${state.largeMinMB === mb ? 'active' : ''}" data-minmb="${mb}">>${mb >= 1024 ? '1 GB' : mb + ' MB'}</button>`).join('')}
        <button class="btn-primary" id="lf-scan" ${isTaskBusy('largefiles') ? 'disabled' : ''}>Scan ${esc(state.selectedDrive)}</button>
      </div>
    </div>
    ${renderTaskBarHtml('largefiles')}
    <div class="table-wrap">
      <div class="table-scroll">
        <table class="data-table">
          <thead><tr><th>File</th><th>Ext</th><th style="text-align:right;">Size</th><th style="text-align:right;">Actions</th></tr></thead>
          <tbody>
            ${state.largeFiles.length === 0
              ? (isTaskBusy('largefiles') ? skeletonTableRows(4, 5) : `<tr><td colspan="4" class="muted" style="text-align:center;padding:28px;">Click Scan to inspect the volume for large files.</td></tr>`)
              : state.largeFiles.map((f) => `
              <tr>
                <td><div class="list-row-title">${esc(f.name)}</div><div class="list-row-sub mono">${esc(f.path)}</div></td>
                <td><span class="badge badge-neutral">${esc(f.extension)}</span></td>
                <td style="text-align:right;" class="tabular">${fmtMB(f.sizeMB)}</td>
                <td style="text-align:right;">
                  <button class="btn-secondary" data-reveal="${esc(f.path)}">Reveal</button>
                  <button class="btn-danger" data-del="${esc(f.path)}" data-name="${esc(f.name)}">Delete</button>
                </td>
              </tr>`).join('')}
          </tbody>
        </table>
      </div>
    </div>
  `;
  root.querySelectorAll('[data-minmb]').forEach((b) => {
    b.onclick = () => { state.largeMinMB = Number(b.dataset.minmb); renderLargeFiles(); };
  });
  document.getElementById('lf-scan').onclick = async () => {
    taskStart('largefiles', `Scanning ${state.selectedDrive} for large files`, `Walking volume (threshold >${state.largeMinMB} MB)...`, null);
    renderLargeFiles();
    const data = await apiGet(`/api/largefiles?drive=${encodeURIComponent(state.selectedDrive)}&minSizeMB=${state.largeMinMB}&top=200`);
    state.largeFiles = data.files || [];
    state.largeSummary = `Found ${state.largeFiles.length} file(s) across ${data.scannedDirs || 0} folders (${data.scannedFiles || 0} files scanned).`;
    taskDone('largefiles', 'Large-file scan complete', `${state.largeFiles.length} found`);
    renderLargeFiles();
  };
  root.querySelectorAll('[data-reveal]').forEach((b) => {
    b.onclick = () => apiPost('/api/largefiles/reveal', { path: b.dataset.reveal });
  });
  root.querySelectorAll('[data-del]').forEach((b) => {
    b.onclick = async () => {
      if (await confirmModal('Delete File', `Permanently delete '${b.dataset.name}'?`, 'Delete', true)) {
        await apiPost('/api/largefiles/delete', { path: b.dataset.del });
        state.largeFiles = state.largeFiles.filter((f) => f.path !== b.dataset.del);
        showToast(`Deleted '${b.dataset.name}'`, 'emerald');
        renderLargeFiles();
      }
    };
  });
}

// =========================================================================
// 4. DUPLICATES (SHA-256)
// =========================================================================
function renderDuplicates() {
  const root = document.getElementById('view-root');
  const copies = state.duplicates.reduce((s, g) => s + Math.max(0, g.paths.length - 1), 0);
  root.innerHTML = `
    <div class="page-head">
      <div>
        <h1 class="page-title">Duplicate Finder</h1>
        <p class="page-sub">${esc(state.dupesSummary)}</p>
      </div>
      <div class="head-actions">
        ${copies > 0 ? `<button class="btn-danger" id="dup-del-all">Delete All Copies (${copies})</button>` : ''}
        <button class="btn-primary" id="dup-scan" ${isTaskBusy('duplicates') ? 'disabled' : ''}>Scan for Duplicates</button>
      </div>
    </div>
    ${renderTaskBarHtml('duplicates')}
    <div class="list-stack">
      ${state.duplicates.length === 0 ? `<div class="card muted">No duplicate groups loaded. Two-phase SHA-256 hashing guarantees 100% byte-level certainty.</div>` : state.duplicates.map((g) => `
        <div class="card">
          <div class="card-header">
            <span class="card-title tabular">${g.paths.length} copies · ${fmtMB(g.sizeMB)} each</span>
            <span class="muted mono">SHA-256: ${esc(g.hash.slice(0, 14))}…</span>
          </div>
          <div class="list-stack">
            ${g.paths.map((p, i) => `<div class="list-row"><span class="mono" style="overflow:hidden;text-overflow:ellipsis;">${esc(p)}</span><span class="badge ${i === 0 ? 'badge-emerald' : 'badge-amber'}">${i === 0 ? 'ORIGINAL' : 'COPY'}</span></div>`).join('')}
          </div>
        </div>`).join('')}
    </div>
  `;
  document.getElementById('dup-scan').onclick = async () => {
    taskStart('duplicates', 'Scanning for duplicates', 'Phase 1: Grouping by size · Phase 2: Parallel SHA-256 hashing...', null);
    renderDuplicates();
    const data = await apiGet('/api/duplicates');
    state.duplicates = data.groups || [];
    state.dupesSummary = `Found ${state.duplicates.length} duplicate group(s).`;
    taskDone('duplicates', 'Duplicate scan complete', state.dupesSummary);
    renderDuplicates();
  };
  const delBtn = document.getElementById('dup-del-all');
  if (delBtn) {
    delBtn.onclick = async () => {
      if (await confirmModal('Delete Duplicate Copies', `Permanently delete ${copies} redundant copies?\nAll ORIGINAL files are preserved.`, 'Delete Copies', true)) {
        const res = await apiPost('/api/duplicates/delete', { groups: state.duplicates });
        state.duplicates = [];
        state.dupesSummary = `Deleted ${res.deleted} copies (${fmtBytes(res.freedBytes)} reclaimed).`;
        showToast(state.dupesSummary, 'emerald');
        renderDuplicates();
      }
    };
  }
}

// =========================================================================
// 5. STARTUP APPS
// =========================================================================
function renderStartup() {
  const root = document.getElementById('view-root');
  root.innerHTML = `
    <div class="page-head">
      <div>
        <h1 class="page-title">Startup Apps</h1>
        <p class="page-sub">Apps that launch automatically when Windows starts. Disabling unused apps speeds up boot — you can re-enable them anytime.</p>
      </div>
      <div class="head-actions">
        <button class="btn-secondary" id="st-refresh">Refresh</button>
      </div>
    </div>
    <div class="table-wrap">
      <div class="table-scroll">
        <table class="data-table">
          <thead><tr><th>Application</th><th>Scope</th><th>Status</th><th style="text-align:right;">Action</th></tr></thead>
          <tbody>
            ${state.startup.map((item, i) => `
              <tr>
                <td><div class="list-row-title">${esc(item.name)}</div><div class="list-row-sub mono">${esc(item.command)}</div></td>
                <td><span class="badge ${item.isMachine ? 'badge-amber' : 'badge-neutral'}" title="${item.isMachine ? 'Registry: HKLM\\Software\\Microsoft\\Windows\\CurrentVersion\\Run (requires Administrator)' : 'Registry: HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Run'}">${item.isMachine ? 'All Users (Admin)' : 'Your Account'}</span></td>
                <td><span class="badge ${item.isEnabled ? 'badge-emerald' : 'badge-neutral'}">${item.isEnabled ? 'ACTIVE' : 'DISABLED'}</span></td>
                <td style="text-align:right;"><button class="btn-secondary" data-st-idx="${i}">${item.isEnabled ? 'Disable' : 'Enable'}</button></td>
              </tr>`).join('')}
          </tbody>
        </table>
      </div>
    </div>
  `;
  document.getElementById('st-refresh').onclick = loadStartup;
  root.querySelectorAll('[data-st-idx]').forEach((b) => {
    b.onclick = async () => {
      const idx = Number(b.dataset.stIdx);
      const res = await apiPost('/api/startup/toggle', state.startup[idx]);
      if (res.success) {
        state.startup[idx].isEnabled = res.enabled;
        showToast(`${state.startup[idx].name} ${res.enabled ? 'enabled' : 'disabled'}`, 'emerald');
        pollVitals();
        renderStartup();
      } else {
        showToast(res.error || 'Requires Administrator', 'amber');
      }
    };
  });
}

// =========================================================================
// 6. DEBLOATER
// =========================================================================
function renderDebloat() {
  const root = document.getElementById('view-root');
  if (!state.debloat) {
    root.innerHTML = `<div class="card muted">Loading debloat catalogue...</div>`;
    return;
  }
  const fCount = state.debloatFeatures.size;
  const aCount = state.debloatApps.size;
  const q = state.debloatSearch.trim().toLowerCase();
  const feats = state.debloat.Features.filter((f) => !q || f.label.toLowerCase().includes(q));
  const apps = state.debloat.Apps.filter((a) =>
    (state.debloatTier === 'all' || a.tier === state.debloatTier) &&
    (!q || a.label.toLowerCase().includes(q))
  );

  root.innerHTML = `
    <div class="page-head">
      <div>
        <h1 class="page-title">Windows Debloater</h1>
        <p class="page-sub">Turn off Windows ads, tracking, and unwanted pre-installed apps. Preview Mode is ON by default so nothing changes until you confirm.</p>
      </div>
      <div class="head-actions">
        <input class="input" id="db-search" placeholder="Search tweaks/apps..." value="${esc(state.debloatSearch)}" style="width:160px;"/>
        <button class="btn-secondary" id="db-safe" title="Selects privacy/AI tweaks and safe-to-remove built-in apps">Recommended Safe</button>
        <button class="btn-secondary" id="db-all">All</button>
        <button class="btn-secondary" id="db-clear">Clear</button>
        <label class="checkbox-label" title="Show .reg filenames and AppX package IDs"><input type="checkbox" id="db-tech" ${state.showDebloatTech ? 'checked' : ''}/> Tech IDs</label>
        <label class="checkbox-label" title="Simulate changes without modifying Windows"><input type="checkbox" id="db-dry" ${state.debloatDryRun ? 'checked' : ''}/> Preview</label>
        ${fCount > 0 ? `<button class="btn-secondary" id="db-undo" ${isTaskBusy('debloat') ? 'disabled' : ''}>Undo (${fCount})</button>` : ''}
        <button class="btn-primary" id="db-run" ${isTaskBusy('debloat') || (fCount + aCount === 0) ? 'disabled' : ''}>
          ${state.debloatDryRun ? `Preview (${fCount + aCount})` : `Apply (${fCount + aCount})`}
        </button>
      </div>
    </div>
    ${renderTaskBarHtml('debloat')}

    ${state.debloatLog.length > 0 ? `
      <div class="card" style="margin-bottom:14px;">
        <div class="card-header"><span class="card-title">Run Results</span></div>
        <div class="list-stack" style="max-height:140px;overflow-y:auto;">
          ${state.debloatLog.map((it) => `<div class="list-row"><span>${esc(it.label)} <span class="muted">— ${esc(it.message)}</span></span><span class="badge ${it.status === 'ok' ? 'badge-emerald' : it.status === 'failed' ? 'badge-rose' : 'badge-amber'}">${esc(it.status.toUpperCase())}</span></div>`).join('')}
        </div>
      </div>` : ''}

    <div class="bento">
      <div class="card span-6">
        <div class="card-header"><span class="card-title">Registry Tweaks (${fCount} selected)</span></div>
        <div class="list-stack" style="max-height:calc(100vh - 235px);overflow-y:auto;padding-right:4px;">
          ${feats.map((f) => `
            <label class="list-row" style="cursor:pointer;">
              <span class="list-row-left">
                <input type="checkbox" data-df="${esc(f.id)}" ${state.debloatFeatures.has(f.id) ? 'checked' : ''}/>
                <div>
                  <div>${esc(f.label)}</div>
                  ${state.showDebloatTech ? `<div class="tech-path">${esc(f.regFile || '')}${f.undoRegFile ? ' · undo: ' + esc(f.undoRegFile) : ''}</div>` : ''}
                </div>
              </span>
              ${f.requiresAdmin ? '<span class="badge badge-amber" title="Requires running OmniClean as Administrator">Admin</span>' : ''}
            </label>`).join('')}
        </div>
      </div>

      <div class="card span-6">
        <div class="card-header">
          <span class="card-title">Removable AppX Apps (${aCount} selected)</span>
          <div class="filter-pills">
            ${[['all', 'All'], ['safe', 'Safe'], ['recommended', 'Rec'], ['thirdparty', '3rd-Party']].map(([id, lbl]) =>
              `<button class="pill-btn ${state.debloatTier === id ? 'active' : ''}" data-dtier="${id}">${lbl}</button>`
            ).join('')}
          </div>
        </div>
        <div class="list-stack" style="max-height:calc(100vh - 235px);overflow-y:auto;padding-right:4px;">
          ${apps.map((a) => `
            <label class="list-row" style="cursor:pointer;">
              <span class="list-row-left">
                <input type="checkbox" data-da="${esc(a.id)}" ${state.debloatApps.has(a.id) ? 'checked' : ''}/>
                <div>
                  <div>${esc(a.label)}</div>
                  ${state.showDebloatTech ? `<div class="tech-path">${esc((a.appIds || [a.id]).join(', '))}</div>` : ''}
                </div>
              </span>
              <span class="badge ${a.tier === 'safe' ? 'badge-emerald' : a.tier === 'recommended' ? 'badge-amber' : 'badge-neutral'}">${a.tier === 'safe' ? 'Safe' : a.tier === 'recommended' ? 'Optional' : 'Store App'}</span>
            </label>`).join('')}
        </div>
      </div>
    </div>
  `;

  const sInput = document.getElementById('db-search');
  sInput.oninput = (e) => {
    state.debloatSearch = e.target.value;
    const pos = sInput.selectionStart;
    renderDebloat();
    const next = document.getElementById('db-search');
    if (next) { next.focus(); next.setSelectionRange(pos, pos); }
  };
  document.getElementById('db-dry').onchange = (e) => { state.debloatDryRun = e.target.checked; renderDebloat(); };
  document.getElementById('db-tech').onchange = (e) => { state.showDebloatTech = e.target.checked; renderDebloat(); };
  document.getElementById('db-clear').onclick = () => { state.debloatFeatures.clear(); state.debloatApps.clear(); renderDebloat(); };
  document.getElementById('db-safe').onclick = () => {
    state.debloatFeatures = new Set(state.debloat.Features.filter((f) => f.category === 'privacy' || f.category === 'ai').map((f) => f.id));
    state.debloatApps = new Set(state.debloat.Apps.filter((a) => a.tier === 'safe').map((a) => a.id));
    renderDebloat();
  };
  document.getElementById('db-all').onclick = () => {
    state.debloatFeatures = new Set(state.debloat.Features.map((f) => f.id));
    state.debloatApps = new Set(state.debloat.Apps.map((a) => a.id));
    renderDebloat();
  };
  root.querySelectorAll('[data-dtier]').forEach((b) => {
    b.onclick = () => { state.debloatTier = b.dataset.dtier; renderDebloat(); };
  });
  root.querySelectorAll('[data-df]').forEach((cb) => {
    cb.onchange = () => { cb.checked ? state.debloatFeatures.add(cb.dataset.df) : state.debloatFeatures.delete(cb.dataset.df); renderDebloat(); };
  });
  root.querySelectorAll('[data-da]').forEach((cb) => {
    cb.onchange = () => { cb.checked ? state.debloatApps.add(cb.dataset.da) : state.debloatApps.delete(cb.dataset.da); renderDebloat(); };
  });
  const undoBtn = document.getElementById('db-undo');
  if (undoBtn) {
    undoBtn.onclick = async () => {
      if (await confirmModal('Revert Selected Tweaks', `Revert ${fCount} registry tweak(s) using paired undo .reg files?`, 'Revert Tweaks', false)) {
        runDebloatStream([...state.debloatFeatures], [], false, true);
      }
    };
  }
  document.getElementById('db-run').onclick = async () => {
    const ok = await confirmModal(
      state.debloatDryRun ? 'Confirm Debloat Preview' : 'Confirm Live Debloat',
      `${state.debloatDryRun ? 'Simulate' : 'Apply'} ${fCount} registry tweaks and ${aCount} AppX removals?`,
      state.debloatDryRun ? 'Run Preview' : 'Apply Changes',
      !state.debloatDryRun
    );
    if (ok) runDebloatStream([...state.debloatFeatures], [...state.debloatApps], state.debloatDryRun, false);
  };
}

// =========================================================================
// 7. UNINSTALLER (Focus-Preserving Search + 5 Sort Modes)
// =========================================================================
function buildUninstallRowsHtml() {
  const q = state.uninstallSearch.trim().toLowerCase();
  const rows = state.uninstallApps.filter((a) => !q || a.name.toLowerCase().includes(q) || a.publisher.toLowerCase().includes(q));
  rows.sort((a, b) => {
    switch (state.uninstallSort) {
      case 'name_desc': return b.name.localeCompare(a.name);
      case 'size_desc': return (b.sizeMB || 0) - (a.sizeMB || 0);
      case 'pub_asc': return (a.publisher || '').localeCompare(b.publisher || '');
      case 'date_desc': return (b.installDate || '').localeCompare(a.installDate || '');
      default: return a.name.localeCompare(b.name);
    }
  });
  return rows.map((a) => `
    <tr>
      <td><input type="checkbox" data-unapp="${esc(a.name)}" ${state.uninstallSelected.has(a.name) ? 'checked' : ''}/></td>
      <td><div class="list-row-title">${esc(a.name)}</div><div class="list-row-sub">${esc(a.publisher || 'Unknown publisher')}</div></td>
      <td class="muted tabular">${esc(a.version || '—')}</td>
      <td style="text-align:right;" class="tabular">${a.sizeMB > 0.1 ? fmtMB(a.sizeMB) : '—'}</td>
      <td style="text-align:right;"><button class="btn-secondary" data-unrun="${esc(a.name)}">Uninstall</button></td>
    </tr>`).join('');
}

function wireUninstallRows() {
  document.querySelectorAll('[data-unapp]').forEach((cb) => {
    cb.onchange = () => { cb.checked ? state.uninstallSelected.add(cb.dataset.unapp) : state.uninstallSelected.delete(cb.dataset.unapp); };
  });
  document.querySelectorAll('[data-unrun]').forEach((b) => {
    b.onclick = async () => {
      const app = state.uninstallApps.find((x) => x.name === b.dataset.unrun);
      if (!app) return;
      const res = await apiPost('/api/uninstall/run', app);
      state.uninstallMsg = res.success ? `Uninstaller for '${app.name}' exited (${res.exitCode}).` : res.error;
      showToast(state.uninstallMsg, res.success ? 'emerald' : 'rose');
      state.uninstallSelected.add(app.name);
      renderUninstall();
    };
  });
}

function renderUninstall() {
  const root = document.getElementById('view-root');
  root.innerHTML = `
    <div class="page-head">
      <div>
        <h1 class="page-title">App Uninstaller</h1>
        <p class="page-sub">${esc(state.uninstallMsg || `${state.uninstallApps.length} installed programs enumerated from registry`)}</p>
      </div>
      <div class="head-actions">
        <input class="input" id="un-search" placeholder="Search apps..." value="${esc(state.uninstallSearch)}"/>
        <select class="select" id="un-sort">
          <option value="name_asc" ${state.uninstallSort === 'name_asc' ? 'selected' : ''}>Name (A-Z)</option>
          <option value="name_desc" ${state.uninstallSort === 'name_desc' ? 'selected' : ''}>Name (Z-A)</option>
          <option value="size_desc" ${state.uninstallSort === 'size_desc' ? 'selected' : ''}>Size (Largest)</option>
          <option value="pub_asc" ${state.uninstallSort === 'pub_asc' ? 'selected' : ''}>Publisher</option>
          <option value="date_desc" ${state.uninstallSort === 'date_desc' ? 'selected' : ''}>Newest Install</option>
        </select>
        <button class="btn-secondary" id="un-leftovers">Scan Leftovers</button>
        <button class="btn-primary" id="un-refresh" ${isTaskBusy('uninstall') ? 'disabled' : ''}>Refresh</button>
      </div>
    </div>
    ${renderTaskBarHtml('uninstall')}

    ${state.leftovers.length > 0 ? `
      <div class="card" style="margin-bottom:14px;">
        <div class="card-header">
          <span class="card-title">Candidate Leftovers (${state.leftovers.length})</span>
          <button class="btn-danger" id="un-remove-leftovers">Remove Selected</button>
        </div>
        <div class="list-stack">
          ${state.leftovers.map((l) => `<label class="list-row"><span class="list-row-left"><input type="checkbox" data-lfpath="${esc(l.path)}" ${state.leftoverSelected.has(l.path) ? 'checked' : ''}/><span class="mono">${esc(l.path)}</span></span></label>`).join('')}
        </div>
      </div>` : ''}

    <div class="table-wrap">
      <div class="table-scroll">
        <table class="data-table">
          <thead><tr><th style="width:34px;"></th><th>Program</th><th>Version</th><th style="text-align:right;">Size</th><th style="text-align:right;">Action</th></tr></thead>
          <tbody id="un-tbody">${buildUninstallRowsHtml()}</tbody>
        </table>
      </div>
    </div>
  `;

  document.getElementById('un-search').oninput = (e) => {
    state.uninstallSearch = e.target.value;
    document.getElementById('un-tbody').innerHTML = buildUninstallRowsHtml();
    wireUninstallRows();
  };
  document.getElementById('un-sort').onchange = (e) => {
    state.uninstallSort = e.target.value;
    document.getElementById('un-tbody').innerHTML = buildUninstallRowsHtml();
    wireUninstallRows();
  };
  document.getElementById('un-refresh').onclick = loadUninstall;
  wireUninstallRows();

  document.getElementById('un-leftovers').onclick = async () => {
    const apps = state.uninstallApps.filter((a) => state.uninstallSelected.has(a.name));
    if (apps.length === 0) { showToast('Select at least one app first', 'amber'); return; }
    const data = await apiPost('/api/uninstall/leftovers', { apps });
    state.leftovers = data.items || [];
    state.leftoverSelected = new Set(state.leftovers.map((i) => i.path));
    state.uninstallMsg = `Found ${state.leftovers.length} leftover folder(s).`;
    renderUninstall();
  };
  const remBtn = document.getElementById('un-remove-leftovers');
  if (remBtn) {
    remBtn.onclick = async () => {
      const items = state.leftovers.filter((l) => state.leftoverSelected.has(l.path));
      if (await confirmModal('Remove Leftovers', `Permanently delete ${items.length} leftover folder(s)?`, 'Remove', true)) {
        const res = await apiPost('/api/uninstall/leftovers/remove', { items });
        state.leftovers = [];
        state.uninstallMsg = `Removed ${res.removed} leftover(s) (${res.failed} failed).`;
        showToast(state.uninstallMsg, 'emerald');
        renderUninstall();
      }
    };
  }
}

// =========================================================================
// 8. HISTORY (Type + Date Range Filters)
// =========================================================================
function renderHistory() {
  const root = document.getElementById('view-root');
  const cutoff = state.historyDays > 0 ? Date.now() - state.historyDays * 86400_000 : 0;
  const filtered = state.history.filter((e) =>
    (state.historyType === 'all' || e.type === state.historyType) &&
    (cutoff === 0 || new Date(e.timestamp).getTime() >= cutoff)
  );
  const reclaimed = filtered.filter((e) => !e.dryRun).reduce((s, e) => s + (e.freedMB || 0), 0);

  root.innerHTML = `
    <div class="page-head">
      <div>
        <h1 class="page-title">Cleanup History</h1>
        <p class="page-sub tabular">${filtered.length} run(s) · Total live space reclaimed: ${fmtMB(reclaimed)}</p>
      </div>
      <div class="head-actions">
        <select class="select" id="h-type">
          ${['all', 'clean', 'debloat', 'uninstall', 'restore'].map((t) => `<option value="${t}" ${state.historyType === t ? 'selected' : ''}>${t.toUpperCase()}</option>`).join('')}
        </select>
        <select class="select" id="h-days">
          <option value="0" ${state.historyDays === 0 ? 'selected' : ''}>All time</option>
          <option value="7" ${state.historyDays === 7 ? 'selected' : ''}>Last 7 days</option>
          <option value="30" ${state.historyDays === 30 ? 'selected' : ''}>Last 30 days</option>
          <option value="90" ${state.historyDays === 90 ? 'selected' : ''}>Last 90 days</option>
        </select>
        <button class="btn-secondary" id="h-prune">Prune Old</button>
        <a class="btn-secondary" href="/api/history/csv" download="omniclean-history.csv" style="text-decoration:none;">Export CSV</a>
      </div>
    </div>

    <div class="table-wrap">
      <div class="table-scroll">
        <table class="data-table">
          <thead><tr><th>Date</th><th>Type</th><th>Mode</th><th>Summary</th><th style="text-align:right;">Reclaimed</th><th style="text-align:right;">Manifest</th></tr></thead>
          <tbody>
            ${filtered.length === 0 ? `<tr><td colspan="6" class="muted" style="text-align:center;padding:24px;">No history recorded yet.</td></tr>` : filtered.map((e) => `
              <tr>
                <td class="muted tabular">${esc(new Date(e.timestamp).toLocaleString())}</td>
                <td><span class="badge badge-neutral">${esc(e.type.toUpperCase())}</span></td>
                <td><span class="badge ${e.dryRun ? 'badge-neutral' : 'badge-emerald'}">${e.dryRun ? 'PREVIEW' : 'LIVE'}</span></td>
                <td>${esc(e.summary)}</td>
                <td style="text-align:right;" class="tabular">${e.freedMB > 0.05 ? fmtMB(e.freedMB) : '—'}</td>
                <td style="text-align:right;">${e.manifest ? `<button class="btn-secondary" data-mf="${esc(e.manifest)}">View</button>` : '—'}</td>
              </tr>`).join('')}
          </tbody>
        </table>
      </div>
    </div>

    ${state.historyManifest ? `<div class="card" style="margin-top:14px;"><div class="card-header"><span class="card-title">Manifest</span><button class="btn-link muted" id="h-close-mf">Close</button></div><div class="console-box mono">${esc(state.historyManifest)}</div></div>` : ''}
  `;

  document.getElementById('h-type').onchange = (e) => { state.historyType = e.target.value; renderHistory(); };
  document.getElementById('h-days').onchange = (e) => { state.historyDays = Number(e.target.value); renderHistory(); };
  document.getElementById('h-prune').onclick = async () => {
    const r = await apiPost('/api/history/prune');
    showToast(`Pruned ${r.removed || 0} old entry/entries`, 'accent');
    loadHistory();
  };
  const closeMf = document.getElementById('h-close-mf');
  if (closeMf) closeMf.onclick = () => { state.historyManifest = ''; renderHistory(); };
  root.querySelectorAll('[data-mf]').forEach((b) => {
    b.onclick = async () => {
      const data = await apiGet(`/api/history/manifest?path=${encodeURIComponent(b.dataset.mf)}`);
      state.historyManifest = data.content || '';
      renderHistory();
    };
  });
}

// =========================================================================
// 9. RESTORE & UNDO
// =========================================================================
function renderRestore() {
  const root = document.getElementById('view-root');
  root.innerHTML = `
    <div class="page-head">
      <div>
        <h1 class="page-title">Restore &amp; Undo</h1>
        <p class="page-sub">${esc(state.restoreMsg || 'Windows System Restore points and parked startup entry recovery')}</p>
      </div>
      <div class="head-actions">
        <button class="btn-secondary" id="rs-startup">Restore All Parked Startup</button>
        <button class="btn-primary" id="rs-create" ${isTaskBusy('restore') ? 'disabled' : ''}>Create Restore Point</button>
      </div>
    </div>
    ${renderTaskBarHtml('restore')}

    <div class="card">
      <div class="card-header"><span class="card-title">Restore Point Log</span></div>
      <div class="list-stack">
        ${state.restorePoints.length === 0 ? `<div class="muted">No restore points requested from OmniClean yet.</div>` : state.restorePoints.map((rp) => `
          <div class="list-row">
            <div><div class="list-row-title">${esc(rp.reason)}</div><div class="list-row-sub">${esc(rp.note)}</div></div>
            <span class="badge ${rp.succeeded ? 'badge-emerald' : 'badge-amber'}">${rp.succeeded ? 'CREATED' : 'FAILED'}</span>
          </div>`).join('')}
      </div>
    </div>
  `;
  document.getElementById('rs-create').onclick = async () => {
    taskStart('restore', 'Creating Windows System Restore Point', 'Calling native SRSetRestorePointW...', null);
    renderRestore();
    const rp = await apiPost('/api/restore/create');
    state.restoreMsg = rp.note || '';
    taskDone('restore', rp.succeeded ? 'Restore point created' : 'Restore point failed', rp.note, !rp.succeeded);
    showToast(rp.note || 'Done', rp.succeeded ? 'emerald' : 'amber');
    loadRestore();
  };
  document.getElementById('rs-startup').onclick = async () => {
    const res = await apiPost('/api/startup/restore-all');
    state.restoreMsg = `Restored ${res.restored} parked startup entry/entries.`;
    showToast(state.restoreMsg, 'emerald');
    pollVitals();
    renderRestore();
  };
}

// =========================================================================
// 10. SETTINGS
// =========================================================================
function renderSettings() {
  const root = document.getElementById('view-root');
  const s = state.settings || { defaultDryRun: true, restorePointBeforeClean: false, historyRetentionDays: 90 };
  root.innerHTML = `
    <div class="page-head">
      <div>
        <h1 class="page-title">Settings</h1>
        <p class="page-sub">${esc(state.settingsMsg || 'Preferences persist to %APPDATA%\\OmniClean\\settings.json')}</p>
      </div>
      <div class="head-actions">
        <button class="btn-secondary" id="set-check-upd" ${isTaskBusy('update') ? 'disabled' : ''}>Check for Updates</button>
      </div>
    </div>
    ${renderTaskBarHtml('update')}
    <div class="bento">
      <div class="card span-6">
        <div class="card-header"><span class="card-title">Safety &amp; Behavior</span></div>
        <div class="list-stack">
          <label class="list-row" style="cursor:pointer;">
            <div>
              <div class="list-row-title">Start Storage Cleaner in Preview Mode (Dry Run)</div>
              <div class="list-row-sub">Recommended for safety — lets you inspect what will be removed before deleting anything.</div>
            </div>
            <input type="checkbox" id="set-dry" ${s.defaultDryRun ? 'checked' : ''}/>
          </label>
          <label class="list-row" style="cursor:pointer;">
            <div>
              <div class="list-row-title">Create System Restore point before live cleanup</div>
              <div class="list-row-sub">Saves a Windows recovery checkpoint automatically (requires Administrator rights).</div>
            </div>
            <input type="checkbox" id="set-rp" ${s.restorePointBeforeClean ? 'checked' : ''}/>
          </label>
          <div class="list-row">
            <div>
              <div class="list-row-title">History retention (days)</div>
              <div class="list-row-sub">How long to keep past cleanup logs and manifests before auto-pruning.</div>
            </div>
            <input class="input tabular" type="number" id="set-days" min="7" max="365" style="width:84px;" value="${s.historyRetentionDays || 90}"/>
          </div>
        </div>
        <div class="card-foot"><span></span><button class="btn-primary" id="set-save">Save Preferences</button></div>
      </div>

      <div class="card span-6">
        <div class="card-header"><span class="card-title">Weekly Silent Maintenance</span><span class="badge ${state.scheduled ? 'badge-emerald' : 'badge-neutral'}">${state.scheduled ? 'ENABLED' : 'OFF'}</span></div>
        <p class="secondary" style="margin-bottom:14px;">Schedules <span class="mono">OmniClean.exe --silent-clean</span> via Windows Task Scheduler every Sunday at 12:00 with zero background daemon.</p>
        <div class="card-foot"><span></span><button class="btn-secondary" id="set-sched">${state.scheduled ? 'Disable Weekly Schedule' : 'Enable Weekly Schedule'}</button></div>
      </div>
    </div>
  `;
  document.getElementById('set-save').onclick = async () => {
    const next = {
      ...s,
      defaultDryRun: document.getElementById('set-dry').checked,
      restorePointBeforeClean: document.getElementById('set-rp').checked,
      historyRetentionDays: Number(document.getElementById('set-days').value) || 90,
    };
    await apiPost('/api/settings', next);
    state.settings = next;
    state.settingsMsg = 'Settings saved.';
    showToast('Preferences saved', 'emerald');
    renderSettings();
  };
  document.getElementById('set-sched').onclick = async () => {
    const res = await apiPost('/api/schedule', { enable: !state.scheduled });
    state.scheduled = res.enabled;
    state.settingsMsg = res.success ? (res.enabled ? 'Weekly schedule enabled.' : 'Weekly schedule disabled.') : res.error;
    showToast(state.settingsMsg, res.success ? 'emerald' : 'rose');
    renderSettings();
  };
  document.getElementById('set-check-upd').onclick = () => checkUpdates(true);
}

// ---- Automatic Update Checker (runs silently on every launch) ----
async function checkUpdates(manual = false) {
  state.updateStatus = 'Checking GitHub Releases...';
  if (manual && state.tab === 'settings') renderSettings();
  try {
    const info = await apiGet('/api/update/check');
    if (info.error) {
      state.updateStatus = manual ? `Update check failed: ${info.error}` : 'Offline (will retry next launch)';
      if (manual) showToast(state.updateStatus, 'amber');
      if (state.tab === 'settings') renderSettings();
      return;
    }
    state.updateInfo = info;
    if (info.updateAvailable) {
      state.updateStatus = `Version v${info.latestVersion} is ready to install.`;
      const sbBtn = document.getElementById('sb-update-btn');
      const sbLbl = document.getElementById('sb-update-label');
      if (sbBtn && sbLbl) {
        sbLbl.textContent = `Update to v${info.latestVersion}`;
        sbBtn.classList.remove('hidden');
        sbBtn.onclick = () => promptAndInstallUpdate();
      }
      promptAndInstallUpdate();
    } else {
      state.updateStatus = `You are on the latest version (v${info.currentVersion}).`;
      if (manual) showToast(state.updateStatus, 'emerald');
    }
    if (state.tab === 'settings') renderSettings();
  } catch {
    state.updateStatus = 'Could not reach GitHub Releases.';
    if (manual) showToast(state.updateStatus, 'amber');
  }
}

async function promptAndInstallUpdate() {
  const info = state.updateInfo;
  if (!info || !info.updateAvailable) return;
  const notes = info.releaseNotes ? `\n\nWhat's new:\n${info.releaseNotes.slice(0, 380)}` : '';
  const ok = await confirmModal(
    `Update Available — OmniClean v${info.latestVersion}`,
    `A newer version of OmniClean is available (current: v${info.currentVersion} → latest: v${info.latestVersion}).${notes}\n\nDownload, verify SHA-256, and restart into v${info.latestVersion} now?`,
    'Update Now',
    false
  );
  if (!ok) return;

  taskStart('update', `Downloading OmniClean v${info.latestVersion}`, 'Fetching release binary & verifying SHA-256...', null);
  try {
    const res = await apiPost('/api/update/install', info);
    if (res.success) {
      taskDone('update', `Updated to v${info.latestVersion}`, 'Restarting OmniClean...');
      showToast(`Updated to v${info.latestVersion} — restarting...`, 'emerald');
      setTimeout(() => sendIpc('close'), 900);
    } else {
      taskDone('update', 'Update failed', res.error || 'Unknown error', true);
      showToast(res.error || 'Update failed', 'rose');
    }
  } catch (e) {
    taskDone('update', 'Update failed', String(e), true);
    showToast('Update download failed', 'rose');
  }
}

// ---- Boot (Auto-scan OFF — ONLY auto-check for updates on launch) ----
pollVitals();
initMetadataOnly();
setInterval(pollVitals, 2000);
setTimeout(() => checkUpdates(false), 1800);
