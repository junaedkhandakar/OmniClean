// A tiny DOM shim, just enough to run the real public/debloat.js.
//
// The browser panel is the one piece of the web edition that cannot be
// checked by reading its source: the interesting behaviour is what the
// progress bar shows while the server streams. This shim records the
// element state the script writes, so the journey can be asserted on
// observable output instead of on the implementation text.

'use strict';

class ClassList {
    constructor(element) {
        this.element = element;
        this.tokens = new Set();
    }

    add(...names) {
        names.forEach((name) => this.tokens.add(name));
    }

    remove(...names) {
        names.forEach((name) => this.tokens.delete(name));
    }

    contains(name) {
        return this.tokens.has(name);
    }

    toggle(name, force) {
        const shouldAdd = force === undefined ? !this.tokens.has(name) : force;
        if (shouldAdd) this.tokens.add(name);
        else this.tokens.delete(name);
        return shouldAdd;
    }

    toString() {
        return Array.from(this.tokens).join(' ');
    }
}

class Element {
    constructor(tagName) {
        this.tagName = String(tagName).toUpperCase();
        this.children = [];
        this.parentNode = null;
        this.dataset = {};
        this.style = {};
        this.attributes = {};
        this.listeners = new Map();
        this.classList = new ClassList(this);
        this._textContent = '';
        this._innerHTML = '';
        this.disabled = false;
        this.checked = false;
        this.hidden = false;
        this.scrollTop = 0;
        this.scrollHeight = 0;
    }

    get className() {
        return this.classList.toString();
    }

    set className(value) {
        this.classList.tokens = new Set(String(value).split(/\s+/).filter(Boolean));
    }

    get textContent() {
        // The DOM's textContent aggregates descendants, which is what a
        // caller reads when it wants the visible text of a row.
        if (this.children.length > 0) {
            return this.children.map((child) => child.textContent).join('');
        }
        return this._textContent;
    }

    set textContent(value) {
        this._textContent = String(value);
        this.children = [];
    }

    get innerHTML() {
        return this._innerHTML;
    }

    set innerHTML(value) {
        this._innerHTML = String(value);
        this.children = [];
    }

    appendChild(child) {
        child.parentNode = this;
        this.children.push(child);
        return child;
    }

    append(...nodes) {
        nodes.forEach((node) => this.appendChild(node));
    }

    setAttribute(name, value) {
        this.attributes[name] = String(value);
    }

    getAttribute(name) {
        return Object.prototype.hasOwnProperty.call(this.attributes, name)
            ? this.attributes[name]
            : null;
    }

    addEventListener(type, handler) {
        if (!this.listeners.has(type)) this.listeners.set(type, []);
        this.listeners.get(type).push(handler);
    }

    removeEventListener(type, handler) {
        const handlers = this.listeners.get(type);
        if (!handlers) return;
        const index = handlers.indexOf(handler);
        if (index >= 0) handlers.splice(index, 1);
    }

    dispatch(type, event = {}) {
        const handlers = this.listeners.get(type) || [];
        const payload = Object.assign({ target: this, preventDefault() {}, stopPropagation() {} }, event);
        handlers.slice().forEach((handler) => handler(payload));
    }

    // Depth-first search over the shim tree.
    find(predicate) {
        if (predicate(this)) return this;
        for (const child of this.children) {
            const found = child.find(predicate);
            if (found) return found;
        }
        return null;
    }

    findAll(predicate) {
        const found = [];
        const walk = (node) => {
            if (predicate(node)) found.push(node);
            node.children.forEach(walk);
        };
        walk(this);
        return found;
    }

    closest(selector) {
        // The DOM's closest() takes a CSS selector, so a leading dot has to
        // be stripped before it is matched against the class list.
        const bare = selector.replace(/^\./, '');
        const matches = (node) => node.classList.contains(bare);
        let node = this;
        while (node) {
            if (matches(node)) return node;
            node = node.parentNode;
        }
        return null;
    }
}

class DocumentShim extends Element {
    constructor() {
        super('document');
        this.byId = new Map();
    }

    createElement(tagName) {
        return new Element(tagName);
    }

    getElementById(id) {
        return this.byId.get(id) || null;
    }

    register(id, element) {
        element.setAttribute('id', id);
        this.byId.set(id, element);
        this.appendChild(element);
        return element;
    }
}

// Builds the panel elements the script looks up by id.
function buildDocument() {
    const document = new DocumentShim();
    const ids = [
        'debloat-list', 'btn-debloat-safe', 'btn-debloat-all', 'btn-debloat-none',
        'btn-debloat-run', 'toggle-debloat-dryrun', 'debloat-selection-text',
        'debloat-progress', 'debloat-progress-label', 'debloat-progress-count',
        'debloat-progress-fill', 'debloat-progress-bar-wrap', 'debloat-progress-detail',
        'debloat-progress-summary', 'debloat-progress-items', 'confirm-overlay',
        'confirm-body', 'confirm-list', 'confirm-cancel', 'confirm-accept',
        'confirm-title', 'toast'
    ];
    ids.forEach((id) => document.register(id, new Element('div')));

    const toggle = document.getElementById('toggle-debloat-dryrun');
    toggle.checked = true;
    const run = document.getElementById('btn-debloat-run');
    run.innerHTML = 'Preview Debloat';
    return document;
}

// Runs the real public/debloat.js against the shim and returns the
// document plus the fetch stub that was used.
function runDebloatUi({ catalogue, applyChunks }) {
    const document = buildDocument();
    const calls = [];

    const fetchStub = async (url, options) => {
        calls.push({ url, options });

        if (url === '/api/debloat/catalogue') {
            return {
                ok: true,
                status: 200,
                json: async () => catalogue
            };
        }

        if (url === '/api/debloat/apply') {
            const encoder = new TextEncoder();
            const chunks = applyChunks.map((chunk) => encoder.encode(chunk));
            let index = 0;
            return {
                ok: true,
                status: 200,
                body: {
                    getReader: () => ({
                        read: async () => {
                            if (index >= chunks.length) return { value: undefined, done: true };
                            return { value: chunks[index++], done: false };
                        }
                    })
                }
            };
        }

        throw new Error(`unexpected fetch: ${url}`);
    };

    global.document = document;
    global.fetch = fetchStub;
    global.TextEncoder = TextEncoder;
    global.TextDecoder = TextDecoder;
    global.setTimeout = setTimeout;
    global.clearTimeout = clearTimeout;
    global.AbortController = AbortController;

    const source = require('node:fs').readFileSync(
        require('node:path').join(__dirname, '..', '..', 'public', 'debloat.js'),
        'utf8'
    );

    // The script waits for DOMContentLoaded before it wires anything up, so
    // it has to be evaluated first and the event dispatched afterwards.
    const errors = [];
    try {
        new Function(source)();
    } catch (err) {
        errors.push(err);
        throw err;
    }
    document.dispatch('DOMContentLoaded');

    return { document, calls, fetchStub, errors };
}

module.exports = { Element, DocumentShim, buildDocument, runDebloatUi };

// Lets pending promise jobs settle. The panel loads its catalogue with an
// async fetch and then renders, so the tests have to give the microtask
// queue a chance to drain before they look at the DOM.
async function settle(rounds = 30) {
    for (let i = 0; i < rounds; i++) {
        await new Promise((resolve) => setImmediate(resolve));
    }
}

module.exports.settle = settle;
