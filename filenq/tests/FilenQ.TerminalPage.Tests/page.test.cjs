// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.
//
// The terminal page as a whole. First what it is made of (a page that may load nothing from anywhere but its own folder, and that has none of what the
// security rules of ADR-003 leave out); then its script run against fakes of the browser, of xterm.js and of the host, to see that the duties of the bridge
// are wired to the right events: above all that a paste cannot reach the program except through the host.
'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const folder = path.join(__dirname, '..', '..', '..', 'src', 'Files.App', 'Assets', 'Terminal');
const read = (name) => fs.readFileSync(path.join(folder, name), 'utf8');

const html = read('terminal.html');
const ownSources = { 'terminal.html': html, 'terminal.css': read('terminal.css'), 'terminal.js': read('terminal.js'), 'bridge-core.js': read('bridge-core.js') };

function policyOf(page) {
	const match = /<meta http-equiv="Content-Security-Policy" content="([^"]*)">/.exec(page);

	assert.ok(match, 'the page has a content security policy');

	return Object.fromEntries(match[1].split(';').map((directive) => directive.trim()).filter(Boolean).map((directive) => {
		const [name, ...values] = directive.split(/\s+/);

		return [name, values];
	}));
}

test('the content security policy allows scripts from the page\'s own folder and nothing else that is not needed', () => {
	const policy = policyOf(html);

	assert.deepEqual(policy['default-src'], ["'none'"]);
	assert.deepEqual(policy['script-src'], ["'self'"]);
	assert.deepEqual(policy['connect-src'], ["'none'"]);
	assert.deepEqual(policy['frame-src'], ["'none'"]);
	assert.deepEqual(policy['object-src'], ["'none'"]);
	assert.deepEqual(policy['base-uri'], ["'none'"]);
	assert.deepEqual(policy['form-action'], ["'none'"]);
	assert.deepEqual(policy['style-src'], ["'self'", "'unsafe-inline'"], 'inline styles only: xterm.js writes some, and a style cannot run code');
	assert.deepEqual(policy['img-src'], ["'self'", 'data:']);

	for (const [directive, values] of Object.entries(policy))
		assert.ok(values.every((value) => !/^(\*|https?:|wss?:|blob:|'unsafe-eval'|'unsafe-hashes')/.test(value) && !(directive === 'script-src' && value === "'unsafe-inline'")), directive);
});

test('every script and style of the page is a file of its own folder, the scripts load in the order that they need, and none is inline', () => {
	const scripts = [...html.matchAll(/<script\b([^>]*)>([\s\S]*?)<\/script>/g)];
	const sources = scripts.map((script) => /\bsrc="([^"]+)"/.exec(script[1])?.[1]);

	assert.ok(scripts.every((script) => script[2].trim() === ''), 'no inline script');
	assert.deepEqual(sources, [
		'vendor/xterm.js', 'vendor/addon-fit.js', 'vendor/addon-unicode11.js', 'vendor/addon-web-links.js', 'bridge-core.js', 'terminal.js',
	]);

	const styles = [...html.matchAll(/<link\b[^>]*\bhref="([^"]+)"/g)].map((link) => link[1]);

	assert.deepEqual(styles, ['vendor/xterm.css', 'terminal.css']);

	for (const file of [...sources, ...styles]) {
		assert.ok(!/^([a-z]+:|\/)/i.test(file), `${file} is relative`);
		assert.ok(fs.existsSync(path.join(folder, file)), `${file} exists`);
	}
});

test('nothing of the page\'s own files names an address on a network', () => {
	for (const [name, source] of Object.entries(ownSources))
		assert.ok(!/https?:\/\/[a-z0-9]/i.test(source), name);
});

test('the script of the page has none of what the security rules leave out', () => {
	const forbidden = [
		/\beval\s*\(/, /\bnew\s+Function\b/, /\binnerHTML\b/, /\bouterHTML\b/, /\binsertAdjacentHTML\b/, /\bdocument\.write\b/, /\bwindow\.open\b/,
		/\bregisterOscHandler\b/, /\bwindowOptions\b/, /\bClipboardAddon\b/, /\bImageAddon\b/, /\bfetch\s*\(/, /\bXMLHttpRequest\b/, /\bWebSocket\b/,
		/\blocation\.(href|assign|replace)\s*=?/, /\bimportScripts\b/,
	];

	for (const name of ['terminal.js', 'bridge-core.js'])
		for (const pattern of forbidden)
			assert.ok(!pattern.test(ownSources[name]), `${name} has ${pattern}`);
});

// ---------------------------------------------------------------------------------------------------------------------------------------------------------------------
// The script run against fakes.

class FakeElement {
	constructor() {
		this.listeners = { capture: {}, target: {} };
	}

	addEventListener(type, handler, capture) {
		const kind = capture ? 'capture' : 'target';

		(this.listeners[kind][type] ??= []).push(handler);
	}

	/** Capture listeners run first, and a listener that stops the event keeps it from the target, as in a browser. */
	dispatch(type, event) {
		event.defaultPrevented = false;
		event.stopped = false;
		event.preventDefault = () => { event.defaultPrevented = true; };
		event.stopImmediatePropagation = () => { event.stopped = true; };

		for (const handler of this.listeners.capture[type] ?? []) {
			handler(event);

			if (event.stopped)
				return event;
		}

		for (const handler of this.listeners.target[type] ?? [])
			handler(event);

		return event;
	}
}

class FakeTerminal {
	constructor(options) {
		this.options = options;
		this.cols = 80;
		this.rows = 24;
		this.modes = { bracketedPasteMode: false };
		this.unicode = { activeVersion: '6' };
		this.addons = [];
		this.writes = [];
		this.focused = false;
		this.selection = '';
		this.xtermOwnPaste = 0;
	}

	loadAddon(addon) {
		this.addons.push(addon);

		if (typeof addon.activate === 'function')
			addon.activate(this);
	}

	open(container) {
		this.container = container;
		this.element = new FakeElement();

		// What xterm.js does with a paste that reaches it: it turns the text into input.
		this.element.addEventListener('paste', () => {
			this.xtermOwnPaste++;

			if (this.dataListener)
				this.dataListener('text that xterm.js made of a paste');
		});
	}

	onData(listener) { this.dataListener = listener; return { dispose() { } }; }

	onBinary(listener) { this.binaryListener = listener; return { dispose() { } }; }

	onTitleChange(listener) { this.titleListener = listener; return { dispose() { } }; }

	attachCustomKeyEventHandler(handler) { this.keyHandler = handler; }

	write(text, done) { this.writes.push({ text, done }); }

	hasSelection() { return this.selection.length > 0; }

	getSelection() { return this.selection; }

	focus() { this.focused = true; }
}

function loadPage({ search = '', measurable = true, dark = true } = {}) {
	const posted = [];
	const clipboard = [];
	const microtasks = [];
	const timers = [];
	const observers = [];
	const windowListeners = {};
	const webviewListeners = {};
	const mediaListeners = [];
	const container = {};
	const clock = { now: 0 };
	const terminals = [];
	const fitBehavior = { measurable };

	class RecordingTerminal extends FakeTerminal {
		constructor(options) {
			super(options);
			terminals.push(this);
		}
	}

	const sandbox = {
		Terminal: RecordingTerminal,
		FitAddon: {
			FitAddon: class {
				activate(terminal) { this.terminal = terminal; }

				proposeDimensions() { return fitBehavior.measurable ? { cols: 120, rows: 40 } : undefined; }

				fit() { this.terminal.cols = 120; this.terminal.rows = 40; }
			},
		},
		Unicode11Addon: { Unicode11Addon: class { activate() { } } },
		WebLinksAddon: { WebLinksAddon: class { constructor(handler) { this.handler = handler; } activate(terminal) { terminal.linkHandler = this.handler; } } },
		FilenQBridge: require(path.join(folder, 'bridge-core.js')),
		document: { getElementById: (id) => (id === 'terminal' ? container : null) },
		navigator: { clipboard: { writeText: (text) => { clipboard.push(text); return Promise.resolve(); } } },
		queueMicrotask: (work) => microtasks.push(work),
		ResizeObserver: class { constructor(callback) { observers.push(callback); } observe() { } },
		URLSearchParams, Number, Set, Math, JSON,
		Date: { now: () => clock.now },
		window: {
			chrome: {
				webview: {
					postMessage: (message) => posted.push(JSON.parse(message)),
					addEventListener: (type, listener) => { webviewListeners[type] = listener; },
				},
			},
			location: { search },
			matchMedia: () => ({ matches: dark, addEventListener: (type, listener) => mediaListeners.push(listener) }),
			setTimeout: (work, ms) => { timers.push({ work, ms }); return timers.length; },
			clearTimeout: () => { },
			addEventListener: (type, listener) => { windowListeners[type] = listener; },
		},
	};

	vm.runInNewContext(read('terminal.js'), sandbox);

	return {
		terminal: terminals[0],
		terminals,
		posted,
		clipboard,
		container,
		clock,
		fitBehavior,
		windowListeners,
		mediaListeners,
		runTask() { while (microtasks.length > 0) microtasks.shift()(); },
		runTimers() { for (const timer of timers.splice(0)) timer.work(); },
		pendingTimers: () => timers.length,
		resizeObserved() { for (const callback of observers) callback(); },
		hostSays(message) { webviewListeners.message({ data: typeof message === 'string' ? message : JSON.stringify(message) }); },
		hostSaysRaw(data) { webviewListeners.message({ data }); },
	};
}

test('a window that can be measured makes the page ready with that size, and the terminal takes focus', () => {
	const page = loadPage();

	assert.deepEqual(page.posted, [{ t: 'ready', v: 1, cols: 120, rows: 40 }]);
	assert.equal(page.terminal.focused, true);
	assert.equal(page.terminal.cols, 120);
});

test('the page does nothing at all when it is not shown by the host', () => {
	const sandbox = { window: {}, document: { getElementById: () => { throw new Error('the page must not touch the document'); } } };

	vm.runInNewContext(read('terminal.js'), sandbox);
});

test('a window that cannot be measured keeps trying, and after a second is ready with a size that is a guess', () => {
	const page = loadPage({ measurable: false });

	assert.deepEqual(page.posted, []);
	assert.equal(page.pendingTimers(), 1);

	page.runTimers();

	assert.deepEqual(page.posted, []);

	page.clock.now = 1001;
	page.runTimers();

	assert.deepEqual(page.posted, [{ t: 'ready', v: 1, cols: 80, rows: 24 }]);
	assert.equal(page.pendingTimers(), 0, 'and it stops trying');

	page.fitBehavior.measurable = true;
	page.resizeObserved();
	page.runTimers();

	assert.deepEqual(page.posted.slice(1), [{ t: 'size', cols: 120, rows: 40 }]);
});

test('the terminal is set up with the options that the security rules and the speed rules ask for', () => {
	const { terminal } = loadPage();

	assert.equal(terminal.options.allowProposedApi, true, 'only for the Unicode 11 addon');
	assert.equal(terminal.options.scrollback, 5000);
	assert.equal(terminal.options.screenReaderMode, false);
	assert.equal('windowOptions' in terminal.options, false, 'no feature of the program that asks the window for things');
	assert.equal('windowsPty' in terminal.options, false);
	assert.equal(terminal.unicode.activeVersion, '11');
	assert.equal(terminal.addons.length, 3, 'fit, Unicode 11 and web links: no clipboard addon, no image addon');
});

test('the host switches on the screen reader mode and the pseudo-console reflow through the query string, and nothing else switches them', () => {
	assert.equal(loadPage({ search: '?sr=1' }).terminal.options.screenReaderMode, true);
	assert.equal(loadPage({ search: '?sr=0' }).terminal.options.screenReaderMode, false);
	assert.deepEqual({ ...loadPage({ search: '?winbuild=22621' }).terminal.options.windowsPty }, { backend: 'conpty', buildNumber: 22621 });

	for (const search of ['?winbuild=0', '?winbuild=-5', '?winbuild=abc', '?winbuild=1.5', '?winbuild='])
		assert.equal('windowsPty' in loadPage({ search }).terminal.options, false, search);
});

test('the theme follows the colour scheme of the window', () => {
	const dark = loadPage({ dark: true });
	const light = loadPage({ dark: false });

	assert.equal(dark.terminal.options.theme.background, '#0c0c0c');
	assert.equal(light.terminal.options.theme.background, '#ffffff');

	dark.mediaListeners[0]({ matches: false });

	assert.equal(dark.terminal.options.theme.background, '#ffffff');
});

test('what the keys make, and the emulator answers, is sent as input; bytes as binary; titles as titles', () => {
	const page = loadPage();

	page.posted.length = 0;
	page.terminal.dataListener('ls\r');
	page.terminal.binaryListener('\x01\xff');
	page.terminal.titleListener('anna@host');
	page.runTask();

	assert.deepEqual(page.posted, [
		{ t: 'title', d: 'anna@host' },
		{ t: 'input', d: 'ls\r' },
		{ t: 'binary', d: Buffer.from([1, 255]).toString('base64') },
	]);
});

test('a paste never reaches xterm.js: the page takes it over and sends it to the host as a paste', () => {
	const page = loadPage();

	page.posted.length = 0;

	const event = page.terminal.element.dispatch('paste', { clipboardData: { getData: (type) => (type === 'text/plain' ? 'echo one\r\necho two\r\n' : 'wrong') } });

	page.runTask();

	assert.equal(event.defaultPrevented, true);
	assert.equal(event.stopped, true);
	assert.equal(page.terminal.xtermOwnPaste, 0, 'xterm.js never saw the paste, so it could not turn it into input');
	assert.deepEqual(page.posted, [{ t: 'paste', d: 'echo one\r\necho two\r\n', b: false }]);
});

test('a paste says whether the program asked for bracketed paste, and a paste without text sends nothing', () => {
	const page = loadPage();

	page.posted.length = 0;
	page.terminal.modes.bracketedPasteMode = true;
	page.terminal.element.dispatch('paste', { clipboardData: { getData: () => 'x' } });
	page.terminal.element.dispatch('paste', { clipboardData: { getData: () => '' } });
	page.terminal.element.dispatch('paste', {});

	assert.deepEqual(page.posted, [{ t: 'paste', d: 'x', b: true }]);
});

test('copying is an action of the person: Ctrl+Shift+C always, Ctrl+C only with a selection; the program never gets that key', () => {
	const page = loadPage();
	const key = (init) => ({ type: 'keydown', ctrlKey: false, altKey: false, metaKey: false, shiftKey: false, code: 'KeyC', ...init });

	page.terminal.selection = 'selected text';

	assert.equal(page.terminal.keyHandler(key({ ctrlKey: true, shiftKey: true })), false);
	assert.equal(page.terminal.keyHandler(key({ ctrlKey: true })), false);
	assert.deepEqual(page.clipboard, ['selected text', 'selected text']);

	page.terminal.selection = '';

	assert.equal(page.terminal.keyHandler(key({ ctrlKey: true })), true, 'Ctrl+C without a selection is the program\'s interrupt');
	assert.equal(page.terminal.keyHandler(key({ ctrlKey: true, shiftKey: true })), false, 'nothing is selected: nothing is copied, and nothing is sent');
	assert.equal(page.terminal.keyHandler(key({ code: 'KeyV', ctrlKey: true })), true);
	assert.equal(page.terminal.keyHandler(key({ type: 'keyup', ctrlKey: true, shiftKey: true })), true);
	assert.equal(page.terminal.keyHandler(key({ ctrlKey: true, altKey: true, shiftKey: true })), true);
	assert.equal(page.clipboard.length, 2);
});

test('a link is sent only for a click that holds Ctrl or Command', () => {
	const page = loadPage();

	page.posted.length = 0;
	page.terminal.linkHandler({ ctrlKey: false, metaKey: false }, 'https://example.org/plain');
	page.terminal.linkHandler({ ctrlKey: true, metaKey: false }, 'https://example.org/ctrl');
	page.terminal.linkHandler({ ctrlKey: false, metaKey: true }, 'https://example.org/command');

	assert.deepEqual(page.posted, [{ t: 'link', u: 'https://example.org/ctrl' }, { t: 'link', u: 'https://example.org/command' }]);
});

test('output of the host is written to the terminal and acknowledged when it has been processed', () => {
	const page = loadPage();

	page.posted.length = 0;
	page.hostSays({ t: 'output', s: 1, d: 'hello' });

	assert.deepEqual(page.terminal.writes.map((write) => write.text), ['hello']);
	assert.deepEqual(page.posted, []);

	page.terminal.writes[0].done();
	page.runTask();

	assert.deepEqual(page.posted, [{ t: 'ack', s: 1 }]);
});

test('the end of the session stops the terminal from taking input', () => {
	const page = loadPage();

	page.hostSays({ t: 'end', r: 'closed', c: null });

	assert.equal(page.terminal.options.disableStdin, undefined, 'not before the screen is complete');

	for (const write of page.terminal.writes)
		write.done();

	assert.equal(page.terminal.options.disableStdin, true);
	assert.equal(page.terminal.options.cursorBlink, false);
});

test('a defect of the protocol is said once, in the terminal, in red', () => {
	const page = loadPage();

	page.hostSays('not json');
	page.hostSays('not json');
	page.hostSays({ t: 'output', s: 1, d: 'a' });
	page.hostSays({ t: 'output', s: 9, d: 'b' });

	const notes = page.terminal.writes.map((write) => write.text).filter((text) => text.includes('terminal page:'));

	assert.equal(notes.length, 2, 'one for the text that is not JSON, one for the piece out of order');
	assert.ok(notes.every((note) => note.includes('\u001b[31m')));
});

test('a message that is not a string is not read', () => {
	const page = loadPage();

	page.hostSaysRaw({ t: 'output', s: 1, d: 'object' });
	page.hostSaysRaw(undefined);
	page.hostSaysRaw(5);

	assert.deepEqual(page.terminal.writes, []);
});

test('what is dropped on the page, and the menu of the browser, do nothing', () => {
	const page = loadPage();

	for (const type of ['dragover', 'drop', 'contextmenu']) {
		const event = { defaultPrevented: false, preventDefault() { this.defaultPrevented = true; } };

		page.windowListeners[type](event);

		assert.equal(event.defaultPrevented, true, type);
	}
});
