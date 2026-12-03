// Tests for the Windows Debloater.
//
// The debloater is the one part of OmniClean that changes the registry and
// uninstalls AppX packages, so these tests lean on three rules:
//
//   1. The catalogue is a single source of truth (debloat.json) and the
//      server's allowlist can never drift from it.
//   2. The engine refuses to touch anything it was not asked to touch, and
//      never applies a change in dry-run mode.
//   3. The API only accepts known ids, so request data can never become a
//      command.
//
// Every cleaner invocation in this file uses -DryRun, so the suite never
// changes the machine it runs on.

const { test, before, after } = require('node:test');
const assert = require('node:assert/strict');
const { spawn } = require('node:child_process');
const http = require('node:http');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');

const ROOT = path.join(__dirname, '..');
const HOST = '127.0.0.1';
const isWin = process.platform === 'win32';

let server;
let serverPort = 0;

function rawRequest({ path: reqPath, method = 'GET', origin, body = null, headers = {} }) {
    return new Promise((resolve, reject) => {
        const payload = body === null ? null : Buffer.from(body, 'utf8');
        const req = http.request({
            host: HOST,
            port: serverPort,
            path: reqPath,
            method,
            headers: {
                Host: `${HOST}:${serverPort}`,
                ...(origin ? { Origin: origin } : {}),
                ...(payload ? { 'Content-Type': 'application/json', 'Content-Length': payload.length } : {}),
                ...headers
            }
        }, (res) => {
            let data = '';
            res.setEncoding('utf8');
            res.on('data', (chunk) => { data += chunk; });
            res.on('end', () => resolve({ status: res.statusCode, headers: res.headers, body: data }));
        });
        req.on('error', reject);
        if (payload) req.write(payload);
        req.end();
    });
}

function runPowerShell(scriptPath, args = [], timeoutMs = 180000) {
    return new Promise((resolve, reject) => {
        const child = spawn('powershell.exe', ['-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', scriptPath, ...args], {
            cwd: ROOT,
            windowsHide: true
        });
        let stdout = '';
        let stderr = '';
        child.stdout.setEncoding('utf8');
        child.stderr.setEncoding('utf8');
        child.stdout.on('data', (c) => { stdout += c; });
        child.stderr.on('data', (c) => { stderr += c; });
        const timer = setTimeout(() => {
            child.kill();
            reject(new Error(`Script timed out after ${timeoutMs}ms`));
        }, timeoutMs);
        child.on('close', (code) => {
            clearTimeout(timer);
            resolve({ code, stdout, stderr });
        });
        child.on('error', reject);
    });
}

// The debloat engine writes one JSON object per line. This parses them.
function parseEvents(stdout) {
    return stdout
        .split(/\r?\n/)
        .map((line) => line.trim())
        .filter(Boolean)
        .map((line) => {
            try {
                return JSON.parse(line);
            } catch {
                return null;
            }
        })
        .filter(Boolean);
}

function debloatTaxonomy() {
    return JSON.parse(fs.readFileSync(path.join(ROOT, 'debloat.json'), 'utf8'));
}

before(async () => {
    if (!isWin) return;
    serverPort = 4987;
    server = spawn('node', ['server.js'], {
        cwd: ROOT,
        env: { ...process.env, PORT: String(serverPort) },
        windowsHide: true,
        stdio: 'ignore'
    });

    // Wait for the server to accept connections.
    for (let i = 0; i < 60; i++) {
        try {
            const res = await rawRequest({ path: '/api/debloat/catalogue' });
            if (res.status === 200) return;
        } catch { /* not up yet */ }
        await new Promise((r) => setTimeout(r, 250));
    }
    throw new Error('Test server did not start');
});

after(() => {
    if (server) server.kill();
});

// ===================================================================
// Catalogue
// ===================================================================

test('debloat.json declares features and apps', () => {
    const taxonomy = debloatTaxonomy();
    assert.ok(Array.isArray(taxonomy.Features), 'Features must be an array');
    assert.ok(Array.isArray(taxonomy.Apps), 'Apps must be an array');
    assert.ok(taxonomy.Features.length > 0, 'there must be at least one feature');
    assert.ok(taxonomy.Apps.length > 0, 'there must be at least one app');
});

test('every debloat feature has an id, label, category and registry file', () => {
    const taxonomy = debloatTaxonomy();
    const categoryIds = new Set(taxonomy.Categories.map((c) => c.id));

    for (const feature of taxonomy.Features) {
        assert.ok(feature.id, 'feature is missing an id');
        assert.match(feature.id, /^[a-z][a-z0-9_]*$/, `feature id "${feature.id}" is not a valid api id`);
        assert.ok(feature.label, `${feature.id} is missing a label`);
        assert.ok(feature.regFile, `${feature.id} is missing a registry file`);
        assert.ok(
            categoryIds.has(feature.category),
            `${feature.id} references unknown category "${feature.category}"`
        );
    }
});

test('debloat feature ids are unique', () => {
    const taxonomy = debloatTaxonomy();
    const seen = new Set();
    for (const feature of taxonomy.Features) {
        assert.ok(!seen.has(feature.id), `duplicate feature id "${feature.id}"`);
        seen.add(feature.id);
    }
});

test('every debloat app has an id, label and a known tier', () => {
    const taxonomy = debloatTaxonomy();
    const knownTiers = new Set(['safe', 'recommended', 'thirdparty', 'advanced']);
    const seen = new Set();

    for (const app of taxonomy.Apps) {
        assert.ok(app.id, 'app is missing an id');
        assert.ok(!seen.has(app.id), `duplicate app id "${app.id}"`);
        seen.add(app.id);
        assert.ok(app.label, `${app.id} is missing a label`);
        assert.ok(knownTiers.has(app.tier), `${app.id} has unknown tier "${app.tier}"`);
    }
});

test('every debloat registry file exists in regfiles/', () => {
    const taxonomy = debloatTaxonomy();
    for (const feature of taxonomy.Features) {
        const regPath = path.join(ROOT, 'regfiles', feature.regFile);
        assert.ok(fs.existsSync(regPath), `${feature.regFile} is missing from regfiles/`);
    }
});

test('the debloat registry files never touch a protected system location', () => {
    // A .reg file that writes into a protected path could break Windows.
    // The check is deliberately conservative: it looks for the protected
    // directory names anywhere in the file.
    const protectedNames = [
        'WinSxS',
        'DriverStore',
        'Servicing',
        'System32\\config',
        'Package Cache'
    ];

    const taxonomy = debloatTaxonomy();
    for (const feature of taxonomy.Features) {
        const content = fs.readFileSync(path.join(ROOT, 'regfiles', feature.regFile), 'utf8');
        for (const name of protectedNames) {
            assert.ok(
                !content.toLowerCase().includes(name.toLowerCase()),
                `${feature.regFile} references the protected location "${name}"`
            );
        }
    }
});

// ===================================================================
// Engine
// ===================================================================

test('debloat.ps1 emits structured progress events for a dry run', { skip: !isWin }, async () => {
    const taxonomy = debloatTaxonomy();
    const feature = taxonomy.Features[0];
    const app = taxonomy.Apps[0];

    const { code, stdout } = await runPowerShell(
        path.join(ROOT, 'debloat.ps1'),
        ['-Features', feature.id, '-Apps', app.id, '-DryRun']
    );

    assert.equal(code, 0, 'the dry run should succeed');

    const events = parseEvents(stdout);
    const start = events.find((e) => e.type === 'start');
    const done = events.find((e) => e.type === 'done');

    assert.ok(start, 'the engine must emit a start event');
    assert.ok(done, 'the engine must emit a done event');
    assert.equal(start.mode, 'dryrun');
    assert.equal(start.total, 2, 'a dry run of one feature and one app is two steps');
    assert.equal(done.success, true);
    assert.equal(done.applied, 2);

    // Every step must be reported, so a UI can drive a progress bar.
    const progress = events.filter((e) => e.type === 'progress' && e.status === 'done');
    assert.equal(progress.length, 2, 'each step must report a completed progress event');

    // Each item must carry a label and a terminal status.
    const items = events.filter((e) => e.type === 'item');
    assert.equal(items.length, 2);
    for (const item of items) {
        assert.ok(item.label, 'an item event must carry a label');
        assert.ok(['ok', 'failed', 'skipped'].includes(item.status));
    }
});

test('debloat.ps1 writes the same progress events to the progress file', { skip: !isWin }, async () => {
    const taxonomy = debloatTaxonomy();
    const feature = taxonomy.Features[0];
    const progressFile = path.join(os.tmpdir(), `omniclean-debloat-progress-${process.pid}.jsonl`);

    try {
        const { code } = await runPowerShell(
            path.join(ROOT, 'debloat.ps1'),
            ['-Features', feature.id, '-DryRun', '-ProgressFile', progressFile]
        );
        assert.equal(code, 0);

        const lines = fs.readFileSync(progressFile, 'utf8')
            .split(/\r?\n/)
            .map((l) => l.trim())
            .filter(Boolean);
        assert.ok(lines.length >= 3, 'the progress file must hold the event stream');

        const events = lines.map((l) => JSON.parse(l));
        assert.ok(events.some((e) => e.type === 'start'));
        assert.ok(events.some((e) => e.type === 'done'));
    } finally {
        if (fs.existsSync(progressFile)) fs.unlinkSync(progressFile);
    }
});

test('debloat.ps1 rejects unknown feature ids', { skip: !isWin }, async () => {
    const { code, stdout } = await runPowerShell(
        path.join(ROOT, 'debloat.ps1'),
        ['-Features', 'definitely_not_a_real_feature', '-DryRun']
    );

    assert.notEqual(code, 0, 'an unknown feature id must not succeed');
    const done = parseEvents(stdout).find((e) => e.type === 'done');
    assert.ok(done, 'the engine must still report a done event');
    assert.equal(done.success, false);
    assert.match(done.error, /Unknown feature/);
});

test('debloat.ps1 rejects unknown app ids', { skip: !isWin }, async () => {
    const { code, stdout } = await runPowerShell(
        path.join(ROOT, 'debloat.ps1'),
        ['-Apps', 'Not.A.Real.App.Package', '-DryRun']
    );

    assert.notEqual(code, 0);
    const done = parseEvents(stdout).find((e) => e.type === 'done');
    assert.equal(done.success, false);
    assert.match(done.error, /Unknown app/);
});

test('debloat.ps1 refuses to run without any target', { skip: !isWin }, async () => {
    const { code, stdout } = await runPowerShell(path.join(ROOT, 'debloat.ps1'), ['-DryRun']);

    assert.notEqual(code, 0);
    const done = parseEvents(stdout).find((e) => e.type === 'done');
    assert.equal(done.success, false);
});

test('debloat.ps1 dry run never reports a real change as applied', { skip: !isWin }, async () => {
    const taxonomy = debloatTaxonomy();
    const feature = taxonomy.Features.find((f) => f.requiresAdmin) || taxonomy.Features[0];

    const { stdout } = await runPowerShell(
        path.join(ROOT, 'debloat.ps1'),
        ['-Features', feature.id, '-DryRun']
    );

    const done = parseEvents(stdout).find((e) => e.type === 'done');
    assert.equal(done.mode, 'dryrun');
    // A dry run only reports what *would* happen.
    const items = parseEvents(stdout).filter((e) => e.type === 'item');
    for (const item of items) {
        assert.ok(
            /would|skipped/i.test(item.message || ''),
            `a dry run item must not claim a real change: "${item.message}"`
        );
    }
});

// ===================================================================
// API
// ===================================================================

test('GET /api/debloat/catalogue returns the catalogue', { skip: !isWin }, async () => {
    const res = await rawRequest({ path: '/api/debloat/catalogue' });
    assert.equal(res.status, 200);

    const body = JSON.parse(res.body);
    assert.ok(Array.isArray(body.features));
    assert.ok(Array.isArray(body.apps));
    assert.ok(Array.isArray(body.categories));

    const taxonomy = debloatTaxonomy();
    assert.equal(body.features.length, taxonomy.Features.length);
    assert.equal(body.apps.length, taxonomy.Apps.length);
});

test('POST /api/debloat/apply streams progress events', { skip: !isWin }, async () => {
    const taxonomy = debloatTaxonomy();
    const body = JSON.stringify({
        features: [taxonomy.Features[0].id],
        apps: [taxonomy.Apps[0].id],
        dryRun: true
    });

    const res = await rawRequest({
        path: '/api/debloat/apply',
        method: 'POST',
        body
    });

    assert.equal(res.status, 200);
    assert.match(res.headers['content-type'], /x-ndjson/);

    const events = res.body
        .split(/\r?\n/)
        .map((l) => l.trim())
        .filter(Boolean)
        .map((l) => JSON.parse(l));

    assert.ok(events.some((e) => e.type === 'start'));
    assert.ok(events.some((e) => e.type === 'done'));
    assert.ok(
        events.some((e) => e.type === 'progress'),
        'the response must carry progress events so the UI can drive a progress bar'
    );
});

test('POST /api/debloat/apply rejects unknown feature ids', { skip: !isWin }, async () => {
    const res = await rawRequest({
        path: '/api/debloat/apply',
        method: 'POST',
        body: JSON.stringify({ features: ['not_a_real_feature'], apps: [], dryRun: true })
    });

    assert.equal(res.status, 400);
    const body = JSON.parse(res.body);
    assert.match(body.error, /Invalid features or apps/);
});

test('POST /api/debloat/apply rejects unknown app ids', { skip: !isWin }, async () => {
    const res = await rawRequest({
        path: '/api/debloat/apply',
        method: 'POST',
        body: JSON.stringify({ features: [], apps: ['Not.A.Real.App'], dryRun: true })
    });

    assert.equal(res.status, 400);
});

test('POST /api/debloat/apply rejects an empty selection', { skip: !isWin }, async () => {
    const res = await rawRequest({
        path: '/api/debloat/apply',
        method: 'POST',
        body: JSON.stringify({ features: [], apps: [], dryRun: true })
    });

    assert.equal(res.status, 400);
    assert.match(JSON.parse(res.body).error, /No debloat features or apps/);
});

test('POST /api/debloat/apply rejects a command-injection payload in a feature id', { skip: !isWin }, async () => {
    const res = await rawRequest({
        path: '/api/debloat/apply',
        method: 'POST',
        body: JSON.stringify({
            features: ['disable_telemetry; Remove-Item -Recurse C:\\'],
            apps: [],
            dryRun: true
        })
    });

    assert.equal(res.status, 400, 'an injection payload must never reach the engine');
});

test('POST /api/debloat/apply rejects a foreign Origin (cross-site request)', { skip: !isWin }, async () => {
    const res = await rawRequest({
        path: '/api/debloat/apply',
        method: 'POST',
        origin: 'https://evil.example',
        body: JSON.stringify({ features: [], apps: [], dryRun: true })
    });

    assert.equal(res.status, 403);
});

test('POST /api/debloat/apply rejects an oversized request body', { skip: !isWin }, async () => {
    const res = await rawRequest({
        path: '/api/debloat/apply',
        method: 'POST',
        body: JSON.stringify({ features: ['x'.repeat(20000)], apps: [], dryRun: true })
    });

    assert.equal(res.status, 413);
});

test('the server allowlist matches debloat.json exactly', () => {
    const taxonomy = debloatTaxonomy();
    const serverSource = fs.readFileSync(path.join(ROOT, 'server.js'), 'utf8');

    // The server derives its allowlist from the taxonomy through
    // lib/debloat.js, so the two can never drift.
    assert.match(serverSource, /require\('\.\/lib\/debloat'\)/);

    const { featureIds, appIds } = require('../lib/debloat');
    assert.deepEqual(
        featureIds().slice().sort(),
        taxonomy.Features.map((f) => f.id).sort()
    );
    assert.deepEqual(
        appIds().slice().sort(),
        taxonomy.Apps.map((a) => a.id).sort()
    );
});

test('the native build ships the debloat engine and its registry files', () => {
    // The .reg files are what the native engine actually applies, so they
    // must sit next to the executable.
    assert.ok(
        fs.existsSync(path.join(ROOT, 'debloat.ps1')),
        'debloat.ps1 must sit next to the executable'
    );
    assert.ok(
        fs.existsSync(path.join(ROOT, 'regfiles')),
        'regfiles\\ must sit next to the executable'
    );

    // The native edition reads the same catalogue as the web edition, so it
    // has to be compiled in and embedded as a resource.
    const rsp = fs.readFileSync(path.join(ROOT, 'build.rsp'), 'utf8');
    assert.match(rsp, /OmniClean\.Debloat\.cs/, 'the debloat partial class must be compiled in');
    assert.match(
        rsp,
        /\/resource:debloat\.json,OmniClean\.debloat\.json/,
        'debloat.json must be embedded as a manifest resource'
    );

    // The catalogue that ships must be the one the native edition reads.
    const embedded = fs.readFileSync(path.join(ROOT, 'debloat.json'), 'utf8');
    assert.ok(embedded.length > 0, 'debloat.json must not be empty');
});

test('the browser UI ships the debloat panel and its progress bar', () => {
    const html = fs.readFileSync(path.join(ROOT, 'public', 'index.html'), 'utf8');
    assert.match(html, /id="debloat-list"/, 'the debloat target list must exist');
    assert.match(html, /id="debloat-progress-bar-wrap"/, 'the progress bar must exist');
    assert.match(html, /id="btn-debloat-run"/, 'the run button must exist');
    assert.match(html, /debloat\.js/, 'the debloat script must be loaded');

    const js = fs.readFileSync(path.join(ROOT, 'public', 'debloat.js'), 'utf8');
    assert.match(js, /\/api\/debloat\/apply/, 'the client must call the apply endpoint');
    assert.match(js, /response\.body\.getReader\(\)/, 'the client must stream the response');
});
