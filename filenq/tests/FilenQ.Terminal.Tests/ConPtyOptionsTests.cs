// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Terminal.Tests;

/// <summary>The settings of a terminal on this computer: what is allowed, and that a session is not started on settings that are not.</summary>
[TestClass]
public sealed class ConPtyOptionsTests
{
	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	public void The_defaults_are_valid_and_are_the_documented_ones()
	{
		ConPtyOptions options = new();

		options.Validate();

		Assert.AreEqual(1024 * 1024, options.OutputBufferLimit);
		Assert.IsNull(options.WorkingDirectory);
		Assert.AreEqual(TimeSpan.FromSeconds(5), options.ExitQuietTimeout);
		Assert.AreEqual(TimeSpan.FromSeconds(2), options.ExitGrace);
		Assert.AreEqual(TimeSpan.FromSeconds(10), options.DisposeTimeout);
		Assert.AreSame(System.Buffers.ArrayPool<byte>.Shared, options.Pool);
	}

	[TestMethod]
	public void The_output_queue_is_between_the_limits_that_the_ssh_terminal_has()
	{
		new ConPtyOptions { OutputBufferLimit = SshTerminalOptions.MinOutputBufferLimit }.Validate();
		new ConPtyOptions { OutputBufferLimit = SshTerminalOptions.MaxOutputBufferLimit }.Validate();

		_ = Assert.Throws<ArgumentOutOfRangeException>(() => new ConPtyOptions { OutputBufferLimit = SshTerminalOptions.MinOutputBufferLimit - 1 }.Validate());
		_ = Assert.Throws<ArgumentOutOfRangeException>(() => new ConPtyOptions { OutputBufferLimit = SshTerminalOptions.MaxOutputBufferLimit + 1 }.Validate());
		_ = Assert.Throws<ArgumentOutOfRangeException>(() => new ConPtyOptions { OutputBufferLimit = 0 }.Validate());
	}

	[TestMethod]
	[DataRow(@"C:\Work", true, DisplayName = "a folder on a drive")]
	[DataRow(@"C:\Work\", true, DisplayName = "a folder with a trailing backslash")]
	[DataRow(@"C:\", true, DisplayName = "the root of a drive")]
	[DataRow(@"d:/work", true, DisplayName = "forward slashes")]
	[DataRow(@"\\server\share\folder", true, DisplayName = "a folder on a share")]
	[DataRow(@"Work", false, DisplayName = "a relative folder")]
	[DataRow(@"..\Work", false, DisplayName = "a folder above")]
	[DataRow(@"", false, DisplayName = "empty")]
	[DataRow("C:\\\"Work\"", false, DisplayName = "quotation marks")]
	[DataRow("C:\\Wo\0rk", false, DisplayName = "a NUL")]
	[DataRow("C:\\Wo\nrk", false, DisplayName = "a line feed")]
	public void The_working_directory_is_a_full_path_without_quotation_marks_and_control_characters(string folder, bool valid)
	{
		ConPtyOptions options = new() { WorkingDirectory = folder };

		if (valid)
		{
			options.Validate();

			return;
		}

		ArgumentException failure = Assert.Throws<ArgumentException>(options.Validate);

		Assert.AreEqual(nameof(ConPtyOptions.WorkingDirectory), failure.ParamName);
	}

	[TestMethod]
	public void The_waits_are_positive()
	{
		_ = Assert.Throws<ArgumentOutOfRangeException>(() => new ConPtyOptions { ExitQuietTimeout = TimeSpan.Zero }.Validate());
		_ = Assert.Throws<ArgumentOutOfRangeException>(() => new ConPtyOptions { ExitQuietTimeout = TimeSpan.FromMilliseconds(-1) }.Validate());
		_ = Assert.Throws<ArgumentOutOfRangeException>(() => new ConPtyOptions { ExitGrace = TimeSpan.Zero }.Validate());
		_ = Assert.Throws<ArgumentOutOfRangeException>(() => new ConPtyOptions { ExitGrace = TimeSpan.FromMilliseconds(-1) }.Validate());
		_ = Assert.Throws<ArgumentOutOfRangeException>(() => new ConPtyOptions { DisposeTimeout = TimeSpan.Zero }.Validate());
		_ = Assert.Throws<ArgumentOutOfRangeException>(() => new ConPtyOptions { DisposeTimeout = TimeSpan.FromMilliseconds(-1) }.Validate());

		new ConPtyOptions { ExitQuietTimeout = TimeSpan.FromMilliseconds(1), ExitGrace = TimeSpan.FromMilliseconds(1), DisposeTimeout = TimeSpan.FromMilliseconds(1) }.Validate();
	}

	[TestMethod]
	public async Task A_session_is_not_started_on_settings_that_are_not_valid()
	{
		FakePseudoConsoleFactory factory = new();

		await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await ConPtySession.StartAsync(factory, ConPtyTestSupport.Shell, TerminalSize.Default, new ConPtyOptions { OutputBufferLimit = 1 }, null, TestContext.CancellationToken));
		await Assert.ThrowsAsync<ArgumentException>(async () => await ConPtySession.StartAsync(factory, ConPtyTestSupport.Shell, TerminalSize.Default, new ConPtyOptions { WorkingDirectory = "relative" }, null, TestContext.CancellationToken));

		Assert.IsNull(factory.Started, "nothing was started");

		await Assert.ThrowsAsync<ArgumentNullException>(async () => await ConPtySession.StartAsync(null!, ConPtyTestSupport.Shell, TerminalSize.Default, null, null, TestContext.CancellationToken));
		await Assert.ThrowsAsync<ArgumentNullException>(async () => await ConPtySession.StartAsync(factory, null!, TerminalSize.Default, null, null, TestContext.CancellationToken));
	}
}
