// OmniClean web edition - Windows Debloater UI.
//
// The debloater applies registry-backed tweaks and removes built-in AppX
// packages. The server streams newline-delimited JSON progress events while
// the run is in flight, so the UI drives a real progress bar rather than
// showing a log file that is only complete at the end.
'use strict';

document.addEventListener('DOMContentLoaded', () => {
    // ---- DOM Elements ----
    const list = document.getElementById('debloat-list');
    const btnSafe = document.getElementById('btn-debloat-safe');
    const btnAll = document.getElementById('btn-debloat-all');
    const btnNone = document.getElementById('btn-debloat-none');
    const btnRun = document.getElementById('btn-debloat-run');
    const toggleDryRun = document.getElementById('toggle-debloat-dryrun');
    const selectionText = document.getElementById('debloat-selection-text');

    const progressPanel = document.getElementById('debloat-progress');
    const progressLabel = document.getElementById('debloat-progress-label');
    const progressCount = document.getElementById('debloat-progress-count');
    const progressFill = document.getElementById('debloat-progress-fill');
    const progressTrack = document.getElementById('debloat-progress-bar-wrap');
    const progressDetail = document.getElementById('debloat-progress-detail');
    const progressSummary = document.getElementById('debloat-progress-summary');
    const progressItems = document.getElementById('debloat-progress-items');

    const confirmOverlay = document.getElementById('confirm-overlay');
    const confirmBody = document.getElementById('confirm-body');
    const confirmList = document.getElementById('confirm-list');
    const confirmCancel = document.getElementById('confirm-cancel');
    const confirmAccept = document.getElementById('confirm-accept');
    const toast = document.getElementById('toast');

    if (!list || !btnRun) return;

    const RUN_BTN_HTML = btnRun.innerHTML;
    const DEBLOAT_TIMEOUT_MS = 30 * 60 * 1000;

    let catalogue = null;
    let selected = new Set();
    let inFlight = false;
    let toastTimer = null;

    // ---- helpers ----

    function showToast(msg, kind = 'info') {
        if (!toast) return;
        toast.textContent = msg;
        toast.classList.remove('toast-error', 'toast-success');
        if (kind === 'error') toast.classList.add('toast-error');
        if (kind === 'success') toast.classList.add('toast-success');
        toast.classList.add('show');
        clearTimeout(toastTimer);
        toastTimer = setTimeout(() => toast.classList.remove('show'), 4000);
    }

    function openConfirmDialog({ title, body, items, acceptLabel }) {
        confirmBody.textContent = body;
        confirmList.innerHTML = '';
        (items || []).forEach((item) => {
            const row = document.createElement('li');
            const name = document.createElement('span');
            name.className = 'confirm-name';
            name.textContent = item.name;
            row.appendChild(name);
            if (item.size) {
                const size = document.createElement('span');
                size.className = 'confirm-size';
                size.textContent = item.size;
                row.appendChild(size);
            }
            confirmList.appendChild(row);
        });
        document.getElementById('confirm-title').textContent = title;
        confirmAccept.textContent = acceptLabel;
        // A preview is harmless, so it does not get the destructive styling
        // a real deletion gets.
        confirmAccept.classList.toggle('btn-danger', !acceptLabel.startsWith('Run preview'));
        confirmOverlay.hidden = false;
    }

    function closeConfirmDialog() {
        confirmOverlay.hidden = true;
    }

    // ---- catalogue rendering ----

    function buildDebloatItem(entry, kind) {
        const isSelected = selected.has(entry.id);
        const item = document.createElement('div');
        item.className = 'debloat-item' + (isSelected ? ' selected' : '');
        item.dataset.id = entry.id;
        item.dataset.kind = kind;
        item.setAttribute('role', 'checkbox');
        item.setAttribute('tabindex', '0');
        item.setAttribute('aria-checked', String(isSelected));

        const checkbox = document.createElement('div');
        checkbox.className = 'custom-checkbox';
        checkbox.setAttribute('aria-hidden', 'true');
        checkbox.innerHTML = '<svg width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="3"><polyline points="20 6 9 17 4 12"/></svg>';

        const body = document.createElement('div');
        body.className = 'debloat-item-body';

        const label = document.createElement('span');
        label.className = 'debloat-item-label';
        label.textContent = entry.label;

        if (kind === 'app' && entry.tier) {
            const badge = document.createElement('span');
            badge.className = `badge badge-${entry.tier}`;
            badge.textContent = entry.tier === 'safe' ? 'Safe'
                : entry.tier === 'thirdparty' ? '3rd Party'
                : entry.tier === 'advanced' ? 'Advanced'
                : 'Recommended';
            label.appendChild(badge);
        }
        if (kind === 'feature' && entry.requiresAdmin) {
            const badge = document.createElement('span');
            badge.className = 'badge badge-admin';
            badge.textContent = 'Admin';
            label.appendChild(badge);
        }

        const meta = document.createElement('span');
        meta.className = 'debloat-item-meta';
        meta.textContent = kind === 'app'
            ? entry.id
            : (entry.featureId || entry.id);

        body.append(label, meta);
        item.append(checkbox, body);
        return item;
    }

    function buildGroup(categoryId, title, entries, kind) {
        const group = document.createElement('div');
        group.className = 'debloat-group';

        const head = document.createElement('div');
        head.className = 'debloat-group-head';
        head.setAttribute('role', 'button');
        head.setAttribute('tabindex', '0');
        head.setAttribute('aria-expanded', 'true');

        const left = document.createElement('div');
        left.className = 'group-left';

        const chevron = document.createElement('span');
        chevron.className = 'debloat-chevron';
        chevron.innerHTML = '<svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.4"><polyline points="6 9 12 15 18 9"/></svg>';

        const titleEl = document.createElement('span');
        titleEl.className = 'debloat-group-title';
        titleEl.textContent = title;

        const count = document.createElement('span');
        count.className = 'debloat-group-count';
        count.textContent = String(entries.length);

        left.append(chevron, titleEl);

        const right = document.createElement('div');
        right.className = 'group-left';

        // A per-group "select all" shortcut.
        const selectAll = document.createElement('button');
        selectAll.className = 'btn-subtle';
        selectAll.type = 'button';
        selectAll.textContent = 'Select';
        selectAll.addEventListener('click', (e) => {
            e.stopPropagation();
            const allSelected = entries.every((entry) => selected.has(entry.id));
            entries.forEach((entry) => {
                if (allSelected) selected.delete(entry.id);
                else selected.add(entry.id);
            });
            renderDebloat();
        });

        right.append(selectAll, count);

        head.append(left, right);

        const items = document.createElement('div');
        items.className = 'debloat-group-items';
        entries.forEach((entry) => items.appendChild(buildDebloatItem(entry, kind)));

        const toggle = () => {
            const collapsed = group.classList.toggle('collapsed');
            head.setAttribute('aria-expanded', String(!collapsed));
        };
        head.addEventListener('click', toggle);
        head.addEventListener('keydown', (e) => {
            if (e.key === 'Enter' || e.key === ' ') {
                e.preventDefault();
                toggle();
            }
        });

        group.append(head, items);
        return group;
    }

    function renderDebloat() {
        if (!catalogue) return;
        list.innerHTML = '';

        const featuresByCategory = new Map();
        catalogue.features.forEach((feature) => {
            if (!featuresByCategory.has(feature.category)) {
                featuresByCategory.set(feature.category, []);
            }
            featuresByCategory.get(feature.category).push(feature);
        });

        catalogue.categories.forEach((category) => {
            const entries = featuresByCategory.get(category.id) || [];
            if (entries.length === 0) return;
            list.appendChild(buildGroup(category.id, category.name, entries, 'feature'));
        });

        // Apps live in their own group, split by safety tier.
        const appsByTier = new Map();
        catalogue.apps.forEach((app) => {
            const tier = app.tier || 'recommended';
            if (!appsByTier.has(tier)) appsByTier.set(tier, []);
            appsByTier.get(tier).push(app);
        });

        const tierOrder = [
            { tier: 'safe', title: 'Safe to Remove Apps' },
            { tier: 'recommended', title: 'Recommended Apps' },
            { tier: 'thirdparty', title: 'Third-Party Apps (installed by you)' },
            { tier: 'advanced', title: 'Advanced - App Removal' }
        ];
        tierOrder.forEach(({ tier, title }) => {
            const entries = appsByTier.get(tier);
            if (!entries || entries.length === 0) return;
            list.appendChild(buildGroup(`apps_${tier}`, title, entries, 'app'));
        });

        updateSelectionSummary();
    }

    function updateSelectionSummary() {
        const count = selected.size;
        selectionText.textContent = count === 0
            ? '0 selected'
            : `${count} selected`;

        btnRun.disabled = count === 0 || inFlight || !catalogue;
        btnSafe.disabled = !catalogue || inFlight;
        btnAll.disabled = !catalogue || inFlight;
        btnNone.disabled = !catalogue || inFlight;

        const dryRun = toggleDryRun.checked;
        btnRun.innerHTML = dryRun
            ? RUN_BTN_HTML
            : RUN_BTN_HTML.replace('Preview Debloat', 'Apply Debloat');
    }

    // ---- selection interactions ----

    function toggleEntry(id) {
        if (selected.has(id)) selected.delete(id);
        else selected.add(id);
        renderDebloat();
    }

    list.addEventListener('click', (e) => {
        const item = e.target.closest('.debloat-item');
        if (!item) return;
        toggleEntry(item.dataset.id);
    });

    list.addEventListener('keydown', (e) => {
        if (e.key !== 'Enter' && e.key !== ' ') return;
        const item = e.target.closest('.debloat-item');
        if (!item) return;
        e.preventDefault();
        toggleEntry(item.dataset.id);
    });

    btnSafe.addEventListener('click', () => {
        if (!catalogue) return;
        selected = new Set();
        catalogue.apps.forEach((app) => {
            if (app.tier === 'safe') selected.add(app.id);
        });
        catalogue.features.forEach((feature) => {
            if (feature.category === 'privacy') selected.add(feature.id);
        });
        renderDebloat();
    });

    btnAll.addEventListener('click', () => {
        if (!catalogue) return;
        selected = new Set();
        catalogue.features.forEach((f) => selected.add(f.id));
        catalogue.apps.forEach((a) => selected.add(a.id));
        renderDebloat();
    });

    btnNone.addEventListener('click', () => {
        selected = new Set();
        renderDebloat();
    });

    toggleDryRun.addEventListener('change', updateSelectionSummary);

    // ---- progress rendering ----

    function resetProgress() {
        progressPanel.hidden = false;
        progressLabel.textContent = 'Preparing...';
        progressCount.textContent = '0 / 0';
        progressDetail.textContent = '';
        progressSummary.textContent = '';
        progressFill.className = 'progress-fill indeterminate';
        progressFill.style.width = '0%';
        progressTrack.setAttribute('aria-valuenow', '0');
        progressItems.innerHTML = '';
    }

    function setProgressPercent(percent) {
        const safe = Math.min(100, Math.max(0, percent));
        progressFill.style.width = `${safe}%`;
        progressTrack.setAttribute('aria-valuenow', String(Math.round(safe)));
    }

    const ICONS = {
        ok: '<svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="3"><polyline points="20 6 9 17 4 12"/></svg>',
        failed: '<svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="3"><line x1="18" y1="6" x2="6" y2="18"/><line x1="6" y1="6" x2="18" y2="18"/></svg>',
        skipped: '<svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.6"><line x1="5" y1="12" x2="19" y2="12"/></svg>',
        running: '<div class="spinner" style="width:12px;height:12px;border-width:2px;"></div>'
    };

    function addProgressItem(event) {
        const li = document.createElement('li');
        li.className = 'progress-item';

        const icon = document.createElement('span');
        icon.className = 'pi-icon';
        const status = event.status === 'ok' ? 'ok'
            : event.status === 'failed' ? 'failed'
            : event.status === 'skipped' ? 'skipped'
            : 'running';
        icon.className += ` pi-${status}`;
        icon.innerHTML = ICONS[status] || ICONS.running;

        const label = document.createElement('span');
        label.className = 'pi-label';
        label.textContent = event.label || event.id || '';

        li.append(icon, label);

        if (event.message) {
            const message = document.createElement('span');
            message.className = 'pi-message';
            message.textContent = event.message;
            li.appendChild(message);
        }

        progressItems.appendChild(li);
        progressItems.scrollTop = progressItems.scrollHeight;
    }

    // ---- run ----

    async function runDebloat() {
        if (inFlight || !catalogue || selected.size === 0) return;

        const dryRun = toggleDryRun.checked;
        const features = catalogue.features
            .filter((f) => selected.has(f.id))
            .map((f) => f.id);
        const apps = catalogue.apps
            .filter((a) => selected.has(a.id))
            .map((a) => a.id);

        const confirmed = await new Promise((resolve) => {
            const onCancel = () => {
                confirmCancel.removeEventListener('click', onCancel);
                confirmAccept.removeEventListener('click', onAccept);
                resolve(false);
            };
            const onAccept = () => {
                confirmCancel.removeEventListener('click', onCancel);
                confirmAccept.removeEventListener('click', onAccept);
                resolve(true);
            };
            confirmCancel.addEventListener('click', onCancel);
            confirmAccept.addEventListener('click', onAccept);

            const items = [
                ...features.map((id) => ({
                    name: catalogue.features.find((f) => f.id === id).label,
                    size: 'Registry'
                })),
                ...apps.map((id) => ({
                    name: catalogue.apps.find((a) => a.id === id).label,
                    size: 'App'
                }))
            ];

            openConfirmDialog({
                title: dryRun ? 'Preview debloat' : 'Confirm debloat changes',
                body: dryRun
                    ? `Preview ${features.length} tweak(s) and ${apps.length} app removal(s). Nothing is changed.`
                    : `Apply ${features.length} tweak(s) and remove ${apps.length} app(s). A registry backup is taken first.`,
                items,
                acceptLabel: dryRun ? 'Run preview' : 'Apply changes'
            });
        });

        if (!confirmed) return;

        inFlight = true;
        btnRun.disabled = true;
        btnRun.innerHTML = '<div class="spinner" style="width:18px;height:18px;border-width:2px;"></div> <span>Working...</span>';
        resetProgress();

        try {
            const controller = new AbortController();
            const timer = setTimeout(() => controller.abort(), DEBLOAT_TIMEOUT_MS);
            let response;
            try {
                response = await fetch('/api/debloat/apply', {
                    method: 'POST',
                    headers: { 'Content-Type': 'application/json' },
                    body: JSON.stringify({ features, apps, dryRun }),
                    signal: controller.signal
                });
            } finally {
                clearTimeout(timer);
            }

            if (!response.ok) {
                let message = `Debloat request failed (${response.status})`;
                try {
                    const body = await response.json();
                    if (body.error) message = body.error;
                } catch { /* not a JSON error body */ }
                throw new Error(message);
            }

            // Read the streamed NDJSON response line by line. The progress
            // bar advances as each event arrives, while the run is live.
            const reader = response.body.getReader();
            const decoder = new TextDecoder();
            let buffer = '';
            let lastEvent = null;

            const handleLine = (line) => {
                const trimmed = line.trim();
                if (!trimmed) return;
                let event;
                try {
                    event = JSON.parse(trimmed);
                } catch {
                    return;
                }
                lastEvent = event;

                switch (event.type) {
                    case 'start':
                        progressCount.textContent = `0 / ${event.total}`;
                        progressFill.className = 'progress-fill indeterminate';
                        progressLabel.textContent = dryRun ? 'Preparing preview...' : 'Preparing...';
                        break;
                    case 'progress': {
                        const total = event.total || 1;
                        const percent = Math.round((event.step / total) * 100);
                        progressLabel.textContent = event.label || '';
                        progressCount.textContent = `${event.step} / ${total}`;
                        if (event.status === 'running') {
                            progressFill.className = 'progress-fill indeterminate';
                            setProgressPercent(percent);
                        } else {
                            progressFill.className = 'progress-fill';
                            setProgressPercent(percent);
                        }
                        progressDetail.textContent = event.detail || '';
                        break;
                    }
                    case 'item':
                        addProgressItem(event);
                        break;
                    case 'done':
                        progressFill.className = 'progress-fill' + (event.success ? ' done' : ' failed');
                        setProgressPercent(100);
                        progressLabel.textContent = event.success
                            ? (dryRun ? 'Preview complete' : 'Debloat complete')
                            : 'Debloat finished with errors';
                        progressCount.textContent = `${event.total} / ${event.total}`;
                        progressSummary.textContent =
                            `${event.applied} applied` +
                            (event.skipped ? ` · ${event.skipped} skipped` : '') +
                            (event.failed ? ` · ${event.failed} failed` : '');
                        progressDetail.textContent = event.backup
                            ? `Registry backup: ${event.backup}`
                            : (event.error || '');
                        break;
                    default:
                        break;
                }
            };

            for (;;) {
                const { value, done } = await reader.read();
                if (done) break;
                buffer += decoder.decode(value, { stream: true });
                const lines = buffer.split(/\r?\n/);
                buffer = lines.pop() ?? '';
                lines.forEach(handleLine);
            }
            if (buffer.trim()) handleLine(buffer);

            if (lastEvent && lastEvent.type === 'done') {
                if (lastEvent.success) {
                    showToast(dryRun ? 'Preview complete - nothing was changed.' : 'Debloat completed successfully!', 'success');
                } else {
                    showToast('Debloat finished with errors - see the results below.', 'error');
                }
            }
        } catch (err) {
            progressFill.className = 'progress-fill failed';
            progressLabel.textContent = 'Debloat failed';
            progressDetail.textContent = err.name === 'AbortError'
                ? 'The debloat run timed out.'
                : err.message;
            showToast('Debloat encountered an error.', 'error');
        } finally {
            inFlight = false;
            updateSelectionSummary();
        }
    }

    btnRun.addEventListener('click', runDebloat);

    confirmCancel.addEventListener('click', closeConfirmDialog);
    confirmAccept.addEventListener('click', closeConfirmDialog);
    confirmOverlay.addEventListener('click', (event) => {
        if (event.target === confirmOverlay) closeConfirmDialog();
    });
    document.addEventListener('keydown', (event) => {
        if (event.key === 'Escape' && !confirmOverlay.hidden) closeConfirmDialog();
    });

    // ---- load the catalogue ----

    (async () => {
        try {
            const res = await fetch('/api/debloat/catalogue');
            if (!res.ok) throw new Error(`Catalogue request failed (${res.status})`);
            catalogue = await res.json();

            // Pre-select the safe preset so the panel is usable immediately.
            catalogue.apps.forEach((app) => {
                if (app.tier === 'safe') selected.add(app.id);
            });
            renderDebloat();
        } catch (err) {
            list.innerHTML = '';
            const msg = document.createElement('div');
            msg.className = 'loading-state';
            msg.textContent = `Could not load the debloat catalogue: ${err.message}`;
            list.appendChild(msg);
        }
    })();
});
