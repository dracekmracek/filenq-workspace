// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.
//
// The duties of the terminal page toward the host (ADR-003, "The bridge protocol, version 1"), run against fakes of everything that is not the bridge:
// what the page acknowledges and when, how it batches and cuts what is typed, what it does with a paste, a title, a link and a resize.
'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const path = require('node:path');

const { createBridge, Limits, wellFormed, cutText } = require(path.join(__dirname, '..', '..', '..', 'src', 'Files.App', 'Assets', 'Terminal', 'bridge-core.js'));

/** A bridge with a fake emulator, a fake host and a clock that a test moves by hand. */
function makeBridge(overrides = {}) {
	const posted = [];
	const written = [];
	const problems = [];
	const ended = [];
	const microtasks = [];
	let timers = [];
	let now = 0;
	let size = { cols: 100, rows: 30 };
	let bracketed = false;

	const bridge = createBridge({
		post: (message) => posted.push(JSON.parse(message)),
		write: (text, done) => written.push({ text, done }),
		fit: () => size,
		isBracketedPaste: () => bracketed,
		onEnded: (reason, code) => ended.push({ reason, code }),
		onProblem: (problem) => problems.push(problem),
		schedule: (work) => microtasks.push(work),
		setTimer: (work, ms) => {
			const timer = { work, due: now + ms };

			timers.push(timer);

			return timer;
		},
		clearTimer: (timer) => {
			timers = timers.filter((candidate) => candidate !== timer);
		},
		...overrides,
	});

	return {
		bridge,
		posted,
		written,
		problems,
		ended,
		setSize: (value) => { size = value; },
		setBracketed: (value) => { bracketed = value; },
		pendingTimers: () => timers.length,
		/** Runs what was scheduled for after the current task, until nothing is left. */
		runTask() {
			while (microtasks.length > 0)
				microtasks.shift()();
		},
		advance(ms) {
			now += ms;

			for (;;) {
				const due = timers.filter((timer) => timer.due <= now).sort((a, b) => a.due - b.due)[0];

				if (due === undefined)
					break;

				timers = timers.filter((timer) => timer !== due);
				due.work();
			}
		},
		/** The emulator has processed everything that was written so far, in order. */
		finishWrites() {
			for (const piece of written.splice(0))
				piece.done();
		},
	};
}

function ready(overrides) {
	const rig = makeBridge(overrides);

	assert.equal(rig.bridge.start(), true);
	rig.posted.length = 0;

	return rig;
}

const output = (s, d) => JSON.stringify({ t: 'output', s, d });

test('the page says that it is ready, once, with the version it speaks and the size it measured', () => {
	const rig = makeBridge();

	assert.equal(rig.bridge.start(), true);
	assert.equal(rig.bridge.start(), true);

	assert.deepEqual(rig.posted, [{ t: 'ready', v: 1, cols: 100, rows: 30 }]);
	assert.equal(Limits.protocolVersion, 1);
});

test('a window that cannot be measured is not ready, unless a fallback size is given', () => {
	const rig = makeBridge({ fit: () => null });

	assert.equal(rig.bridge.start(), false);
	assert.equal(rig.bridge.start(null), false);
	assert.deepEqual(rig.posted, []);

	assert.equal(rig.bridge.start({ cols: 80, rows: 24 }), true);
	assert.deepEqual(rig.posted, [{ t: 'ready', v: 1, cols: 80, rows: 24 }]);
});

test('a fallback size that the host would not accept is not used either, and a window that can be measured is never replaced by the fallback', () => {
	const unmeasurable = makeBridge({ fit: () => null });

	assert.equal(unmeasurable.bridge.start({ cols: 0, rows: 0 }), false);
	assert.equal(unmeasurable.bridge.start({ cols: 80 }), false);
	assert.deepEqual(unmeasurable.posted, []);

	const measurable = makeBridge();

	assert.equal(measurable.bridge.start({ cols: 80, rows: 24 }), true);
	assert.deepEqual(measurable.posted, [{ t: 'ready', v: 1, cols: 100, rows: 30 }]);
});

test('a size outside what the host accepts is not a size', () => {
	for (const size of [{ cols: 1, rows: 24 }, { cols: 80, rows: 0 }, { cols: 1001, rows: 24 }, { cols: 80, rows: 501 }, { cols: NaN, rows: 24 }, { cols: 80.5, rows: 24 }, { cols: '80', rows: 24 }, {}]) {
		const rig = makeBridge({ fit: () => size });

		assert.equal(rig.bridge.start(), false, JSON.stringify(size));
		assert.deepEqual(rig.posted, []);
	}

	for (const size of [{ cols: 2, rows: 1 }, { cols: 1000, rows: 500 }]) {
		const rig = makeBridge({ fit: () => size });

		assert.equal(rig.bridge.start(), true, JSON.stringify(size));
	}
});

test('before the page is ready nothing that a person or a program does is sent', () => {
	const rig = makeBridge();

	rig.bridge.input('typed');
	rig.bridge.binary('\x01');
	rig.bridge.paste('pasted');
	rig.bridge.title('title');
	rig.bridge.link('https://example.org/');
	rig.bridge.resized();
	rig.runTask();
	rig.advance(1000);

	assert.deepEqual(rig.posted, []);
});

test('a piece of output is written to the emulator and acknowledged only when the emulator has processed it', () => {
	const rig = ready();

	rig.bridge.receive(output(1, 'hello'));
	rig.runTask();

	assert.deepEqual(rig.written.map((piece) => piece.text), ['hello']);
	assert.deepEqual(rig.posted, [], 'drawn is not yet processed');

	rig.finishWrites();
	rig.runTask();

	assert.deepEqual(rig.posted, [{ t: 'ack', s: 1 }]);
});

test('pieces that are processed in one task are acknowledged with one message that names the last of them', () => {
	const rig = ready();

	rig.bridge.receive(output(1, 'a'));
	rig.bridge.receive(output(2, 'b'));
	rig.bridge.receive(output(3, 'c'));
	rig.finishWrites();
	rig.runTask();

	assert.deepEqual(rig.posted, [{ t: 'ack', s: 3 }]);

	rig.bridge.receive(output(4, 'd'));
	rig.finishWrites();
	rig.runTask();

	assert.deepEqual(rig.posted.slice(1), [{ t: 'ack', s: 4 }]);
});

test('pieces that are processed one after the other ask for one acknowledgement between them, not one each', () => {
	const tasks = [];
	const rig = ready({ schedule: (work) => tasks.push(work) });

	rig.bridge.receive(output(1, 'a'));
	rig.bridge.receive(output(2, 'b'));
	rig.bridge.receive(output(3, 'c'));
	rig.finishWrites();

	assert.equal(tasks.length, 1, 'a flood of pieces would otherwise be a flood of tasks');

	tasks.shift()();

	assert.deepEqual(rig.posted, [{ t: 'ack', s: 3 }]);
});

test('a piece that the emulator has not processed is not covered by the acknowledgement of one after it', () => {
	const rig = ready();

	rig.bridge.receive(output(1, 'a'));
	rig.bridge.receive(output(2, 'b'));

	// The emulator is done with the first only.
	rig.written.shift().done();
	rig.runTask();

	assert.deepEqual(rig.posted, [{ t: 'ack', s: 1 }]);

	rig.finishWrites();
	rig.runTask();

	assert.deepEqual(rig.posted, [{ t: 'ack', s: 1 }, { t: 'ack', s: 2 }]);
});

test('a piece that comes out of order is reported, written and acknowledged, so that a defect does not hold the program back for ever', () => {
	const rig = ready();

	rig.bridge.receive(output(1, 'a'));
	rig.bridge.receive(output(5, 'e'));
	rig.finishWrites();
	rig.runTask();

	assert.equal(rig.problems.length, 1);
	assert.match(rig.problems[0], /came where 2 was expected/);
	assert.deepEqual(rig.posted, [{ t: 'ack', s: 5 }]);
});

test('what is not a message of the host is reported and changes nothing', () => {
	const rig = ready();
	const refused = [
		'', 'not json', 'null', '[]', '1', '"output"', '{}', '{"t":"nothing"}',
		'{"t":"output"}', '{"t":"output","s":1}', '{"t":"output","d":"x"}', '{"t":"output","s":0,"d":"x"}', '{"t":"output","s":1.5,"d":"x"}',
		'{"t":"output","s":"1","d":"x"}', '{"t":"output","s":1,"d":5}', '{"t":"end"}', '{"t":"end","r":5,"c":null}', '{"t":"end","r":"closed"}', '{"t":"end","r":"closed","c":"1"}',
	];

	for (const message of refused)
		rig.bridge.receive(message);

	assert.deepEqual(rig.written, [], 'nothing reached the emulator');

	rig.finishWrites();
	rig.runTask();

	assert.equal(rig.problems.length, refused.length);
	assert.deepEqual(rig.problems.filter((problem) => !/^message is not/.test(problem)), [], 'each was refused as a message, not as a piece out of order');
	assert.deepEqual(rig.problems.slice(0, 6), [
		'message is not JSON', 'message is not JSON', 'message is not an object', 'message is not an object', 'message is not an object', 'message is not an object',
	], 'text that is not JSON, and JSON that is not an object (an array is not one), are told apart');
	assert.deepEqual(rig.ended, []);
	assert.deepEqual(rig.posted, []);
});

test('the end of the session is shown to the page after everything that was printed is on the screen', () => {
	const rig = ready();

	rig.bridge.receive(output(1, 'last words'));
	rig.bridge.receive(JSON.stringify({ t: 'end', r: 'closed', c: null }));

	assert.deepEqual(rig.ended, [], 'the output is not processed yet');

	assert.deepEqual(rig.written.map((piece) => piece.text), ['last words', '']);

	rig.finishWrites();
	rig.runTask();

	assert.deepEqual(rig.ended, [{ reason: 'closed', code: null }]);
});

test('the end of a session is reported once, with its exit code, and then nothing that is typed is sent', () => {
	const rig = ready();

	rig.bridge.receive(JSON.stringify({ t: 'end', r: 'exited', c: 3 }));
	rig.bridge.receive(JSON.stringify({ t: 'end', r: 'closed', c: null }));
	rig.bridge.input('typed after the end');
	rig.bridge.paste('pasted after the end');
	rig.bridge.title('titled after the end');
	rig.finishWrites();
	rig.runTask();

	assert.deepEqual(rig.ended, [{ reason: 'exited', code: 3 }]);
	assert.deepEqual(rig.posted, []);
});

test('typing in one task goes out as one message', () => {
	const rig = ready();

	rig.bridge.input('a');
	rig.bridge.input('b');
	rig.bridge.input('\x1b[0n');

	assert.deepEqual(rig.posted, [], 'nothing is sent in the middle of a task');

	rig.runTask();

	assert.deepEqual(rig.posted, [{ t: 'input', d: 'ab\x1b[0n' }]);
});

test('what is typed and what is binary keep their order', () => {
	const rig = ready();

	rig.bridge.input('a');
	rig.bridge.binary('\xff');
	rig.bridge.input('b');
	rig.bridge.input('c');
	rig.runTask();

	assert.deepEqual(rig.posted, [
		{ t: 'input', d: 'a' },
		{ t: 'binary', d: Buffer.from([0xff]).toString('base64') },
		{ t: 'input', d: 'bc' },
	]);
});

test('typed text longer than the host reads is cut into pieces that put together are the text', () => {
	const rig = ready();
	const text = 'a'.repeat(40000);

	rig.bridge.input(text);
	rig.runTask();

	assert.deepEqual(rig.posted.map((message) => message.d.length), [16384, 16384, 7232]);
	assert.equal(rig.posted.map((message) => message.d).join(''), text);
	assert.ok(rig.posted.every((message) => message.t === 'input'));
});

test('a piece of typed text never ends in the middle of a surrogate pair', () => {
	const rig = ready();
	const text = 'a'.repeat(Limits.maxInputChars - 1) + '\u{1F642}' + 'b';

	rig.bridge.input(text);
	rig.runTask();

	assert.equal(rig.posted.length, 2);
	assert.equal(rig.posted[0].d, 'a'.repeat(Limits.maxInputChars - 1));
	assert.equal(rig.posted[1].d, '\u{1F642}b');
});

test('an unpaired surrogate is sent as the replacement character', () => {
	const rig = ready();

	rig.bridge.input('a\ud800b\udc00c');
	rig.runTask();

	assert.deepEqual(rig.posted, [{ t: 'input', d: 'a\ufffdb\ufffdc' }]);
});

test('binary input is base64 of the bytes, in pieces of the size that the host reads', () => {
	const rig = ready();
	const bytes = Buffer.alloc(10000);

	for (let i = 0; i < bytes.length; i++)
		bytes[i] = i % 256;

	rig.bridge.binary(bytes.toString('binary'));
	rig.runTask();

	const decoded = rig.posted.map((message) => Buffer.from(message.d, 'base64'));

	assert.ok(rig.posted.every((message) => message.t === 'binary'));
	assert.deepEqual(decoded.map((piece) => piece.length), [4096, 4096, 1808]);
	assert.ok(Buffer.concat(decoded).equals(bytes));
});

test('a character of a binary string that is not a byte is cut to one, and nothing throws', () => {
	const rig = ready();

	rig.bridge.binary('\u0141\u00ff');
	rig.runTask();

	assert.deepEqual(rig.posted, [{ t: 'binary', d: Buffer.from([0x41, 0xff]).toString('base64') }]);
});

test('nothing that is empty or not text is sent as input', () => {
	const rig = ready();

	rig.bridge.input('');
	rig.bridge.input(undefined);
	rig.bridge.input(5);
	rig.bridge.binary('');
	rig.bridge.binary(null);
	rig.runTask();

	assert.deepEqual(rig.posted, []);
});

test('a paste goes to the host as it is, with whether the program asked for bracketed paste', () => {
	const rig = ready();

	rig.bridge.paste('one\r\ntwo\n');
	rig.setBracketed(true);
	rig.bridge.paste('three');

	assert.deepEqual(rig.posted, [
		{ t: 'paste', d: 'one\r\ntwo\n', b: false },
		{ t: 'paste', d: 'three', b: true },
	]);
});

test('an empty paste is not sent', () => {
	const rig = ready();

	rig.bridge.paste('');
	rig.bridge.paste(undefined);

	assert.deepEqual(rig.posted, []);
});

test('a paste of the largest size is sent whole, and a larger one is cut to one character more than the limit so that the host refuses it', () => {
	const rig = ready();

	rig.bridge.paste('p'.repeat(Limits.maxPasteChars));
	rig.bridge.paste('p'.repeat(Limits.maxPasteChars + 5000));

	assert.equal(rig.posted[0].d.length, Limits.maxPasteChars);
	assert.equal(rig.posted[1].d.length, Limits.maxPasteChars + 1, 'a part is never sent as if it were the whole');
});

test('a paste that is cut in the middle of a surrogate pair still comes out longer than the limit', () => {
	const rig = ready();

	// The pair begins at the last character that is kept.
	rig.bridge.paste('p'.repeat(Limits.maxPasteChars) + '\u{1F642}' + 'q');

	assert.equal(rig.posted[0].d.length, Limits.maxPasteChars + 1);
	assert.equal(rig.posted[0].d.at(-1), '\ufffd');
});

test('the first title goes at once, and a burst of them goes as the first and the last of it', () => {
	const rig = ready();

	rig.bridge.title('one');
	rig.bridge.title('two');
	rig.bridge.title('three');

	assert.deepEqual(rig.posted, [{ t: 'title', d: 'one' }]);

	rig.advance(99);

	assert.equal(rig.posted.length, 1);

	rig.advance(1);

	assert.deepEqual(rig.posted.slice(1), [{ t: 'title', d: 'three' }]);

	rig.advance(1000);

	assert.equal(rig.posted.length, 2, 'nothing more was waiting');

	rig.bridge.title('four');

	assert.deepEqual(rig.posted.slice(2), [{ t: 'title', d: 'four' }]);
});

test('a program that sets a title in a loop sends the host about ten messages a second', () => {
	const rig = ready();

	for (let millisecond = 0; millisecond < 1000; millisecond++) {
		rig.bridge.title('title ' + millisecond);
		rig.advance(1);
	}

	assert.ok(rig.posted.length <= 11, String(rig.posted.length));
	assert.ok(rig.posted.length >= 9, String(rig.posted.length));
});

test('an empty title is sent, because it clears the title; a long one is cut without splitting a pair', () => {
	const rig = ready();

	rig.bridge.title('');
	rig.advance(100);
	rig.bridge.title('t'.repeat(Limits.maxTitleChars - 1) + '\u{1F642}');

	assert.equal(rig.posted[0].d, '');
	assert.equal(rig.posted[1].d.length, Limits.maxTitleChars - 1);
});

test('only plain web addresses of a size that the host reads are sent as links', () => {
	const rig = ready();

	for (const link of ['javascript:alert(1)', 'file:///etc/passwd', 'ftp://example.org/', 'example.org', '', 'x'.repeat(Limits.maxLinkChars), 'https://' + 'x'.repeat(Limits.maxLinkChars), 5, null, undefined])
		rig.bridge.link(link);

	assert.deepEqual(rig.posted, []);

	rig.bridge.link('https://example.org/a?b=c#d');
	rig.bridge.link('HTTP://Example.org/');
	rig.bridge.link('https://' + 'x'.repeat(Limits.maxLinkChars - 'https://'.length));

	assert.deepEqual(rig.posted.map((message) => message.t), ['link', 'link', 'link']);
	assert.equal(rig.posted[0].u, 'https://example.org/a?b=c#d');
});

test('a size that changed is sent once the window has stopped moving', () => {
	const rig = ready();

	rig.setSize({ cols: 101, rows: 30 });
	rig.bridge.resized();
	rig.advance(50);
	rig.setSize({ cols: 120, rows: 40 });
	rig.bridge.resized();
	rig.advance(99);

	assert.deepEqual(rig.posted, []);

	rig.advance(1);

	assert.deepEqual(rig.posted, [{ t: 'size', cols: 120, rows: 40 }]);
});

test('a window that was resized to the size that the host knows says nothing', () => {
	const rig = ready();

	rig.setSize({ cols: 90, rows: 30 });
	rig.bridge.resized();
	rig.advance(100);
	rig.setSize({ cols: 100, rows: 30 });
	rig.bridge.resized();
	rig.advance(100);

	assert.deepEqual(rig.posted, [{ t: 'size', cols: 90, rows: 30 }, { t: 'size', cols: 100, rows: 30 }]);

	rig.bridge.resized();
	rig.advance(100);

	assert.equal(rig.posted.length, 2);
});

test('a window that was not measured when the page started is told to the host when it is', () => {
	const rig = makeBridge();

	rig.setSize(null);

	assert.equal(rig.bridge.start({ cols: 80, rows: 24 }), true);
	rig.posted.length = 0;

	rig.setSize({ cols: 132, rows: 43 });
	rig.bridge.resized();
	rig.advance(100);

	assert.deepEqual(rig.posted, [{ t: 'size', cols: 132, rows: 43 }]);
});

test('a size that cannot be measured after the page is ready is not sent', () => {
	const rig = ready();

	rig.setSize(null);
	rig.bridge.resized();
	rig.advance(100);
	rig.setSize({ cols: 0, rows: 0 });
	rig.bridge.resized();
	rig.advance(100);

	assert.deepEqual(rig.posted, []);
});

test('after the page is disposed nothing is sent, however late it is told to', () => {
	const rig = ready();

	rig.bridge.title('one');
	rig.bridge.title('two');
	rig.bridge.input('typed');
	rig.bridge.resized();
	rig.bridge.receive(output(1, 'x'));
	rig.posted.length = 0;

	rig.bridge.dispose();

	assert.equal(rig.pendingTimers(), 0, 'the timers were canceled, not left to find out that they are late');

	rig.finishWrites();
	rig.runTask();
	rig.advance(10000);

	assert.deepEqual(rig.posted, []);

	rig.bridge.receive(output(2, 'y'));
	rig.bridge.input('more');
	rig.bridge.paste('more');
	rig.runTask();

	assert.deepEqual(rig.posted, []);
	assert.equal(rig.written.length, 0);
});

test('well-formed text and cut text, as the page uses them', () => {
	assert.equal(wellFormed('abc'), 'abc');
	assert.equal(wellFormed('\ud800'), '\ufffd');
	assert.equal(wellFormed('\u{1F642}'), '\u{1F642}');
	assert.equal(cutText('abcdef', 3), 'abc');
	assert.equal(cutText('abc', 3), 'abc');
	assert.equal(cutText('ab\u{1F642}', 3), 'ab');
	assert.equal(cutText('a\u{1F642}', 3), 'a\u{1F642}');
});
