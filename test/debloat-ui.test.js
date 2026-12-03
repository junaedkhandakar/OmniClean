// Behavioural tests for the web edition's debloater panel.
//
// The static checks in debloat.test.js confirm the panel is wired up. These
// tests go further: they load the real public/debloat.js against a small DOM
// shim and drive the whole journey - load the catalogue, pick a preset,
// select a target, confirm, then watch the progress bar advance while the
// server streams its events.

'use strict';

const { test } = require('node:test');
const assert = require('node:assert/strict');

const { runDebloatUi, settle } = require('./helpers/dom-shim');

const CATALOGUE = {
    categories: [
        { id: 'privacy', name: 'Privacy & Suggested Content' },
        { id: 'startmenu', name: 'Start Menu & Search' }
    ],
    features: [
        { id: 'disable_telemetry', label: 'Disable Telemetry & Activity Tracking', category: 'privacy', requiresAdmin: true },
        { id: 'disable_edge_ads', label: 'Disable Edge Ads & Suggestions', category: 'privacy', requiresAdmin: true },
        { id: 'disable_start_recommended', label: 'Disable "Recommended" in Start Menu', category: 'startmenu', requiresAdmin: true }
    ],
    apps: [
        { id: 'Microsoft.BingWeather', label: 'Microsoft Weather', tier: 'safe' },
        { id: 'Microsoft.XboxApp', label: 'Xbox App', tier: 'recommended' },
        { id: 'Contoso.Player', label: 'Contoso Player', tier: 'thirdparty' }
    ]
};

// The server streams newline-delimited JSON. The chunks are split mid-line
// on purpose, so the client's buffering is exercised too.
const STREAM_CHUNKS = [
    '{"type":"start","total":3,"mode":"dr',
    'yrun"}\n{"type":"progress","step":1,"total":3,"label":"Disable Telemetry","status":"running"}\n',
    '{"type":"progress","step":1,"total":3,"label":"Disable Telemetry","status":"done","detail":"Would apply"}\n',
    '{"type":"item","kind":"feature","id":"disable_telemetry","label":"Disable Telemetry","status":"ok","message":"Would apply"}\n',
    '{"type":"progress","step":2,"total":3,"label":"Microsoft Weather","status":"done","detail":"Would remove"}\n',
    '{"type":"item","kind":"app","id":"Microsoft.BingWeather","label":"Microsoft Weather","status":"ok","message":"Would remove"}\n',
    '{"type":"progress","step":3,"total":3,"label":"Xbox App","status":"done","detail":"Would remove"}\n',
    '{"type":"item","kind":"app","id":"Microsoft.XboxApp","label":"Xbox App","status":"ok","message":"Would remove"}\n',
    '{"type":"done","success":true,"total":3,"applied":3,"failed":0,"skipped":0,"backup":null,"mode":"dryrun"}\n'
];

function setup(applyChunks = STREAM_CHUNKS) {
    return runDebloatUi({ catalogue: CATALOGUE, applyChunks });
}

test('the panel renders the catalogue grouped by category and app tier', async () => {
    const { document } = setup();
    await settle();

    const list = document.getElementById('debloat-list');
    const groups = list.findAll((node) => node.classList.contains('debloat-group'));
    const titles = groups
        .map((group) => group.find((node) => node.classList.contains('debloat-group-title')))
        .filter(Boolean)
        .map((node) => node.textContent);

    assert.deepEqual(titles, [
        'Privacy & Suggested Content',
        'Start Menu & Search',
        'Safe to Remove Apps',
        'Recommended Apps',
        'Third-Party Apps (installed by you)'
    ]);

    const items = list.findAll((node) => node.classList.contains('debloat-item'));
    assert.equal(items.length, 6, 'every feature and app must be listed');
});

test('the safe preset selects safe apps but never a third-party app', async () => {
    const { document } = setup();
    await settle();

    document.getElementById('btn-debloat-safe').dispatch('click');

    const selected = document.getElementById('debloat-list')
        .findAll((node) => node.classList.contains('debloat-item') && node.classList.contains('selected'))
        .map((node) => node.dataset.id);

    assert.ok(selected.includes('Microsoft.BingWeather'), 'a safe app must be selected');
    assert.ok(!selected.includes('Contoso.Player'), 'a third-party app must never be auto-selected');
    assert.equal(
        document.getElementById('debloat-selection-text').textContent,
        `${selected.length} selected`
    );
});

test('clicking a target toggles it and updates the selection count', async () => {
    const { document } = setup();
    await settle();

    const list = document.getElementById('debloat-list');
    const item = list
        .findAll((node) => node.classList.contains('debloat-item'))
        .find((node) => node.dataset.id === 'Microsoft.XboxApp');

    list.dispatch('click', { target: item });

    // The panel re-renders the list on every toggle, so the node has to be
    // looked up again rather than reusing the one that was clicked.
    const updated = list
        .findAll((node) => node.classList.contains('debloat-item'))
        .find((node) => node.dataset.id === 'Microsoft.XboxApp');

    assert.equal(updated.getAttribute('aria-checked'), 'true');
    assert.ok(
        list
            .findAll((node) => node.classList.contains('selected'))
            .some((node) => node.dataset.id === 'Microsoft.XboxApp'),
        'the clicked target must become selected'
    );
});

test('the run is blocked until the confirmation is accepted', async () => {
    const { document, calls } = setup();
    await new Promise((resolve) => setImmediate(resolve));

    document.getElementById('btn-debloat-safe').dispatch('click');
    document.getElementById('btn-debloat-run').dispatch('click');
    await settle();

    const overlay = document.getElementById('confirm-overlay');
    assert.equal(overlay.hidden, false, 'the confirmation must be shown');
    assert.match(
        document.getElementById('confirm-body').textContent,
        /Nothing is changed/,
        'a preview must say that nothing changes'
    );
    assert.equal(
        calls.filter((call) => call.url === '/api/debloat/apply').length,
        0,
        'nothing may be sent before the user confirms'
    );

    document.getElementById('confirm-cancel').dispatch('click');
    await settle();
    assert.equal(
        calls.filter((call) => call.url === '/api/debloat/apply').length,
        0,
        'cancelling must not start the run'
    );
});

test('the progress bar advances while the run streams and finishes with a summary', async () => {
    const { document, calls } = setup();
    await new Promise((resolve) => setImmediate(resolve));

    document.getElementById('btn-debloat-safe').dispatch('click');
    document.getElementById('btn-debloat-run').dispatch('click');
    await new Promise((resolve) => setImmediate(resolve));

    document.getElementById('confirm-accept').dispatch('click');

    // Let the whole stream drain.
    await settle();

    const applyCall = calls.find((call) => call.url === '/api/debloat/apply');
    assert.ok(applyCall, 'the apply endpoint must be called');
    const payload = JSON.parse(applyCall.options.body);
    assert.equal(payload.dryRun, true, 'the preview must be sent as a dry run');
    assert.ok(payload.features.length > 0, 'the selected tweaks must be sent');
    assert.ok(payload.apps.length > 0, 'the selected apps must be sent');

    const count = document.getElementById('debloat-progress-count');
    const label = document.getElementById('debloat-progress-label');
    const fill = document.getElementById('debloat-progress-fill');
    const summary = document.getElementById('debloat-progress-summary');

    assert.equal(count.textContent, '3 / 3', 'the counter must end on the total');
    assert.equal(label.textContent, 'Preview complete', 'the run must report completion');
    assert.equal(fill.style.width, '100%', 'the bar must be full');
    assert.equal(summary.textContent, '3 applied', 'the summary must count the applied targets');

    const rows = document.getElementById('debloat-progress-items').children;
    assert.equal(rows.length, 3, 'every item must be listed as it arrives');
    assert.match(rows[0].textContent, /Would apply/);
    assert.match(rows[1].textContent, /Would remove/);

    assert.match(
        document.getElementById('toast').textContent,
        /nothing was changed/i,
        'a preview must say that nothing was changed'
    );
});

test('a failed run is reported instead of silently finishing', async () => {
    const { document } = setup([
        '{"type":"start","total":1}\n',
        '{"type":"done","success":false,"total":1,"applied":0,"failed":1,"skipped":0,"error":"registry write refused"}\n'
    ]);
    await new Promise((resolve) => setImmediate(resolve));

    document.getElementById('btn-debloat-safe').dispatch('click');
    document.getElementById('btn-debloat-run').dispatch('click');
    await new Promise((resolve) => setImmediate(resolve));
    document.getElementById('confirm-accept').dispatch('click');
    await settle();

    assert.equal(
        document.getElementById('debloat-progress-label').textContent,
        'Debloat finished with errors'
    );
    assert.match(
        document.getElementById('debloat-progress-summary').textContent,
        /1 failed/
    );
    assert.match(document.getElementById('toast').textContent, /errors/i);
});
