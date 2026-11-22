// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Terminal.Tests;

[TestClass]
public sealed class SshTerminalOptionsTests
{
	[TestMethod]
	public void The_defaults_are_valid()
	{
		SshTerminalOptions options = new();

		options.Validate();

		Assert.AreEqual("xterm-256color", options.TerminalName);
		Assert.AreEqual(1024 * 1024, options.OutputBufferLimit);
		Assert.AreEqual(TimeSpan.FromSeconds(20), options.OpenTimeout);
	}

	[TestMethod]
	[DataRow("xterm")]
	[DataRow("xterm-256color")]
	[DataRow("vt100")]
	[DataRow("screen.linux")]
	[DataRow("rxvt_unicode+x")]
	[DataRow("A")]
	public void A_terminal_name_of_letters_digits_and_the_usual_signs_is_valid(string name)
		=> new SshTerminalOptions { TerminalName = name }.Validate();

	[TestMethod]
	[DataRow("")]
	[DataRow("xterm 256")]
	[DataRow("xterm\n")]
	[DataRow("xterm\0")]
	[DataRow("xterm;rm")]
	[DataRow("x/term")]
	[DataRow("xterm=1")]
	[DataRow("ŝterm")]
	public void A_terminal_name_with_anything_else_is_refused_because_it_goes_to_the_server_as_it_is(string name)
	{
		Assert.Throws<ArgumentException>(() => new SshTerminalOptions { TerminalName = name }.Validate());
	}

	[TestMethod]
	public void The_longest_terminal_name_is_valid_and_one_more_character_is_not()
	{
		new SshTerminalOptions { TerminalName = new string('x', SshTerminalOptions.MaxTerminalNameLength) }.Validate();

		Assert.Throws<ArgumentOutOfRangeException>(() => new SshTerminalOptions { TerminalName = new string('x', SshTerminalOptions.MaxTerminalNameLength + 1) }.Validate());
	}

	[TestMethod]
	public void A_null_terminal_name_is_refused()
	{
		Assert.Throws<ArgumentNullException>(() => new SshTerminalOptions { TerminalName = null! }.Validate());
	}

	[TestMethod]
	public void The_output_buffer_limit_must_be_between_16_KiB_and_64_MiB()
	{
		new SshTerminalOptions { OutputBufferLimit = SshTerminalOptions.MinOutputBufferLimit }.Validate();
		new SshTerminalOptions { OutputBufferLimit = SshTerminalOptions.MaxOutputBufferLimit }.Validate();

		Assert.Throws<ArgumentOutOfRangeException>(() => new SshTerminalOptions { OutputBufferLimit = SshTerminalOptions.MinOutputBufferLimit - 1 }.Validate());
		Assert.Throws<ArgumentOutOfRangeException>(() => new SshTerminalOptions { OutputBufferLimit = SshTerminalOptions.MaxOutputBufferLimit + 1 }.Validate());
		Assert.Throws<ArgumentOutOfRangeException>(() => new SshTerminalOptions { OutputBufferLimit = 0 }.Validate());
		Assert.Throws<ArgumentOutOfRangeException>(() => new SshTerminalOptions { OutputBufferLimit = -1 }.Validate());
	}

	[TestMethod]
	public void The_open_timeout_must_be_positive_and_at_most_five_minutes()
	{
		new SshTerminalOptions { OpenTimeout = TimeSpan.FromMilliseconds(1) }.Validate();
		new SshTerminalOptions { OpenTimeout = TimeSpan.FromMinutes(5) }.Validate();

		Assert.Throws<ArgumentOutOfRangeException>(() => new SshTerminalOptions { OpenTimeout = TimeSpan.Zero }.Validate());
		Assert.Throws<ArgumentOutOfRangeException>(() => new SshTerminalOptions { OpenTimeout = TimeSpan.FromMinutes(5) + TimeSpan.FromTicks(1) }.Validate());
		Assert.Throws<ArgumentOutOfRangeException>(() => new SshTerminalOptions { OpenTimeout = TimeSpan.FromSeconds(-1) }.Validate());
	}
}
