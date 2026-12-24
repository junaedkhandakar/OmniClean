// Static audit of the embedded WPF XAML for accessibility and theme coverage.
//
// The XAML lives in one string inside OmniClean.cs, so there is no designer and
// no markup compiler to catch a missing name, a stale resource key or a control
// that lost its focus ring. This script reads the markup and checks it.
//
//   node tools/check-xaml.js
//
// Checks:
//   1. Every {DynamicResource BrushX} resolves to a key declared in
//      Window.Resources or produced by OmniClean.Theme.cs.
//   2. Every x:Name referenced from C# exists in the markup.
//   3. Every custom control template exposes a keyboard focus indicator.
//   4. No hard-coded colour survives outside the resource dictionary.
//   5. No font size falls below the 12px floor.

const fs = require('fs');
const path = require('path');

const root = path.resolve(__dirname, '..');
const source = fs.readFileSync(path.join(root, 'OmniClean.cs'), 'utf8');
const themeSource = fs.readFileSync(path.join(root, 'OmniClean.Theme.cs'), 'utf8');

const failures = [];
const warnings = [];

function fail(msg) { failures.push(msg); }
function warn(msg) { warnings.push(msg); }

// ---- extract the embedded markup -----------------------------------------

const xamlStart = source.indexOf('string xaml = @"');
if (xamlStart === -1) throw new Error('could not locate the embedded XAML string');
const open = source.indexOf('"', xamlStart) + 1;
let i = open;
while (i < source.length) {
    if (source[i] === '"' && source[i - 1] !== '\\') break;
    i++;
}
const xaml = source.slice(open, i);

// ---- 1. resource keys -----------------------------------------------------

const declared = new Set();
for (const m of xaml.matchAll(/<SolidColorBrush\s+x:Key='([^']+)'/g)) declared.add(m[1]);
for (const m of xaml.matchAll(/<Style\s+x:Key='([^']+)'/g)) declared.add(m[1]);
for (const m of xaml.matchAll(/<ControlTemplate\s+x:Key='([^']+)'/g)) declared.add(m[1]);
for (const m of xaml.matchAll(/<sys:Double\s+x:Key='([^']+)'/g)) declared.add(m[1]);

// OmniClean.Theme.cs rebuilds these at runtime from PaletteKeys. Accent names
// are deliberately excluded: they identify a selectable accent, not a brush.
const runtimeKeys = new Set();
const paletteBlock = themeSource.slice(
    themeSource.indexOf('PaletteKeys'),
    themeSource.indexOf('Accents ='));
for (const m of paletteBlock.matchAll(/new string\[\]\s*\{\s*"([^"]+)"/g)) runtimeKeys.add(m[1]);
for (const m of themeSource.matchAll(/entries\["(Brush[^"]+)"\]/g)) runtimeKeys.add(m[1]);

const known = new Set([...declared, ...runtimeKeys]);

const referenced = new Set();
for (const m of xaml.matchAll(/\{DynamicResource\s+([^}]+)\}/g)) referenced.add(m[1].trim());

for (const key of referenced) {
    if (known.has(key)) continue;
    // Brushes are the only DynamicResource kind used today, but be explicit so
    // a future Style or Template reference reports clearly.
    fail(`markup references {DynamicResource ${key}} which no code declares`);
}

// A runtime key that nothing uses is dead weight in the palette. Code builds
// cards outside the markup, so scan every C# file for ThemeBrush lookups.
const allCs = fs.readdirSync(root)
    .filter((f) => f.startsWith('OmniClean') && f.endsWith('.cs'))
    .map((f) => fs.readFileSync(path.join(root, f), 'utf8'))
    .join('\n');

for (const key of runtimeKeys) {
    // A key can be reached through a variable (a tier badge picks its chip
    // fill at runtime), so look for the quoted key anywhere in the sources.
    const usedInMarkup = referenced.has(key);
    const usedInCode = allCs.includes(`"${key}"`);
    if (!usedInMarkup && !usedInCode) {
        warn(`palette key ${key} is never referenced by markup or code`);
    }
}

// ---- 2. x:Name coverage ---------------------------------------------------

const names = new Set();
for (const m of xaml.matchAll(/x:Name='([^']+)'/g)) names.add(m[1]);
for (const m of xaml.matchAll(/\sName='([^']+)'/g)) names.add(m[1]);

const csFiles = fs.readdirSync(root).filter((f) => f.startsWith('OmniClean') && f.endsWith('.cs'));
for (const file of csFiles) {
    const text = fs.readFileSync(path.join(root, file), 'utf8');
    for (const m of text.matchAll(/FindName\("([^"]+)"\)/g)) {
        if (!names.has(m[1])) fail(`${file} looks up FindName("${m[1]}") but the markup does not define it`);
    }
    for (const m of text.matchAll(/TryFindResource\("([^"]+)"\)/g)) {
        if (!known.has(m[1])) fail(`${file} looks up TryFindResource("${m[1]}") which is not a declared resource`);
    }
}

// ---- 3. focus indicators --------------------------------------------------

// Each custom template below must make keyboard focus visible. A template that
// renders its own visuals bypasses the default focus rectangle, so an explicit
// indicator is required.
const TEMPLATES_NEEDING_RING = [
    ['CheckBox', /<ControlTemplate TargetType='CheckBox'>/],
    ['ComboBoxItem', /<ControlTemplate TargetType='ComboBoxItem'>/],
    ['ComboBox', /<ControlTemplate x:Key='DarkComboBoxTemplate' TargetType='ComboBox'>/],
    ['SidebarNavBtn', /<Style x:Key='SidebarNavBtn' TargetType='Button'>/],
    ['PrimaryBtn', /<Style x:Key='PrimaryBtn' TargetType='Button'>/],
    ['SecondaryBtn', /<Style x:Key='SecondaryBtn' TargetType='Button'>/],
    ['WinControlBtn', /<Style x:Key='WinControlBtn' TargetType='Button'>/],
    ['WinCloseBtn', /<Style x:Key='WinCloseBtn' TargetType='Button'>/]
];

function templateBody(startIndex) {
    // Walk balanced tags from the opening element to its matching close.
    const tagName = /<([A-Za-z]+)/.exec(xaml.slice(startIndex))[1];
    let depth = 0;
    let cursor = startIndex;
    while (cursor < xaml.length) {
        const nextOpen = xaml.indexOf(`<${tagName}`, cursor);
        const nextClose = xaml.indexOf(`</${tagName}>`, cursor);
        if (nextClose === -1) return xaml.slice(startIndex);
        if (nextOpen !== -1 && nextOpen < nextClose) {
            depth++;
            cursor = nextOpen + 1;
        } else {
            depth--;
            cursor = nextClose + tagName.length + 3;
            if (depth === 0) return xaml.slice(startIndex, cursor);
        }
    }
    return xaml.slice(startIndex);
}

for (const [label, pattern] of TEMPLATES_NEEDING_RING) {
    const match = pattern.exec(xaml);
    if (!match) { fail(`expected template/style for ${label} was not found in the markup`); continue; }
    const body = templateBody(match.index);
    const hasTrigger = /IsKeyboardFocusWithin'\s+Value='True'/.test(body) || /IsKeyboardFocused'\s+Value='True'/.test(body);
    const hasRing = /BrushFocusRing/.test(body);
    if (!hasTrigger) fail(`${label} has no keyboard-focus trigger`);
    if (!hasRing) fail(`${label} never draws BrushFocusRing`);
}

// Controls still on a stock template need a FocusVisualStyle fallback.
const focusVisualTargets = new Set();
for (const m of xaml.matchAll(/<Style[^>]*TargetType='([^']+)'[^>]*>([\s\S]*?)<\/Style>/g)) {
    if (/FocusVisualStyle/.test(m[2])) focusVisualTargets.add(m[1]);
}
if (!/x:Key='FocusRing'/.test(xaml)) fail('the shared FocusRing fallback style is missing');
if (!focusVisualTargets.has('TextBox')) fail('TextBox has no FocusVisualStyle fallback');

// ---- 4. hard-coded colours ------------------------------------------------

const resourcesEnd = xaml.indexOf('</Window.Resources>');
const bodyStart = resourcesEnd === -1 ? 0 : resourcesEnd;
const body = xaml.slice(bodyStart);

// Colours that are legitimately fixed regardless of theme: the white glyph on
// the red close hover, and the app badge in the title bar.
const ALLOWED_LITERALS = new Set(['#FFFFFF', '#0067B8']);

for (const m of body.matchAll(/(?:Background|Foreground|BorderBrush|Fill|Stroke)='(#[0-9A-Fa-f]{6})'/g)) {
    if (ALLOWED_LITERALS.has(m[1].toUpperCase())) continue;
    fail(`hard-coded colour ${m[1]} outside Window.Resources will not follow the theme`);
}

// ---- 5. font size floor ---------------------------------------------------

const MIN_FONT = 12;
const fontSizes = new Map();
for (const m of xaml.matchAll(/FontSize='(\d+(\.\d+)?)'/g)) {
    const size = parseFloat(m[1]);
    fontSizes.set(size, (fontSizes.get(size) || 0) + 1);
}

// A literal font size below the floor is only acceptable on a control that
// renders a glyph font rather than reading text. Everything else must resolve
// through the FontCaption token so the floor cannot be bypassed by a literal.
const GLYPH_FONT = /FontFamily='Segoe Fluent Icons/;
for (const line of xaml.split('\n')) {
    const match = /FontSize='(\d+(\.\d+)?)'/.exec(line);
    if (!match) continue;
    const size = parseFloat(match[1]);
    if (size >= MIN_FONT) continue;
    if (GLYPH_FONT.test(line)) continue;
    fail(`literal FontSize='${size}' below the ${MIN_FONT}px floor; use {DynamicResource FontCaption}`);
}

// Sizes sourced from the token must not be hard-coded anywhere else.
if (!/x:Key='FontCaption'/.test(xaml)) fail('the FontCaption token is not declared in Window.Resources');
if (!/FontCaption\s*=\s*12/.test(themeSource)) fail('Tokens.FontCaption is not 12 in OmniClean.Theme.cs');

const captionUses = (xaml.match(/\{DynamicResource FontCaption\}/g) || []).length;
if (captionUses === 0) fail('no markup element uses the FontCaption token');

// ---- 6. keyboard coverage -------------------------------------------------

// Every page constant must be reachable by a shortcut and refreshable, so a
// new page cannot ship without keyboard support.
const keyboardSource = fs.readFileSync(path.join(root, 'OmniClean.Keyboard.cs'), 'utf8');

const tabConstants = [];
for (const m of source.matchAll(/const int (TAB_[A-Z_]+) = (\d+);/g)) {
    tabConstants.push({ name: m[1], index: Number(m[2]) });
}
if (tabConstants.length === 0) fail('no TAB_ constants found in OmniClean.cs');

for (const tab of tabConstants) {
    if (!keyboardSource.includes(tab.name)) {
        fail(`OmniClean.Keyboard.cs does not handle ${tab.name}`);
    }
}

if (!/mainWindow\.PreviewKeyDown\s*\+=/.test(keyboardSource)) {
    fail('keyboard shortcuts are never attached to the window');
}
if (!/Key\.Escape/.test(keyboardSource)) fail('Escape does not cancel a running operation');

// The digit row must reach every page; Ctrl+0 covers the tenth.
const digitCases = (keyboardSource.match(/Key\.D1/g) || []).length;
if (digitCases === 0) fail('no Ctrl+digit page shortcuts are defined');
if (!/Key\.D0/.test(keyboardSource)) fail('Ctrl+0 does not reach the last page');

// ---- 7. icon discipline ---------------------------------------------------

// Pictographs and dingbats cannot follow a theme brush and blur when the
// window scales, so UI text must use the vector set in OmniClean.Icons.cs.
// Middle dot, bullet and en dash are ordinary punctuation and stay allowed.
const FORBIDDEN_GLYPHS = /[\u{1F000}-\u{1FAFF}\u{2190}-\u{21FF}\u{2300}-\u{23FF}\u{25A0}-\u{25FF}\u{2600}-\u{27BF}\u{2B50}]/u;

const iconsSource = fs.readFileSync(path.join(root, 'OmniClean.Icons.cs'), 'utf8');
if (!/class Icons/.test(iconsSource)) fail('OmniClean.Icons.cs does not define the Icons class');

for (const file of csFiles) {
    const text = fs.readFileSync(path.join(root, file), 'utf8');
    text.split('\n').forEach((line, index) => {
        const match = FORBIDDEN_GLYPHS.exec(line);
        if (!match) return;
        // The icon geometry itself is ASCII path markup, so a hit here is a
        // real glyph in a string or in a comment.
        const code = 'U+' + match[0].codePointAt(0).toString(16).toUpperCase().padStart(4, '0');
        fail(`${file}:${index + 1} uses ${code}; use the vector set in OmniClean.Icons.cs instead`);
    });
}

// Every icon referenced by name must exist in the set, or a row silently
// falls back to the neutral file glyph.
const definedIcons = new Set();
for (const m of iconsSource.matchAll(/\{\s*"([a-z0-9]+)"\s*,\s*"M /g)) definedIcons.add(m[1]);
if (definedIcons.size === 0) fail('no icon geometry found in OmniClean.Icons.cs');

for (const file of csFiles) {
    const text = fs.readFileSync(path.join(root, file), 'utf8');
    for (const m of text.matchAll(/Icons\.(?:Create|CreateThemed|Geometry)\(\s*"([a-z0-9]+)"/g)) {
        if (!definedIcons.has(m[1])) fail(`${file} asks for icon "${m[1]}" which OmniClean.Icons.cs does not define`);
    }
}

// The navigation table must not drift from the icon set either. Rows are
// { icon, label, button field, bar field, page index }.
const navRows = [...keyboardSource.matchAll(/new string\[\]\s*\{\s*"([a-z0-9]+)",\s*"[^"]+",\s*"(btnNav[A-Za-z]+)",\s*"barNav[A-Za-z]+",\s*"(\d+)"/g)];
if (navRows.length === 0) fail('the navigation table could not be parsed from OmniClean.Keyboard.cs');

for (const row of navRows) {
    if (!definedIcons.has(row[1])) {
        fail(`navigation row asks for icon "${row[1]}" which OmniClean.Icons.cs does not define`);
    }
}

// Every page must have exactly one navigation row, in page order.
if (navRows.length !== tabConstants.length) {
    fail(`the navigation table has ${navRows.length} row(s) but there are ${tabConstants.length} pages`);
}
navRows.forEach((row, i) => {
    if (Number(row[3]) !== i) {
        fail(`navigation row ${i} points at page ${row[3]}; rows must follow sidebar order`);
    }
});

// ---- 7b. page shell consistency -----------------------------------------

// Every page must open with the shared title and description styles, so a
// page cannot drift back to its own one-off heading typography.
const PAGE_SHELL_STYLES = ['PageTitle', 'PageDescription'];
for (const style of PAGE_SHELL_STYLES) {
    if (!new RegExp(`x:Key='${style}'`).test(xaml)) {
        fail(`the shared ${style} style is not declared in Window.Resources`);
    }
}

const titleUses = (xaml.match(/Style='\{StaticResource PageTitle\}'/g) || []).length;
if (titleUses !== tabConstants.length) {
    fail(`${titleUses} page(s) use the PageTitle style but there are ${tabConstants.length} pages`);
}

const descriptionUses = (xaml.match(/Style='\{StaticResource PageDescription\}'/g) || []).length;
if (descriptionUses !== tabConstants.length) {
    fail(`${descriptionUses} page(s) use the PageDescription style but there are ${tabConstants.length} pages`);
}

// Every font size in the markup must reference the shared token scale, so a
// page cannot invent its own typography. A literal is only allowed inside
// Window.Resources, where the scale itself is declared.
const shellBody = xaml.slice(xaml.indexOf('</Window.Resources>'));

const declaredFontTokens = new Set();
for (const m of xaml.matchAll(/<sys:Double x:Key='(Font[A-Za-z]+)'>([\d.]+)<\/sys:Double>/g)) {
    declaredFontTokens.add(m[1]);
}
if (declaredFontTokens.size === 0) fail('no font tokens are declared in Window.Resources');

for (const line of shellBody.split('\n')) {
    const literal = /FontSize='(\d+(\.\d+)?)'/.exec(line);
    if (!literal) continue;
    if (/FontFamily='Segoe Fluent Icons/.test(line)) continue;
    fail(`literal FontSize='${literal[1]}' bypasses the token scale: ${line.trim().slice(0, 80)}`);
}

// The markup and OmniClean.Theme.cs must agree on the scale, or the two
// halves of the product drift apart silently.
for (const token of declaredFontTokens) {
    if (!new RegExp(`public const double ${token}\\s*=`).test(themeSource)) {
        fail(`markup declares font token ${token} but OmniClean.Theme.cs does not`);
    }
}

// Code-built visuals share the same scale, so a literal there is the same
// drift the markup check above catches.
for (const file of csFiles) {
    const text = fs.readFileSync(path.join(root, file), 'utf8');
    text.split('\n').forEach((line, index) => {
        const size = /FontSize\s*=\s*(\d+(?:\.\d+)?)/.exec(line);
        if (!size) return;
        fail(`${file}:${index + 1} sets FontSize = ${size[1]} instead of a Tokens.Font* constant`);
    });
}

// ---- 7c. page layout consistency ------------------------------------------

// The Cleaner and the Uninstaller were the two pages that diverged from the
// shell. Both must now compose their layout from the shared styles.
const SHARED_LAYOUT_STYLES = ['Card', 'InsetPanel', 'ActionDock'];
for (const style of SHARED_LAYOUT_STYLES) {
    if (!new RegExp(`x:Key='${style}'`).test(xaml)) {
        fail(`the shared ${style} style is not declared in Window.Resources`);
    }
}

for (const style of SHARED_LAYOUT_STYLES) {
    const uses = (xaml.match(new RegExp(`Style='\\{StaticResource ${style}\\}'`, 'g')) || []).length;
    if (uses === 0) fail(`no element uses the shared ${style} style`);
}

// A page-level card written as raw brushes is the shape the shared style
// replaces. Only Borders that fill a page area are counted: a badge or a chip
// that happens to reuse the card brushes is a different element.
const pageStart = shellBody.indexOf("<TabControl");
const pageBody = pageStart === -1 ? shellBody : shellBody.slice(pageStart);
const rawCards = pageBody.split('\n').filter((line) =>
    /<Border/.test(line) &&
    /Background='\{DynamicResource BrushCard\}'/.test(line) &&
    /BorderBrush='\{DynamicResource BrushCardBorder\}'/.test(line) &&
    /Padding='(1[2-9]|2\d)/.test(line));
if (rawCards.length > 0) {
    warn(`${rawCards.length} page Border(s) still set the card brushes inline instead of using the Card style`);
}

// ---- 8. accessibility -----------------------------------------------------

// The custom templates hide the stock control semantics from assistive
// technology, so the accessibility module has to supply them explicitly.
const a11yPath = path.join(root, 'OmniClean.Accessibility.cs');
if (!fs.existsSync(a11yPath)) {
    fail('OmniClean.Accessibility.cs is missing');
} else {
    const a11y = fs.readFileSync(a11yPath, 'utf8');

    if (!/AutomationProperties\.SetName\(mainWindow/.test(a11y)) {
        fail('the window itself is never given an automation name');
    }
    if (!/AutomationProperties\.SetLiveSetting/.test(a11y)) {
        fail('no element is declared as a live region');
    }
    if (!/AutomationProperties\.SetHelpText/.test(a11y)) {
        fail('no element is given automation help text');
    }

    // Reduced motion must read the user's own Windows setting, not a hard
    // coded default.
    if (!/MinAnimate/.test(a11y)) {
        fail('reduced motion does not read the Windows animation-effects setting');
    }
    if (!/PopupAnimation\.None/.test(a11y)) {
        fail('the dropdown slide is not suppressed under reduced motion');
    }
    if (!/IsIndeterminate\s*=\s*false/.test(a11y)) {
        fail('the indeterminate progress animation is not suppressed under reduced motion');
    }

    // Every page must have a spoken name and a description, so navigation is
    // never silent.
    const pageNames = (a11y.match(/PageNames\s*=\s*\{([\s\S]*?)\};/g) || [])[0];
    if (!pageNames) fail('the accessibility module does not declare page names');

    const nameEntries = pageNames ? (pageNames.match(/"[^"]+"/g) || []).length : 0;
    if (nameEntries !== tabConstants.length) {
        fail(`accessibility declares ${nameEntries} page name(s) but there are ${tabConstants.length} pages`);
    }

    const helpEntries = (a11y.match(/"[^"]{20,}"/g) || []).length;
    if (helpEntries < tabConstants.length) {
        fail('not every page has an accessibility description');
    }

    // The page announcement must actually be wired into navigation.
    if (!/AnnouncePage\(index\)/.test(source)) {
        fail('SwitchTab never announces the destination page');
    }

    // Caption buttons render a path, which has no text of its own, so each
    // needs an explicit automation name.
    for (const name of ['btnMinimize', 'btnMaximize', 'btnClose']) {
        const line = xaml.split('\n').find((l) => l.includes(`Name='${name}'`));
        if (!line) { fail(`caption button ${name} is missing from the markup`); continue; }
        if (!/AutomationProperties\.Name/.test(line)) {
            fail(`caption button ${name} renders a path but has no AutomationProperties.Name`);
        }
    }
}

// ---- report ---------------------------------------------------------------

console.log(`resource keys declared: ${declared.size}, produced at runtime: ${runtimeKeys.size}, referenced: ${referenced.size}`);
console.log(`named elements: ${names.size}`);
console.log(`font sizes used: ${[...fontSizes.keys()].sort((a, b) => a - b).join(', ')}`);

if (warnings.length > 0) {
    console.log(`\n${warnings.length} warning(s):`);
    for (const w of warnings) console.log('  - ' + w);
}

if (failures.length > 0) {
    console.error(`\n${failures.length} failure(s):`);
    for (const f of failures) console.error('  - ' + f);
    process.exit(1);
}

console.log('\nEmbedded XAML passes every structural check.');
