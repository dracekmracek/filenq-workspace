// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.
//
// The page and the host each hold the numbers of the protocol; these tests read the C# files and compare, so that one side cannot be changed alone.
'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');

const repository = path.join(__dirname, '..', '..', '..');
const { Limits } = require(path.join(repository, 'src', 'Files.App', 'Assets', 'Terminal', 'bridge-core.js'));

/** The `public const int` declarations of a C# file, with products of integers (`6 * 1024 * 1024`) and digit separators evaluated. */
function constantsOf(file) {
	const source = fs.readFileSync(path.join(repository, file), 'utf8');
	const constants = {};

	for (const match of source.matchAll(/(?:public|internal) const int (\w+) = ([0-9_ *]+);/g)) {
		const factors = match[2].replace(/_/g, '').split('*').map((factor) => Number(factor.trim()));

		assert.ok(factors.every(Number.isInteger), match[0]);
		constants[match[1]] = factors.reduce((product, factor) => product * factor, 1);
	}

	return constants;
}

const bridge = constantsOf('filenq/src/FilenQ.Terminal/Bridge/BridgeLimits.cs');
const size = constantsOf('filenq/src/FilenQ.Terminal/TerminalSize.cs');

test('the limits of the page are the limits of the host', () => {
	assert.equal(Limits.protocolVersion, bridge.ProtocolVersion);
	assert.equal(Limits.maxInputChars, bridge.MaxInputChars);
	assert.equal(Limits.maxPasteChars, bridge.MaxPasteChars);
	assert.equal(Limits.maxTitleChars, bridge.MaxTitleChars);
	assert.equal(Limits.maxLinkChars, bridge.MaxLinkChars);
	assert.equal(Limits.maxBinaryBytes, bridge.MaxBinaryBytes);
});

test('the sizes that the page may report are the sizes that the host accepts', () => {
	assert.equal(Limits.minColumns, size.MinColumns);
	assert.equal(Limits.maxColumns, size.MaxColumns);
	assert.equal(Limits.minRows, size.MinRows);
	assert.equal(Limits.maxRows, size.MaxRows);
});

test('the largest message that the page sends is shorter than the longest that the host reads, even when every character has to be escaped', () => {
	const worst = '\u0001';
	const longest = [
		{ t: 'paste', d: worst.repeat(Limits.maxPasteChars + 1), b: true },
		{ t: 'input', d: worst.repeat(Limits.maxInputChars), },
		{ t: 'title', d: worst.repeat(Limits.maxTitleChars) },
		{ t: 'link', u: worst.repeat(Limits.maxLinkChars) },
		{ t: 'binary', d: Buffer.alloc(Limits.maxBinaryBytes, 0xff).toString('base64') },
	].map((message) => JSON.stringify(message).length);

	assert.ok(Math.max(...longest) <= bridge.MaxMessageChars, `${Math.max(...longest)} > ${bridge.MaxMessageChars}`);
	assert.ok(Math.max(...longest) > bridge.MaxMessageChars - 1024 * 1024, 'the message limit leaves room, and not an absurd amount');
});
