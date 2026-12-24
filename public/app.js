// OmniClean web edition - client logic.
// Talks to the local Node backend (127.0.0.1 only) which in turn drives the
// PowerShell cleanup engine. Every destructive action is confirmed first and
// preview (dry run) mode is the default.
'use strict';

document.addEventListener('DOMContentLoaded', () => {
    // ---- DOM Elements ----
    const ringFill = document.getElementById('ring-fill');
    const gaugePercent = document.getElementById('gauge-percent');
    const gaugeRatio = document.getElementById('gauge-ratio');
    const statFree = document.getElementById('stat-free');
    const statUsed = document.getElementById('stat-used');
    const statTotal = document.getElementById('stat-total');
    const systemPill = document.getElementById('system-pill-text');
    const statusDot = document.getElementById('status-dot');

    const driveSelect = document.getElementById('drive-select');
    const driveMediaLabel = document.getElementById('drive-media-label');
    const driveCapacityTitle = document.getElementById('drive-capacity-title');

    const categoryList = document.getElementById('category-list');
    const selectedSizeText = document.getElementById('selected-size-text');
    const btnClean = document.getElementById('btn-clean');
    const btnScan = document.getElementById('btn-scan');
    const btnSelectSafe = document.getElementById('btn-select-safe');
    const btnSelectAll = document.getElementById('btn-select-all');
    const btnDeselectAll = document.getElementById('btn-deselect-all');
    const toggleDryRun = document.getElementById('toggle-dryrun');

    const toggleSchedule = document.getElementById('toggle-schedule');
    const scheduleVal = document.getElementById('schedule-val');

    const safetyMode = document.getElementById('safety-mode');
    const safetyAdmin = document.getElementById('safety-admin');
    const safetyNote = document.getElementById('safety-note');

    const cleanProgressPanel = document.getElementById('clean-progress');
    const cleanProgressLabel = document.getElementById('clean-progress-label');
    const cleanProgressCount = document.getElementById('clean-progress-count');
    const cleanProgressFill = document.getElementById('clean-progress-fill');
    const cleanProgressTrack = document.getElementById('clean-progress-bar-wrap');
    const cleanProgressDetail = document.getElementById('clean-progress-detail');
    const cleanProgressSummary = document.getElementById('clean-progress-summary');
    const cleanProgressItems = document.getElementById('clean-progress-items');
    const toast = document.getElementById('toast');

    const btnScanLarge = document.getElementById('btn-scan-large');
    const largeMinSize = document.getElementById('large-min-size');
    const largeStatus = document.getElementById('large-status');
    const largeResults = document.getElementById('large-results');
    const largeTypes = document.getElementById('large-types');
    const largeFiles = document.getElementById('large-files');

    const confirmOverlay = document.getElementById('confirm-overlay');
    const confirmBody = document.getElementById('confirm-body');
    const confirmList = document.getElementById('confirm-list');
    const confirmCancel = document.getElementById('confirm-cancel');
    const confirmAccept = document.getElementById('confirm-accept');

    const RING_CIRCUMFERENCE = 578; // 2 * PI * 92
    const STATUS_TIMEOUT_MS = 130 * 1000;
    const CLEAN_TIMEOUT_MS = 610 * 1000;
    const SCHEDULE_TIMEOUT_MS = 30 * 1000;
    const CLEAN_BTN_HTML = btnClean.innerHTML;
    const DRY_RUN_THRESHOLD_MB = 0.5;

    let currentCategories = [];
    let currentGroups = [];
    let selectedCategoryIds = new Set();
    let cleanInFlight = false;
    let toastTimer = null;

    // ---- small helpers ----

    function showToast(msg, kind = 'info') {
        toast.textContent = msg;
        toast.classList.remove('toast-error', 'toast-success');
        if (kind === 'error') toast.classList.add('toast-error');
        if (kind === 'success') toast.classList.add('toast-success');
        toast.classList.add('show');
        clearTimeout(toastTimer);
        toastTimer = setTimeout(() => toast.classList.remove('show'), 4000);
    }

    function resetCleanProgress(total, dryRun) {
        cleanProgressPanel.hidden = false;
        cleanProgressLabel.textContent = dryRun ? 'Preparing preview...' : 'Preparing cleanup...';
        cleanProgressCount.textContent = `0 / ${total}`;
        cleanProgressDetail.textContent = '';
        cleanProgressSummary.textContent = '';
        cleanProgressFill.className = 'progress-fill indeterminate';
        cleanProgressFill.style.width = '0%';
        cleanProgressTrack.setAttribute('aria-valuenow', '0');
        cleanProgressItems.innerHTML = '';
    }

    function setCleanProgressPercent(percent) {
        const safe = Math.max(0, Math.min(100, percent));
        cleanProgressFill.style.width = `${safe}%`;
        cleanProgressTrack.setAttribute('aria-valuenow', String(Math.round(safe)));
    }

    function addCleanProgressItem(event) {
        const li = document.createElement('li');
        li.className = 'progress-item';

        const icon = document.createElement('span');
        icon.className = `pi-icon pi-${event.status || 'ok'}`;
        icon.setAttribute('aria-hidden', 'true');
        if (event.status === 'ok') icon.textContent = '\u2713';
        else if (event.status === 'failed') icon.textContent = '\u2715';
        else icon.textContent = '\u2013';

        const label = document.createElement('span');
        label.className = 'pi-label';
        label.textContent = event.label || event.id || '';

        const msg = document.createElement('span');
        msg.className = 'pi-message';
        msg.textContent = event.message || '';

        li.appendChild(icon);
        li.appendChild(label);
        li.appendChild(msg);
        cleanProgressItems.appendChild(li);
        cleanProgressItems.scrollTop = cleanProgressItems.scrollHeight;
    }

    function setStatusDot(state) {
        statusDot.classList.remove('busy', 'error');
        if (state) statusDot.classList.add(state);
    }

    // fetch with a hard timeout so a hung backend never leaves the UI stuck.
    async function fetchJSON(url, options = {}, timeoutMs = 30000) {
        const controller = new AbortController();
        const timer = setTimeout(() => controller.abort(), timeoutMs);
        try {
            const res = await fetch(url, { ...options, signal: controller.signal });
            const text = await res.text();
            let data = {};
            try {
                data = text ? JSON.parse(text) : {};
            } catch {
                data = { error: 'Server returned an invalid response' };
            }
            return { ok: res.ok, status: res.status, data };
        } finally {
            clearTimeout(timer);
        }
    }

    function formatSize(mb) {
        if (!Number.isFinite(mb)) return '0.0 MB';
        return mb > 1024 ? `${(mb / 1024).toFixed(2)} GB` : `${mb.toFixed(1)} MB`;
    }

    function applyDisk(disk) {
        if (!disk) return;
        statFree.textContent = `${disk.freeGB} GB`;
        statUsed.textContent = `${disk.usedGB} GB`;
        statTotal.textContent = `${disk.totalGB} GB`;
        updateGauge(disk.percentFree, disk.freeGB, disk.totalGB);

        if (disk.drive) {
            driveCapacityTitle.textContent = `Drive ${disk.drive} Capacity`;
            driveMediaLabel.textContent = `Local Disk (${disk.drive})`;
        }
    }

    function setScheduleText(enabled) {
        scheduleVal.textContent = enabled ? 'Active (Every Sunday at 12:00 PM)' : 'Disabled';
        scheduleVal.style.color = enabled ? 'var(--status-success)' : 'var(--text-tertiary)';
    }

    function cleanHardwareText(s) {
        return (s || '')
            .replace(/\((R|TM)\)/gi, '')
            .replace(/\s*@\s*[\d.]+\s*GHz.*/i, '')
            .replace(/\s+/g, ' ')
            .trim();
    }

    function applySystem(system) {
        if (!system || !systemPill) return;
        const parts = [];
        const cpu = cleanHardwareText(system.cpu);
        const gpu = cleanHardwareText(system.gpu);
        if (cpu) parts.push(cpu);
        if (system.ramGB) parts.push(`${system.ramGB} GB RAM`);
        if (gpu) parts.push(gpu);
        else if (system.arch) parts.push(system.arch);
        if (parts.length > 0) systemPill.textContent = parts.join(' • ');
    }

    // ---- gauge ----
    function updateGauge(percent, freeGB, totalGB) {
        const safePercent = Number.isFinite(percent)
            ? Math.min(100, Math.max(0, percent))
            : 0;
        gaugePercent.textContent = `${safePercent}%`;
        gaugeRatio.textContent = `${freeGB} GB / ${totalGB} GB`;

        const offset = RING_CIRCUMFERENCE - (RING_CIRCUMFERENCE * (safePercent / 100));
        ringFill.style.strokeDashoffset = offset;

        if (safePercent < 15) {
            ringFill.style.stroke = 'var(--status-critical)';
        } else if (safePercent < 25) {
            ringFill.style.stroke = 'var(--status-caution)';
        } else {
            ringFill.style.stroke = 'var(--accent-default)';
        }
    }

    // ---- categories ----

    function buildCategoryItem(cat) {
        const isSelected = selectedCategoryIds.has(cat.id);
        const item = document.createElement('div');
        item.className = 'category-item' + (isSelected ? ' selected' : '');
        item.dataset.id = cat.id;
        item.setAttribute('role', 'checkbox');
        item.setAttribute('tabindex', '0');
        item.setAttribute('aria-checked', String(isSelected));

        const hasSize = cat.sizeMB > 0.1;
        // A target that was not detected on this machine is shown dimmed so
        // the user can tell "nothing to clean" from "not applicable here".
        const badgeClass = !cat.detected ? 'absent' : (hasSize ? 'has-data' : 'clean');

        const left = document.createElement('div');
        left.className = 'item-left';

        const checkbox = document.createElement('div');
        checkbox.className = 'custom-checkbox';
        checkbox.setAttribute('aria-hidden', 'true');
        checkbox.innerHTML = '<svg width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="3"><polyline points="20 6 9 17 4 12"/></svg>';

        const details = document.createElement('div');
        details.className = 'item-details';
        const h4 = document.createElement('h4');
        h4.textContent = cat.name;

        const tier = cat.tier || (cat.opt_in ? 'C' : 'B');
        const tierBadge = document.createElement('span');
        tierBadge.className = `tier-badge tier-${tier.toLowerCase()}`;
        tierBadge.textContent = tier === 'A' ? 'Tier A \u00b7 Safe' : (tier === 'C' ? 'Tier C \u00b7 Review' : 'Tier B \u00b7 Cache');
        h4.appendChild(tierBadge);

        const p = document.createElement('p');
        p.textContent = cat.desc;
        p.title = cat.desc;
        details.append(h4, p);

        left.append(checkbox, details);

        const right = document.createElement('div');
        right.className = 'item-right';
        const badge = document.createElement('span');
        badge.className = `size-badge ${badgeClass}`;
        badge.textContent = !cat.detected ? 'N/A' : (hasSize ? formatSize(cat.sizeMB) : 'Clean');
        right.appendChild(badge);

        item.append(left, right);
        return item;
    }

    // Renders the categories grouped by taxonomy group, so the list reads
    // as "System / Graphics / Browsers / Apps / Dev" instead of one flat
    // wall of entries.
    function renderCategories() {
        categoryList.innerHTML = '';

        if (currentCategories.length === 0) {
            const empty = document.createElement('div');
            empty.className = 'loading-state';
            empty.textContent = 'No categories detected.';
            categoryList.appendChild(empty);
            updateSelectedSummary();
            return;
        }

        const groups = currentGroups.length > 0
            ? currentGroups
            : [{ id: 'all', name: 'All targets', icon: '🧹', targets: currentCategories }];

        const fragment = document.createDocumentFragment();
        groups.forEach((group) => {
            const targets = group.targets || [];
            if (targets.length === 0) return;

            const header = document.createElement('div');
            header.className = 'category-group-header';

            const icon = document.createElement('span');
            icon.className = 'group-icon';
            icon.textContent = group.icon || '🧹';

            const name = document.createElement('span');
            name.className = 'group-name';
            name.textContent = group.name;

            const count = document.createElement('span');
            count.className = 'group-count';
            count.textContent = `${targets.length}`;

            header.append(icon, name, count);
            fragment.appendChild(header);

            targets.forEach((cat) => fragment.appendChild(buildCategoryItem(cat)));
        });

        categoryList.appendChild(fragment);
        updateSelectedSummary();
    }

    // Single delegated listener instead of rebinding every row on each toggle.
    categoryList.addEventListener('click', (event) => {
        const item = event.target.closest('.category-item');
        if (!item || !item.dataset.id) return;
        toggleCategory(item.dataset.id);
    });

    // Keyboard support for the checkbox-style rows.
    categoryList.addEventListener('keydown', (event) => {
        if (event.key !== ' ' && event.key !== 'Enter') return;
        const item = event.target.closest('.category-item');
        if (!item || !item.dataset.id) return;
        event.preventDefault();
        toggleCategory(item.dataset.id);
    });

    function toggleCategory(id) {
        if (selectedCategoryIds.has(id)) {
            selectedCategoryIds.delete(id);
        } else {
            selectedCategoryIds.add(id);
        }
        const item = categoryList.querySelector(`.category-item[data-id="${CSS.escape(id)}"]`);
        if (item) {
            const nowSelected = selectedCategoryIds.has(id);
            item.classList.toggle('selected', nowSelected);
            item.setAttribute('aria-checked', String(nowSelected));
        }
        updateSelectedSummary();
    }

    function updateSelectedSummary() {
        let totalMB = 0;
        currentCategories.forEach((cat) => {
            if (selectedCategoryIds.has(cat.id)) {
                totalMB += (cat.sizeMB || 0);
            }
        });

        selectedSizeText.textContent = formatSize(totalMB);

        const dryRun = toggleDryRun.checked;
        btnClean.disabled = cleanInFlight || selectedCategoryIds.size === 0;
        btnClean.innerHTML = dryRun ? CLEAN_BTN_HTML : CLEAN_BTN_HTML.replace('Preview Cleanup', 'Clean Selected Storage');
        updateSafetyPanel();
    }

    function updateSafetyPanel() {
        const dryRun = toggleDryRun.checked;
        safetyMode.textContent = dryRun ? 'Preview (dry run)' : 'Live deletion';
        safetyMode.className = 'safety-value ' + (dryRun ? 'preview' : 'live');
        safetyNote.textContent = dryRun
            ? 'Preview mode never deletes anything. It only reports what a real run would remove.'
            : 'Live mode permanently deletes the selected caches. Browsers stay signed in - passwords, cookies and history are never touched.';
    }

    btnSelectSafe.addEventListener('click', () => {
        selectedCategoryIds.clear();
        currentCategories.forEach((c) => {
            const tier = c.tier || (c.opt_in ? 'C' : 'B');
            if (tier === 'A' && c.detected) selectedCategoryIds.add(c.id);
        });
        renderCategories();
    });

    btnSelectAll.addEventListener('click', () => {
        selectedCategoryIds = new Set(
            currentCategories.filter((c) => c.detected).map((c) => c.id)
        );
        renderCategories();
    });

    btnDeselectAll.addEventListener('click', () => {
        selectedCategoryIds.clear();
        renderCategories();
    });

    toggleDryRun.addEventListener('change', () => {
        updateSelectedSummary();
    });

    // ---- deep storage analysis -------------------------------------------

    function renderLargeResults(data) {
        largeTypes.innerHTML = '';
        largeFiles.innerHTML = '';

        const types = Array.isArray(data.types) ? data.types : [];
        if (types.length === 0) {
            const empty = document.createElement('div');
            empty.className = 'empty-hint';
            empty.textContent = 'No files above the selected size were found.';
            largeTypes.appendChild(empty);
        } else {
            const max = types[0].sizeMB || 1;
            types.forEach((t) => {
                const row = document.createElement('div');
                row.className = 'type-row';

                const label = document.createElement('span');
                label.className = 'type-label';
                label.textContent = t.ext;

                const bar = document.createElement('span');
                bar.className = 'type-bar';
                const fill = document.createElement('span');
                fill.className = 'type-bar-fill';
                fill.style.width = `${Math.max(3, Math.round((t.sizeMB / max) * 100))}%`;
                bar.appendChild(fill);

                const size = document.createElement('span');
                size.className = 'type-size';
                size.textContent = formatSize(t.sizeMB);

                row.append(label, bar, size);
                largeTypes.appendChild(row);
            });
        }

        const files = Array.isArray(data.files) ? data.files : [];
        if (files.length === 0) {
            const empty = document.createElement('div');
            empty.className = 'empty-hint';
            empty.textContent = 'No large files found.';
            largeFiles.appendChild(empty);
        } else {
            files.slice(0, 60).forEach((f) => {
                const row = document.createElement('div');
                row.className = 'large-file-row';
                row.title = f.path;

                const name = document.createElement('span');
                name.className = 'large-file-name';
                name.textContent = f.name;

                const path = document.createElement('span');
                path.className = 'large-file-path';
                path.textContent = f.path;

                const size = document.createElement('span');
                size.className = 'large-file-size';
                size.textContent = formatSize(f.sizeMB);

                row.append(name, path, size);
                largeFiles.appendChild(row);
            });
        }

        largeResults.hidden = false;
    }

    btnScanLarge.addEventListener('click', async () => {
        const minSize = Number(largeMinSize.value) || 100;
        btnScanLarge.disabled = true;
        largeResults.hidden = true;
        largeStatus.textContent = `Deep-scanning ${driveSelect.value || 'C:'} for files above ${minSize} MB. This walks the whole volume and can take a few minutes...`;
        largeStatus.className = 'analysis-status running';
        setStatusDot('busy');

        try {
            const drive = encodeURIComponent(driveSelect.value || 'C:');
            const { ok, status, data } = await fetchJSON(
                `/api/largefiles?drive=${drive}&minSizeMB=${minSize}&top=200`,
                {},
                30 * 60 * 1000
            );

            if (!ok) {
                largeStatus.textContent = `Scan failed (${status}): ${data.error || 'unknown error'}`;
                largeStatus.className = 'analysis-status error';
                showToast('Deep scan failed.', 'error');
                return;
            }

            const totalMB = (data.types || []).reduce((sum, t) => sum + (t.sizeMB || 0), 0);
            largeStatus.textContent = `Scanned ${Number(data.scannedFiles).toLocaleString()} files in ${Number(data.scannedDirs).toLocaleString()} folders. Found ${data.totalFound} files above ${minSize} MB (${formatSize(totalMB)} across all types).`;
            largeStatus.className = 'analysis-status done';

            renderLargeResults(data);
        } catch (err) {
            const reason = err.name === 'AbortError' ? 'timed out' : err.message;
            largeStatus.textContent = `Scan failed: ${reason}`;
            largeStatus.className = 'analysis-status error';
            showToast('Deep scan failed.', 'error');
        } finally {
            btnScanLarge.disabled = false;
            setStatusDot('');
        }
    });

    // ---- confirmation dialog ----

    function openConfirmDialog({ title, body, items, acceptLabel }) {
        document.getElementById('confirm-title').textContent = title;
        confirmBody.textContent = body;
        confirmList.innerHTML = '';
        items.forEach((item) => {
            const li = document.createElement('li');
            const name = document.createElement('span');
            name.className = 'confirm-name';
            name.textContent = item.name;
            const size = document.createElement('span');
            size.className = 'confirm-size';
            size.textContent = item.size;
            li.append(name, size);
            confirmList.appendChild(li);
        });
        confirmAccept.textContent = acceptLabel;
        confirmOverlay.hidden = false;
        confirmAccept.focus();
    }

    function closeConfirmDialog() {
        confirmOverlay.hidden = true;
    }

    confirmCancel.addEventListener('click', closeConfirmDialog);
    confirmOverlay.addEventListener('click', (event) => {
        if (event.target === confirmOverlay) closeConfirmDialog();
    });
    document.addEventListener('keydown', (event) => {
        if (event.key === 'Escape' && !confirmOverlay.hidden) closeConfirmDialog();
    });

    // ---- status ----

    async function fetchStatus({ silent = false } = {}) {
        if (!silent) {
            setStatusDot('busy');
        }
        btnScan.disabled = true;
        try {
            const drive = driveSelect.value ? `?drive=${encodeURIComponent(driveSelect.value)}` : '';
            const { ok, status, data } = await fetchJSON(`/api/status${drive}`, {}, STATUS_TIMEOUT_MS);

            if (!ok) {
                setStatusDot('error');
                if (!silent) {
                    showToast(
                        status === 403
                            ? 'Access denied - open the app via Launch.bat.'
                            : `Scan failed (${status}).`,
                        'error'
                    );
                }
                return;
            }

            applyDisk(data.disk);
            applySystem(data.system);
            populateDrives(data.drives, data.disk ? data.disk.drive : null);

            if (typeof data.isAdmin === 'boolean') {
                safetyAdmin.textContent = data.isAdmin ? 'Administrator' : 'Standard user';
                safetyAdmin.className = 'safety-value ' + (data.isAdmin ? 'live' : '');
            }

            if (data.categories) {
                currentCategories = data.categories;
                currentGroups = Array.isArray(data.groups) ? data.groups : [];
                // Keep the user's manual selection across rescans: only add
                // newly detected Tier A/B junk, never auto-select Tier C (opt_in).
                const detected = currentCategories
                    .filter((c) => c.detected && !c.opt_in && c.tier !== 'C' && c.sizeMB > DRY_RUN_THRESHOLD_MB)
                    .map((c) => c.id);
                detected.forEach((id) => selectedCategoryIds.add(id));
                renderCategories();
            }

            if (data.scheduledTask) {
                toggleSchedule.checked = data.scheduledTask.enabled;
                setScheduleText(data.scheduledTask.enabled);
            }

            setStatusDot('');
        } catch {
            setStatusDot('error');
            if (!silent) showToast('Failed to connect to optimizer service.', 'error');
        } finally {
            btnScan.disabled = false;
        }
    }

    btnScan.addEventListener('click', () => fetchStatus());

    // ---- drive picker ----

    function populateDrives(drives, activeDrive) {
        if (!Array.isArray(drives) || drives.length === 0) return;
        // Rebuild only when the list actually changed, so the current
        // selection is never reset by a background refresh.
        const signature = drives.map((d) => d.id).join(',');
        if (driveSelect.dataset.signature === signature) {
            if (activeDrive) driveSelect.value = activeDrive;
            return;
        }
        driveSelect.dataset.signature = signature;
        driveSelect.innerHTML = '';
        drives.forEach((d) => {
            const opt = document.createElement('option');
            opt.value = d.id;
            opt.textContent = d.label || d.id;
            driveSelect.appendChild(opt);
        });
        if (activeDrive) driveSelect.value = activeDrive;
        if (!driveSelect.value && driveSelect.options.length > 0) {
            driveSelect.value = driveSelect.options[0].value;
        }
    }

    driveSelect.addEventListener('change', () => {
        fetchStatus();
    });

    // ---- clean ----

    async function runClean(dryRun) {
        const categories = currentCategories.filter((c) => selectedCategoryIds.has(c.id));
        const totalMB = categories.reduce((sum, c) => sum + (c.sizeMB || 0), 0);

        const openDialog = () => new Promise((resolve) => {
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

            openConfirmDialog({
                title: dryRun ? 'Preview cleanup' : 'Confirm permanent deletion',
                body: dryRun
                    ? `Preview ${categories.length} target(s) and report what a live run would remove (${formatSize(totalMB)}). Nothing is deleted.`
                    : `Permanently delete ${categories.length} target(s) (about ${formatSize(totalMB)}). Browsers stay signed in - passwords, cookies and history are never touched.`,
                items: categories.map((c) => ({ name: c.name, size: formatSize(c.sizeMB || 0) })),
                acceptLabel: dryRun ? 'Run preview' : 'Delete now'
            });
        });

        const confirmed = await openDialog();
        if (!confirmed) {
            return;
        }

        cleanInFlight = true;
        btnClean.disabled = true;
        btnClean.innerHTML = '<div class="spinner" style="width:18px;height:18px;border-width:2px;"></div> <span>Working...</span>';
        setStatusDot('busy');
        resetCleanProgress(categories.length, dryRun);

        const controller = new AbortController();
        const timer = setTimeout(() => controller.abort(), CLEAN_TIMEOUT_MS);

        try {
            const response = await fetch('/api/clean/stream', {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({
                    categories: Array.from(selectedCategoryIds),
                    dryRun,
                    drive: driveSelect.value || 'C:'
                }),
                signal: controller.signal
            });

            if (response.status === 409) {
                cleanProgressFill.className = 'progress-fill failed';
                cleanProgressLabel.textContent = 'Another cleanup is already running';
                showToast('A cleanup is already running.', 'error');
                return;
            }

            if (!response.ok || !response.body) {
                let errMsg = `Request failed (${response.status})`;
                try {
                    const data = await response.json();
                    if (data && data.error) errMsg = data.error;
                } catch { /* ignore */ }
                cleanProgressFill.className = 'progress-fill failed';
                cleanProgressLabel.textContent = 'Cleanup failed';
                cleanProgressDetail.textContent = errMsg;
                showToast('Cleanup request failed.', 'error');
                return;
            }

            const reader = response.body.getReader();
            const decoder = new TextDecoder();
            let buffer = '';
            let doneEvent = null;

            const handleEvent = (event) => {
                if (!event || typeof event.type !== 'string') return;
                switch (event.type) {
                    case 'start':
                        cleanProgressCount.textContent = `0 / ${event.total}`;
                        cleanProgressFill.className = 'progress-fill indeterminate';
                        cleanProgressLabel.textContent = dryRun ? 'Preparing preview...' : 'Preparing cleanup...';
                        break;
                    case 'progress': {
                        const total = event.total || 1;
                        const percent = (event.step / total) * 100;
                        cleanProgressLabel.textContent = event.label || '';
                        cleanProgressCount.textContent = `${event.step} / ${total}`;
                        if (event.status === 'running') {
                            cleanProgressFill.className = 'progress-fill indeterminate';
                            setCleanProgressPercent(percent);
                        } else {
                            cleanProgressFill.className = 'progress-fill';
                            setCleanProgressPercent(percent);
                        }
                        cleanProgressDetail.textContent = event.detail || '';
                        break;
                    }
                    case 'item':
                        addCleanProgressItem(event);
                        break;
                    case 'done': {
                        doneEvent = event;
                        cleanProgressFill.className = 'progress-fill' + (event.success ? ' done' : ' failed');
                        setCleanProgressPercent(100);
                        cleanProgressLabel.textContent = event.success
                            ? (event.dryRun ? 'Preview complete' : 'Cleanup complete')
                            : 'Cleanup finished with errors';
                        if (event.total) {
                            cleanProgressCount.textContent = `${event.total} / ${event.total}`;
                        }
                        if (event.dryRun) {
                            cleanProgressSummary.textContent = `${event.processed || 0} checked`;
                            cleanProgressDetail.textContent = 'No files were modified.';
                        } else {
                            const freedText = formatSize(event.freedMB || 0);
                            cleanProgressSummary.textContent = event.failed
                                ? `${freedText} freed, ${event.failed} failed`
                                : `${freedText} freed`;
                            cleanProgressDetail.textContent = event.error || 'Selected caches cleaned.';
                        }
                        if (event.disk) applyDisk(event.disk);
                        break;
                    }
                }
            };

            while (true) {
                const { value, done } = await reader.read();
                if (done) break;
                buffer += decoder.decode(value, { stream: true });
                const lines = buffer.split(/\r?\n/);
                buffer = lines.pop() ?? '';
                for (const line of lines) {
                    const trimmed = line.trim();
                    if (!trimmed) continue;
                    try { handleEvent(JSON.parse(trimmed)); } catch { /* skip malformed line */ }
                }
            }
            if (buffer.trim()) {
                try { handleEvent(JSON.parse(buffer.trim())); } catch { /* skip */ }
            }

            if (doneEvent && doneEvent.success) {
                showToast(
                    doneEvent.dryRun
                        ? 'Preview finished - nothing was deleted.'
                        : 'Cleanup completed successfully!',
                    'success'
                );
            } else {
                showToast('Cleanup finished with errors.', 'error');
            }
        } catch (err) {
            const reason = err.name === 'AbortError' ? 'timed out' : err.message;
            cleanProgressFill.className = 'progress-fill failed';
            cleanProgressLabel.textContent = 'Cleanup failed';
            cleanProgressDetail.textContent = reason;
            showToast('Cleanup encountered an error.', 'error');
        } finally {
            clearTimeout(timer);
            cleanInFlight = false;
            btnClean.innerHTML = CLEAN_BTN_HTML;
            updateSelectedSummary();
            setStatusDot('');
            setTimeout(() => fetchStatus({ silent: true }), 1000);
        }
    }

    btnClean.addEventListener('click', () => {
        if (cleanInFlight || selectedCategoryIds.size === 0) return;
        runClean(toggleDryRun.checked);
    });

    // ---- schedule ----

    toggleSchedule.addEventListener('change', async () => {
        const isEnabled = toggleSchedule.checked;
        scheduleVal.textContent = isEnabled ? 'Enabling...' : 'Disabling...';

        try {
            const { ok, data } = await fetchJSON('/api/schedule', {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({ enable: isEnabled })
            }, SCHEDULE_TIMEOUT_MS);

            if (!ok || !data.success) {
                throw new Error(data.error || 'request failed');
            }

            setScheduleText(isEnabled);
            showToast(
                isEnabled ? 'Auto-Clean scheduled every Sunday at 12:00 PM!' : 'Auto-Clean schedule removed.',
                'success'
            );
        } catch (err) {
            toggleSchedule.checked = !isEnabled;
            scheduleVal.textContent = 'Error updating schedule';
            scheduleVal.style.color = 'var(--status-critical)';
            showToast(`Could not update the schedule: ${err.message}`, 'error');
        }
    });

    // ---- initial load ----
    updateSafetyPanel();
    fetchStatus();
});
