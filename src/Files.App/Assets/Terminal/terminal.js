// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.
//
// The terminal page: xterm.js (vendor/) wired to the host through bridge-core.js. Nothing here is a decision about what is safe: the host reads
// every message strictly and does the cleaning and the asking (docs/DECISIONS/ADR-003-terminal-rendering.md). This script only has to keep its duties
// (acknowledge what was drawn, take the paste over from xterm.js, never send what nobody typed) and to do nothing else.
//
// Query string of the page, set by the host: sr=1 when a screen reader is running (xterm.js then builds its accessibility tree: it costs speed),
// winbuild=<number> when the session is a local Windows pseudo-console (xterm.js reflows lines differently on old builds).
'use strict';

(function () {
	const webview = window.chrome && window.chrome.webview;

	// Opened in a browser, or anywhere else than in the host: there is nobody to talk to, and nothing is drawn.
	if (!webview)
		return;

	const query = new URLSearchParams(window.location.search);
	const container = document.getElementById('terminal');
	const darkQuery = window.matchMedia('(prefers-color-scheme: dark)');

	const themes = {
		dark: {
			background: '#0c0c0c',
			foreground: '#cccccc',
			cursor: '#ffffff',
			selectionBackground: '#264f78',
		},
		light: {
			background: '#ffffff',
			foreground: '#1e1e1e',
			cursor: '#1e1e1e',
			selectionBackground: '#add6ff',
		},
	};

	const options = {
		// Only for the Unicode 11 addon, which needs terminal.unicode: the flag gates the JavaScript API of this script, and no escape sequence reaches it.
		allowProposedApi: true,
		// Not measured: a bound, so that a program that prints for hours does not grow the page without end.
		scrollback: 5000,
		cursorBlink: true,
		fontFamily: '"Cascadia Mono", Consolas, "Courier New", monospace',
		fontSize: 14,
		screenReaderMode: query.get('sr') === '1',
		theme: darkQuery.matches ? themes.dark : themes.light,
	};

	const windowsBuild = Number(query.get('winbuild'));

	if (Number.isInteger(windowsBuild) && windowsBuild > 0)
		options.windowsPty = { backend: 'conpty', buildNumber: windowsBuild };

	const terminal = new Terminal(options);
	const fitAddon = new FitAddon.FitAddon();

	terminal.loadAddon(fitAddon);
	terminal.loadAddon(new Unicode11Addon.Unicode11Addon());
	terminal.unicode.activeVersion = '11';

	const reported = new Set();

	const bridge = FilenQBridge.createBridge({
		post: function (message) {
			webview.postMessage(message);
		},
		write: function (text, done) {
			terminal.write(text, done);
		},
		fit: function () {
			if (!fitAddon.proposeDimensions())
				return null;

			fitAddon.fit();

			return { cols: terminal.cols, rows: terminal.rows };
		},
		isBracketedPaste: function () {
			return terminal.modes.bracketedPasteMode;
		},
		onEnded: function () {
			terminal.options.disableStdin = true;
			terminal.options.cursorBlink = false;
		},
		onProblem: function (problem) {
			// A defect of the host or of this page, which no person can mend: said once in the terminal, where a developer sees it.
			if (reported.has(problem))
				return;

			reported.add(problem);
			terminal.write('\r\n\u001b[31m[terminal page: ' + problem + ']\u001b[0m\r\n');
		},
		schedule: function (work) {
			queueMicrotask(work);
		},
		setTimer: function (work, ms) {
			return window.setTimeout(work, ms);
		},
		clearTimer: function (timer) {
			window.clearTimeout(timer);
		},
	});

	terminal.loadAddon(new WebLinksAddon.WebLinksAddon(function (event, uri) {
		// A click that also holds Ctrl (or Command): a plain click is how text is selected.
		if (event.ctrlKey || event.metaKey)
			bridge.link(uri);
	}));

	terminal.open(container);

	terminal.onData(bridge.input);
	terminal.onBinary(bridge.binary);
	terminal.onTitleChange(bridge.title);

	// xterm.js would turn a paste into input, which skips what the host does with a paste: the paste event is taken over before xterm.js sees it.
	terminal.element.addEventListener('paste', function (event) {
		event.preventDefault();
		event.stopImmediatePropagation();
		bridge.paste(event.clipboardData ? event.clipboardData.getData('text/plain') : '');
	}, true);

	// Copying is an action of the person, and never an escape sequence of the program (there is no clipboard addon, and OSC 52 is not handled).
	terminal.attachCustomKeyEventHandler(function (event) {
		const copy = event.type === 'keydown'
			&& event.ctrlKey && !event.altKey && !event.metaKey
			&& event.code === 'KeyC'
			&& (event.shiftKey || terminal.hasSelection());

		if (!copy)
			return true;

		const text = terminal.getSelection();

		if (text.length > 0)
			navigator.clipboard.writeText(text).catch(function () { });

		return false;
	});

	// Nothing that is dropped on the page, and no menu of the browser, is of any use to a terminal: dropping a file must not navigate away.
	window.addEventListener('dragover', function (event) { event.preventDefault(); });
	window.addEventListener('drop', function (event) { event.preventDefault(); });
	window.addEventListener('contextmenu', function (event) { event.preventDefault(); });

	darkQuery.addEventListener('change', function (event) {
		terminal.options.theme = event.matches ? themes.dark : themes.light;
	});

	new ResizeObserver(function () { bridge.resized(); }).observe(container);

	webview.addEventListener('message', function (event) {
		if (typeof event.data === 'string')
			bridge.receive(event.data);
	});

	// The page says that it is ready when it can measure itself; a window that is not shown cannot be measured, and after a second it is ready with a
	// size that is a guess, which the first real measurement replaces (the host's wait for it is bounded).
	const startedAt = Date.now();

	(function startWhenMeasurable() {
		if (bridge.start(Date.now() - startedAt > 1000 ? { cols: 80, rows: 24 } : null))
			return;

		window.setTimeout(startWhenMeasurable, 50);
	}());

	terminal.focus();
}());
