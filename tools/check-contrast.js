// Verifies that the native WPF palette clears WCAG contrast thresholds.
//
// Colours are read straight out of OmniClean.Theme.cs, so the audit fails when
// a palette edit regresses rather than when this file drifts from the source.
//
//   node tools/check-contrast.js
//
// Thresholds:
//   4.5:1  text against the surface it is drawn on
//   3:1    control borders, the focus ring, progress fills, scroll thumbs
//
// Disabled foreground is WCAG-exempt (it signals "unavailable" by design), so
// it is reported but never fails the build.

const fs = require('fs');
const path = require('path');

const root = path.resolve(__dirname, '..');
const themeSource = fs.readFileSync(path.join(root, 'OmniClean.Theme.cs'), 'utf8');

const TEXT_MIN = 4.5;
const NON_TEXT_MIN = 3.0;

// ---- colour maths ---------------------------------------------------------

function parseHex(hex) {
    const clean = hex.trim().replace(/^#/, '');
    if (!/^[0-9a-fA-F]{6}$/.test(clean)) throw new Error('bad hex: ' + hex);
    return [0, 2, 4].map((i) => parseInt(clean.slice(i, i + 2), 16));
}

function relativeLuminance(hex) {
    const [r, g, b] = parseHex(hex).map((v) => {
        const c = v / 255;
        return c <= 0.03928 ? c / 12.92 : Math.pow((c + 0.055) / 1.055, 2.4);
    });
    return 0.2126 * r + 0.7152 * g + 0.0722 * b;
}

function contrast(a, b) {
    const l1 = relativeLuminance(a);
    const l2 = relativeLuminance(b);
    return (Math.max(l1, l2) + 0.05) / (Math.min(l1, l2) + 0.05);
}

// ---- source parsing -------------------------------------------------------

function extractRows(varName) {
    const start = themeSource.indexOf(varName);
    if (start === -1) throw new Error('missing ' + varName);
    const open = themeSource.indexOf('{', start);
    const close = themeSource.indexOf('};', open);
    const body = themeSource.slice(open, close);

    const rows = [];
    const rowPattern = /new string\[\]\s*\{([^}]*)\}/g;
    let match;
    while ((match = rowPattern.exec(body)) !== null) {
        rows.push(match[1].split(',').map((c) => c.trim().replace(/^"|"$/g, '')));
    }
    return rows;
}

const paletteRows = extractRows('PaletteKeys');
const accentRows = extractRows('Accents');
if (paletteRows.length === 0) throw new Error('no palette rows parsed');
if (accentRows.length === 0) throw new Error('no accent rows parsed');

// key -> { dark, light }
const palette = {};
for (const row of paletteRows) palette[row[0]] = { dark: row[1], light: row[2] };

function need(key) {
    if (!palette[key]) throw new Error('missing palette key ' + key);
    return palette[key];
}

// ---- adjacency model ------------------------------------------------------

// Content surfaces: the backgrounds text and controls are actually drawn on.
const CONTENT_KEYS = [
    'BrushWindowBg', 'BrushTitleBar', 'BrushSidebar', 'BrushWorkspace',
    'BrushCard', 'BrushInnerPanel', 'BrushHealthCard', 'BrushDock',
    'BrushBannerUpdate'
];

// Interactive-state fills. These sit behind the primary foreground only, so
// they are checked against that foreground rather than against body text.
const STATE_FILL_KEYS = [
    'BrushButtonBg', 'BrushButtonHover', 'BrushButtonPressed', 'BrushComboDrop',
    'BrushComboItemHover', 'BrushComboItemSelected', 'BrushCheckboxBg'
];

const TEXT_KEYS = [
    'BrushTitleText', 'BrushTextSecondary', 'BrushTextMuted',
    'BrushSuccess', 'BrushWarning', 'BrushDanger'
];

const CHIP_PAIRS = [
    ['BrushSuccess', 'BrushSuccessBg'],
    ['BrushWarning', 'BrushWarningBg']
];

// Border key -> the fill it encloses, so a border is checked against its own
// control as well as against the surrounding content.
const BORDER_PAIRS = [
    ['BrushButtonBorder', 'BrushButtonBg'],
    ['BrushButtonBorderHover', 'BrushButtonHover'],
    ['BrushCheckboxBorder', 'BrushCheckboxBg'],
    ['BrushComboBorder', 'BrushComboDrop']
];

// ---- checks ---------------------------------------------------------------

const results = [];

function record(theme, label, value, threshold, detail, advisory) {
    results.push({ theme, label, value, threshold, detail, ok: value >= threshold, advisory: !!advisory });
}

function worstAgainst(color, surfacePairs) {
    let worst = Infinity;
    let worstName = '';
    for (const [name, hex] of surfacePairs) {
        const ratio = contrast(color, hex);
        if (ratio < worst) { worst = ratio; worstName = `${name} ${hex}`; }
    }
    return { worst, worstName };
}

for (const theme of ['dark', 'light']) {
    const content = CONTENT_KEYS.map((k) => [k, need(k)[theme]]);

    // Body and status text is drawn on content surfaces.
    for (const key of TEXT_KEYS) {
        const color = need(key)[theme];
        const { worst, worstName } = worstAgainst(color, content);
        record(theme, `${key} on content`, worst, TEXT_MIN, worstName);
    }

    // The primary foreground sits on interactive-state fills.
    const primary = need('BrushTitleText')[theme];
    for (const key of STATE_FILL_KEYS) {
        const fill = need(key)[theme];
        record(theme, `BrushTitleText on ${key}`, contrast(primary, fill), TEXT_MIN, `${primary} on ${fill}`);
    }

    // Status text on its own tinted chip.
    for (const [fgKey, bgKey] of CHIP_PAIRS) {
        const fg = need(fgKey)[theme];
        const bg = need(bgKey)[theme];
        record(theme, `${fgKey} on ${bgKey}`, contrast(fg, bg), TEXT_MIN, `${fg} on ${bg}`);
    }

    // Control borders: against surrounding content and against their own fill.
    for (const [borderKey, fillKey] of BORDER_PAIRS) {
        const color = need(borderKey)[theme];
        const fill = need(fillKey)[theme];
        const { worst, worstName } = worstAgainst(color, content);
        record(theme, `${borderKey} on content`, worst, NON_TEXT_MIN, worstName);
        record(theme, `${borderKey} vs own fill`, contrast(color, fill), NON_TEXT_MIN,
            `${color} vs ${fillKey} ${fill}`);
    }

    // Focus ring, progress fill and scroll thumb.
    const ring = need('BrushFocusRing')[theme];
    const ringWorst = worstAgainst(ring, content);
    record(theme, 'BrushFocusRing on content', ringWorst.worst, NON_TEXT_MIN, ringWorst.worstName);

    const accentOffset = theme === 'light' ? 4 : 1;
    const track = need('BrushProgressTrack')[theme];
    record(theme, 'progress fill on track', contrast(accentRows[0][accentOffset], track), NON_TEXT_MIN,
        `${accentRows[0][accentOffset]} on ${track}`);

    const thumb = need('BrushScrollThumb')[theme];
    const thumbWorst = worstAgainst(thumb, content);
    record(theme, 'BrushScrollThumb on content', thumbWorst.worst, NON_TEXT_MIN, thumbWorst.worstName);

    // Every selectable accent must work as text, as a fill, and as a ring.
    for (const accent of accentRows) {
        const name = accent[0];
        const a = accent[accentOffset];
        const h = accent[accentOffset + 1];
        const on = accent[accentOffset + 2];

        const onSurface = worstAgainst(a, content);
        record(theme, `accent ${name} on content`, onSurface.worst, TEXT_MIN, onSurface.worstName);

        const hoverOnSurface = worstAgainst(h, content);
        record(theme, `accent ${name} hover on content`, hoverOnSurface.worst, TEXT_MIN, hoverOnSurface.worstName);

        record(theme, `accent ${name} text on fill`, contrast(on, a), TEXT_MIN, `${on} on ${a}`);
        record(theme, `accent ${name} text on hover`, contrast(on, h), TEXT_MIN, `${on} on ${h}`);
    }

    // Disabled foreground is exempt; reported for visibility only.
    const disabled = need('BrushDisabledFg')[theme];
    const disabledWorst = worstAgainst(disabled, content);
    record(theme, 'BrushDisabledFg on content (advisory)', disabledWorst.worst, TEXT_MIN,
        disabledWorst.worstName, true);
}

// ---- report ---------------------------------------------------------------

const failures = results.filter((r) => !r.ok && !r.advisory);
const labelWidth = Math.max(...results.map((r) => r.label.length));

for (const theme of ['dark', 'light']) {
    console.log(`\n${theme.toUpperCase()} THEME`);
    for (const r of results.filter((x) => x.theme === theme)) {
        const status = r.advisory ? 'note' : (r.ok ? 'ok  ' : 'FAIL');
        console.log(`  ${status}  ${r.label.padEnd(labelWidth)}  ${r.value.toFixed(2).padStart(6)}:1  (min ${r.threshold}:1, ${r.detail})`);
    }
}

console.log(`\n${results.length - failures.length}/${results.length} contrast checks passed.`);
if (failures.length > 0) {
    console.error('\nContrast regressions:');
    for (const f of failures) {
        console.error(`  - ${f.theme}: ${f.label} is ${f.value.toFixed(2)}:1 against ${f.detail} (needs ${f.threshold}:1)`);
    }
    process.exit(1);
}
console.log('Palette clears every WCAG threshold.');
