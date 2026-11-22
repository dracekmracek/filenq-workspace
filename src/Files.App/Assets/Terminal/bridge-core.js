// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.
//
// The part of the terminal page that speaks the bridge protocol (docs/DECISIONS/ADR-003-terminal-rendering.md, "The bridge protocol, version 1"): what
// the page owes the host, and nothing else. It knows nothing of the DOM, of xterm.js or of WebView2; everything it needs is passed in, so that node runs
// it against fakes (filenq/tests/FilenQ.TerminalPage.Tests) and the host's rules can be read next to the duties that answer them.
'use strict';

(function (root, factory) {
	const api = factory();

	if (typeof module === 'object' && module.exports)
		module.exports = api;
	else
		root.FilenQBridge = api;
}(typeof globalThis === 'undefined' ? this : globalThis, function () {
	// The numbers of filenq/src/FilenQ.Terminal/Bridge/BridgeLimits.cs: a test reads that file and compares.
	const Limits = Object.freeze({
		protocolVersion: 1,
		maxInputChars: 16 * 1024,
		maxPasteChars: 1000000,
		maxTitleChars: 4096,
		maxLinkChars: 2048,
		maxBinaryBytes: 4096,
		// filenq/src/FilenQ.Terminal/TerminalSize.cs
		minColumns: 2,
		maxColumns: 1000,
		minRows: 1,
		maxRows: 500,
	});

	// A program can set a title in a loop: at most about ten of them a second go to the host.
	const TitleWindowMs = 100;

	// A window that is being dragged says so many times: the host is told when it has stopped moving.
	const SizeDelayMs = 100;

	const WebLink = /^https?:\/\//i;

	/** Valid UTF-16: an unpaired surrogate (which JSON.stringify would escape, and the host refuses) becomes U+FFFD. */
	function wellFormed(text) {
		if (typeof text.toWellFormed === 'function')
			return text.toWellFormed();

		return text.replace(/[\ud800-\udbff](?![\udc00-\udfff])|(?<![\ud800-\udbff])[\udc00-\udfff]/g, '\ufffd');
	}

	/** At most max characters, never cutting a surrogate pair in two. */
	function cutText(text, max) {
		if (text.length <= max)
			return text;

		let end = max;

		if (isHighSurrogate(text.charCodeAt(end - 1)) && isLowSurrogate(text.charCodeAt(end)))
			end--;

		return text.slice(0, end);
	}

	function isHighSurrogate(unit) {
		return unit >= 0xd800 && unit <= 0xdbff;
	}

	function isLowSurrogate(unit) {
		return unit >= 0xdc00 && unit <= 0xdfff;
	}

	/**
	 * The bridge of one page.
	 *
	 * @param {object} options
	 * @param {(message: string) => void} options.post Sends one message (a string) to the host.
	 * @param {(text: string, done: () => void) => void} options.write Gives text to the emulator and calls done when the emulator has processed it.
	 * @param {() => ({cols: number, rows: number} | null)} options.fit Makes the emulator as large as the window allows and returns its size; null when that cannot be measured yet.
	 * @param {() => boolean} options.isBracketedPaste Whether the program asked for bracketed paste.
	 * @param {(reason: string, code: number | null) => void} options.onEnded The session ended, and everything that it printed is on the screen.
	 * @param {(problem: string) => void} options.onProblem The host sent something that the protocol does not allow: a defect, never a reason to stop.
	 * @param {(work: () => void) => void} options.schedule Runs work after the synchronous work of the moment (queueMicrotask).
	 * @param {(work: () => void, ms: number) => any} options.setTimer
	 * @param {(timer: any) => void} options.clearTimer
	 */
	function createBridge(options) {
		const { post, write, fit, isBracketedPaste, onEnded, onProblem, schedule, setTimer, clearTimer } = options;

		let readySent = false;
		let ended = false;
		let disposed = false;

		// Output: pieces are numbered from 1; a piece is acknowledged when the emulator has processed it, and one message acknowledges all up to it.
		let expectedPiece = 1;
		let processedPiece = 0;
		let acknowledgedPiece = 0;
		let acknowledgeScheduled = false;

		// Input: what the keys make in one task goes out as one message (or as pieces of the largest size), in the order that it was made.
		const outgoing = [];
		let flushScheduled = false;

		let titleTimer = null;
		let pendingTitle = null;

		let sentSize = null;
		let sizeTimer = null;

		function send(message) {
			post(JSON.stringify(message));
		}

		/**
		 * Says that the page is ready, with the size that it measured, or with the fallback when it cannot be measured (a window that is not shown). False when
		 * there is neither: the caller tries again.
		 */
		function start(fallback) {
			if (readySent || disposed)
				return readySent;

			const measured = fit();
			const size = isUsableSize(measured) ? measured : fallback;

			if (!isUsableSize(size))
				return false;

			readySent = true;
			sentSize = size;
			send({ t: 'ready', v: Limits.protocolVersion, cols: size.cols, rows: size.rows });

			return true;
		}

		function isUsableSize(size) {
			return size !== null
				&& typeof size === 'object'
				&& Number.isInteger(size.cols) && size.cols >= Limits.minColumns && size.cols <= Limits.maxColumns
				&& Number.isInteger(size.rows) && size.rows >= Limits.minRows && size.rows <= Limits.maxRows;
		}

		/** Takes a message from the host. A message that does not fit the protocol is reported and ignored. */
		function receive(text) {
			if (disposed)
				return;

			let message;

			try {
				message = JSON.parse(text);
			} catch {
				onProblem('message is not JSON');

				return;
			}

			if (message === null || typeof message !== 'object' || Array.isArray(message)) {
				onProblem('message is not an object');

				return;
			}

			if (message.t === 'output' && Number.isSafeInteger(message.s) && message.s >= 1 && typeof message.d === 'string') {
				output(message.s, message.d);
			} else if (message.t === 'end' && typeof message.r === 'string' && (message.c === null || Number.isInteger(message.c))) {
				end(message.r, message.c);
			} else {
				onProblem('message is not output or end');
			}
		}

		function output(piece, text) {
			if (piece !== expectedPiece)
				onProblem('output piece ' + piece + ' came where ' + expectedPiece + ' was expected');

			// What arrives is written and acknowledged all the same: stopping would hold the program back for ever, over a defect that cannot be mended here.
			expectedPiece = piece + 1;

			write(text, function () {
				processedPiece = Math.max(processedPiece, piece);
				scheduleAcknowledgement();
			});
		}

		function scheduleAcknowledgement() {
			if (acknowledgeScheduled || disposed)
				return;

			acknowledgeScheduled = true;
			schedule(function () {
				acknowledgeScheduled = false;

				if (disposed || processedPiece <= acknowledgedPiece)
					return;

				acknowledgedPiece = processedPiece;
				send({ t: 'ack', s: processedPiece });
			});
		}

		function end(reason, code) {
			if (ended)
				return;

			ended = true;
			outgoing.length = 0;

			// An empty write is processed after everything that was written before it.
			write('', function () {
				if (!disposed)
					onEnded(reason, code);
			});
		}

		/** What the keys make, or the emulator answers to a program's question. */
		function input(data) {
			if (typeof data === 'string' && data.length > 0)
				enqueue(false, data);
		}

		/** Bytes that are not text: a binary string, one character per byte. */
		function binary(data) {
			if (typeof data === 'string' && data.length > 0)
				enqueue(true, data);
		}

		function enqueue(isBinary, data) {
			if (!readySent || ended || disposed)
				return;

			const last = outgoing[outgoing.length - 1];

			if (last !== undefined && last.isBinary === isBinary)
				last.data += data;
			else
				outgoing.push({ isBinary, data });

			if (!flushScheduled) {
				flushScheduled = true;
				schedule(flush);
			}
		}

		function flush() {
			flushScheduled = false;

			if (disposed)
				return;

			for (const item of outgoing.splice(0)) {
				if (item.isBinary)
					sendBinary(item.data);
				else
					sendText(item.data);
			}
		}

		function sendText(text) {
			let rest = text;

			while (rest.length > 0) {
				const piece = cutText(rest, Limits.maxInputChars);

				rest = rest.slice(piece.length);
				send({ t: 'input', d: wellFormed(piece) });
			}
		}

		function sendBinary(data) {
			for (let at = 0; at < data.length; at += Limits.maxBinaryBytes) {
				const piece = data.slice(at, at + Limits.maxBinaryBytes);
				let bytes = '';

				// One character is one byte, whatever the emulator put there.
				for (let i = 0; i < piece.length; i++)
					bytes += String.fromCharCode(piece.charCodeAt(i) & 0xff);

				send({ t: 'binary', d: btoa(bytes) });
			}
		}

		/** The person pasted. The text goes to the host as it is: the host cleans it and asks the person before anything reaches the program. */
		function paste(text) {
			if (!readySent || ended || disposed || typeof text !== 'string' || text.length === 0)
				return;

			// A paste that is too large is cut to one character more than the limit and never to a size that the host would accept: the host refuses it and
			// tells the person, where a part sent as if it were the whole would be run.
			const cut = text.length > Limits.maxPasteChars ? text.slice(0, Limits.maxPasteChars + 1) : text;

			send({ t: 'paste', d: wellFormed(cut), b: isBracketedPaste() === true });
		}

		/** A title that the program set: the first goes out at once, the rest of a burst as one at the end of it. */
		function title(text) {
			if (!readySent || ended || disposed || typeof text !== 'string')
				return;

			const cut = cutText(text, Limits.maxTitleChars);

			if (titleTimer === null) {
				sendTitle(cut);
				titleTimer = setTimer(titleWindowEnded, TitleWindowMs);
			} else {
				pendingTitle = cut;
			}
		}

		function titleWindowEnded() {
			titleTimer = null;

			if (pendingTitle === null || disposed)
				return;

			const text = pendingTitle;

			pendingTitle = null;
			sendTitle(text);
			titleTimer = setTimer(titleWindowEnded, TitleWindowMs);
		}

		function sendTitle(text) {
			send({ t: 'title', d: wellFormed(text) });
		}

		/** The person clicked a link (with Ctrl or Command): the host checks it again and asks the person. */
		function link(url) {
			if (!readySent || disposed || typeof url !== 'string' || url.length === 0 || url.length > Limits.maxLinkChars || !WebLink.test(url))
				return;

			send({ t: 'link', u: wellFormed(url) });
		}

		/** The window was resized: the host is told the new size once it has stopped changing. */
		function resized() {
			if (!readySent || disposed)
				return;

			if (sizeTimer !== null)
				clearTimer(sizeTimer);

			sizeTimer = setTimer(function () {
				sizeTimer = null;

				const size = fit();

				if (!isUsableSize(size) || (sentSize !== null && size.cols === sentSize.cols && size.rows === sentSize.rows))
					return;

				sentSize = size;
				send({ t: 'size', cols: size.cols, rows: size.rows });
			}, SizeDelayMs);
		}

		function dispose() {
			disposed = true;

			if (titleTimer !== null)
				clearTimer(titleTimer);

			if (sizeTimer !== null)
				clearTimer(sizeTimer);

			titleTimer = null;
			sizeTimer = null;
			outgoing.length = 0;
		}

		return { start, receive, input, binary, paste, title, link, resized, dispose };
	}

	return { createBridge, Limits, wellFormed, cutText };
}));
