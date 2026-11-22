// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers;
using FilenQ.Terminal.Bridge;

namespace FilenQ.Terminal.Tests.Bridge;

/// <summary>What a host is given: the defaults that a person lives with, the limits that the settings keep to, and the arguments that are never accepted missing.</summary>
[TestClass]
public sealed class TerminalHostOptionsTests
{
	[TestMethod]
	public void The_defaults_are_the_ones_that_the_documents_promise()
	{
		TerminalHostOptions options = new();

		Assert.AreEqual(TimeSpan.FromSeconds(30), options.ReadyTimeout);
		Assert.AreEqual(256 * 1024, options.AckWindowChars);
		Assert.IsTrue(options.ConfirmMultiLinePaste, "a paste that holds a line break asks, unless a person has switched that off");
		Assert.AreEqual(TimeSpan.FromSeconds(10), options.DisposeTimeout);
		Assert.AreEqual(8 * 1024 * 1024, options.MaxQueuedInputBytes);
		Assert.AreSame(ArrayPool<byte>.Shared, options.Pool);

		options.Validate();
	}

	[TestMethod]
	public void The_largest_paste_fits_in_the_default_budget_for_input()
	{
		Assert.IsGreaterThan(BridgeLimits.MaxPasteChars * 4, new TerminalHostOptions().MaxQueuedInputBytes, "even a paste of the largest size, in the widest characters, is no reason to drop input");
	}

	[TestMethod]
	[DataRow(0.001)]
	[DataRow(1.0)]
	[DataRow(300.0)]
	public void A_ready_timeout_between_nothing_and_five_minutes_is_accepted(double seconds)
		=> new TerminalHostOptions { ReadyTimeout = TimeSpan.FromSeconds(seconds) }.Validate();

	[TestMethod]
	[DataRow(0.0)]
	[DataRow(-1.0)]
	[DataRow(300.001)]
	[DataRow(3600.0)]
	public void A_ready_timeout_that_is_nothing_or_longer_than_five_minutes_is_refused(double seconds)
	{
		ArgumentOutOfRangeException refused = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new TerminalHostOptions { ReadyTimeout = TimeSpan.FromSeconds(seconds) }.Validate());

		Assert.AreEqual(nameof(TerminalHostOptions.ReadyTimeout), refused.ParamName);
	}

	[TestMethod]
	public void A_ready_timeout_that_waits_for_ever_is_refused()
		=> _ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new TerminalHostOptions { ReadyTimeout = Timeout.InfiniteTimeSpan }.Validate());

	[TestMethod]
	[DataRow(1024)]
	[DataRow(16 * 1024 * 1024)]
	[DataRow(256 * 1024)]
	public void A_window_between_the_limits_is_accepted(int chars)
		=> new TerminalHostOptions { AckWindowChars = chars }.Validate();

	[TestMethod]
	[DataRow(1023)]
	[DataRow(0)]
	[DataRow(-1)]
	[DataRow(16 * 1024 * 1024 + 1)]
	[DataRow(int.MaxValue)]
	public void A_window_outside_the_limits_is_refused(int chars)
	{
		ArgumentOutOfRangeException refused = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new TerminalHostOptions { AckWindowChars = chars }.Validate());

		Assert.AreEqual("AckWindowChars", refused.ParamName, "the name of the setting that is refused, as the caller knows it");
	}

	[TestMethod]
	[DataRow(0.0)]
	[DataRow(-1.0)]
	public void A_dispose_timeout_that_is_not_positive_is_refused(double seconds)
	{
		ArgumentOutOfRangeException refused = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new TerminalHostOptions { DisposeTimeout = TimeSpan.FromSeconds(seconds) }.Validate());

		Assert.AreEqual(nameof(TerminalHostOptions.DisposeTimeout), refused.ParamName);
	}

	[TestMethod]
	[DataRow(0)]
	[DataRow(-1)]
	public void A_budget_for_input_of_nothing_is_refused(int bytes)
	{
		ArgumentOutOfRangeException refused = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new TerminalHostOptions { MaxQueuedInputBytes = bytes }.Validate());

		Assert.AreEqual("MaxQueuedInputBytes", refused.ParamName);
	}

	[TestMethod]
	public void A_budget_of_one_byte_is_accepted()
		=> new TerminalHostOptions { MaxQueuedInputBytes = 1 }.Validate();

	[TestMethod]
	public void A_pool_that_is_missing_is_refused()
	{
		ArgumentNullException refused = Assert.ThrowsExactly<ArgumentNullException>(() => new TerminalHostOptions { Pool = null! }.Validate());

		Assert.AreEqual(nameof(TerminalHostOptions.Pool), refused.ParamName);
	}

	[TestMethod]
	public async Task A_host_is_not_made_without_its_session_its_page_or_its_window_and_not_with_settings_that_are_refused()
	{
		await using FakeTerminalSession session = new();
		FakeSurface surface = new();
		FakeHostUi ui = new();

		ArgumentNullException noSession = Assert.ThrowsExactly<ArgumentNullException>(() => new TerminalHost(null!, surface, ui));
		ArgumentNullException noSurface = Assert.ThrowsExactly<ArgumentNullException>(() => new TerminalHost(session, null!, ui));
		ArgumentNullException noUi = Assert.ThrowsExactly<ArgumentNullException>(() => new TerminalHost(session, surface, null!));
		ArgumentOutOfRangeException badOptions = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new TerminalHost(session, surface, ui, new TerminalHostOptions { AckWindowChars = 1 }));

		Assert.AreEqual("session", noSession.ParamName);
		Assert.AreEqual("surface", noSurface.ParamName);
		Assert.AreEqual("ui", noUi.ParamName);
		Assert.AreEqual("AckWindowChars", badOptions.ParamName);
	}

	[TestMethod]
	public async Task A_host_is_made_with_no_settings_and_no_logger_at_all()
	{
		await using FakeTerminalSession session = new();
		await using TerminalHost host = new(session, new FakeSurface(), new FakeHostUi());

		Assert.AreEqual(0, host.CharsInFlight);
		Assert.AreEqual(0, host.QueuedInputBytes);
	}
}
