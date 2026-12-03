'use strict';

// Loads the shared debloat taxonomy (debloat.json).
//
// debloat.json is the single source of truth for the debloater: the engine
// (debloat.ps1) reads it, the native engine embeds it, and this module reads
// it directly. A debloat feature or app therefore cannot exist on one side
// only - test/smoke.test.js asserts the server allowlist matches the file.
//
// The taxonomy is derived from the Win11Debloat project
// (https://github.com/Raphire/Win11Debloat) by tools/build-deblot-taxonomy.ps1.

const fs = require('fs');
const path = require('path');

const DEBLOOT_TAXONOMY_PATH = path.join(__dirname, '..', 'debloat.json');

let cached = null;

function loadDebloatTaxonomy() {
    if (cached) return cached;

    const raw = fs.readFileSync(DEBLOOT_TAXONOMY_PATH, 'utf8');
    const parsed = JSON.parse(raw);
    if (!parsed || !Array.isArray(parsed.Features) || !Array.isArray(parsed.Apps)) {
        throw new Error('debloat.json must contain "Features" and "Apps" arrays');
    }
    cached = parsed;
    return cached;
}

// The allowlist of valid feature ids.
function featureIds() {
    return loadDebloatTaxonomy().Features.map((f) => f.id);
}

// The allowlist of valid app ids.
function appIds() {
    return loadDebloatTaxonomy().Apps.map((a) => a.id);
}

// The catalogue for the UI: categories with their features, plus the apps.
function debloatCatalogue() {
    const taxonomy = loadDebloatTaxonomy();
    return {
        source: taxonomy.Source,
        categories: taxonomy.Categories,
        features: taxonomy.Features,
        apps: taxonomy.Apps
    };
}

module.exports = {
    loadDebloatTaxonomy,
    featureIds,
    appIds,
    debloatCatalogue,
    DEBLOOT_TAXONOMY_PATH
};
