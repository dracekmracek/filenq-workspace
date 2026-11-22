// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Terminal.Bridge;

namespace FilenQ.Terminal.Tests.Bridge;

/// <summary>
/// The numbers of the protocol are a contract with the page: the page keeps its own copy, and the Node tests of the page compare that copy with the file
/// that holds these (<c>filenq/tests/FilenQ.TerminalPage.Tests/limits.test.cjs</c>), so that a number changed on one side alone is noticed. The other tests
/// of the bridge are written in terms of the constants (a title of the longest length is kept, one more is cut), which is right for what they check, and
/// cannot see a constant that was changed. This one pins the values that the decision record writes down, so that changing one is a decision that
/// changes this test, the page and <c>docs/DECISIONS/ADR-003-terminal-rendering.md</c> together.
/// </summary>
[TestClass]
public sealed class BridgeLimitsTests
{
	[TestMethod]
	public void The_numbers_of_the_protocol_are_the_ones_that_the_decision_record_writes_down()
	{
		Assert.AreEqual(1, BridgeLimits.ProtocolVersion);
		Assert.AreEqual(6_291_456, BridgeLimits.MaxMessageChars, "6 MiB of characters");
		Assert.AreEqual(16_384, BridgeLimits.MaxInputChars, "16 KiB of characters");
		Assert.AreEqual(1_000_000, BridgeLimits.MaxPasteChars);
		Assert.AreEqual(4096, BridgeLimits.MaxTitleChars);
		Assert.AreEqual(128, BridgeLimits.MaxShownTitleChars);
		Assert.AreEqual(2048, BridgeLimits.MaxLinkChars);
		Assert.AreEqual(4096, BridgeLimits.MaxBinaryBytes);
	}

	[TestMethod]
	public void The_limits_fit_each_other()
	{
		// A title that is shown is a cut of one that is read, and a paste is the one message that may be larger than a typed input.
		Assert.IsLessThan(BridgeLimits.MaxTitleChars, BridgeLimits.MaxShownTitleChars);
		Assert.IsLessThan(BridgeLimits.MaxPasteChars, BridgeLimits.MaxInputChars);

		// A paste of one character more than the limit is what the page sends for a larger one, so that the host can refuse it and say why. In the worst case
		// each of its characters is written as an escape of six characters (\u0001), and the message still has to be read.
		long worstPaste = 6L * (BridgeLimits.MaxPasteChars + 1);

		Assert.IsGreaterThan(worstPaste, (long)BridgeLimits.MaxMessageChars);
	}
}
