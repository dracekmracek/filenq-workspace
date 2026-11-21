// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Sftp;
using FilenQ.TestSupport;

namespace FilenQ.Remote.Tests;

/// <summary>
/// Where the file view of a login starts, against a real OpenSSH server: the folder that was asked for when the server can show it, the server's own when
/// it cannot, and a failure of the connection is a failure and not a reason to start somewhere else.
/// </summary>
[TestClass]
public sealed class RemoteStartTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_folder_that_was_asked_for_is_the_start_when_the_server_can_show_it_and_the_servers_own_when_it_cannot()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		await using SftpSession session = await ConnectAsync(sshd);
		using TempDirectory directory = new("remote-start");
		Directory.CreateDirectory(directory.Combine("sub"));
		await File.WriteAllTextAsync(directory.Combine("file.txt"), "x", Token);
		string folder = directory.Path.Replace('\\', '/');

		(string Asked, string? Expected)[] cases =
		[
			(folder, folder),
			(folder + "/sub", folder + "/sub"),
			(folder + "//sub/./", folder + "/sub"),
			("  " + folder + "/sub  ", folder + "/sub"),
			(folder + "/missing", null),
			(folder + "/file.txt", null),
			(folder + "/sub/../missing", null),
			("~", ""),
			("~/filenq-no-such-folder-4f2a", null),
			("filenq-no-such-folder-4f2a", null),
			("/a\0b", null),
			("/" + new string('x', SftpPath.MaxPathBytes + 1), null),
		];

		foreach ((string asked, string? expected) in cases)
		{
			RemoteStartFolder start = await RemoteStart.ResolveAsync(session, asked, Token);

			if (expected is null)
			{
				Assert.IsTrue(start.FellBack, $"'{asked}' cannot be shown");
				Assert.AreEqual(session.InitialDirectory, start.Path, $"'{asked}'");
			}
			else
			{
				Assert.IsFalse(start.FellBack, $"'{asked}'");
				Assert.AreEqual(expected.Length is 0 ? session.InitialDirectory : expected, start.Path, $"'{asked}'");
			}
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	[DataRow(null)]
	[DataRow("")]
	[DataRow("   ")]
	public async Task Without_a_folder_the_start_is_the_servers_own_and_that_is_not_a_fall_back(string? requested)
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		await using SftpSession session = await ConnectAsync(sshd);

		RemoteStartFolder start = await RemoteStart.ResolveAsync(session, requested, Token);

		Assert.AreEqual(session.InitialDirectory, start.Path);
		Assert.IsFalse(start.FellBack);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_below_one_that_the_server_refuses_to_look_into_is_replaced_by_the_servers_own()
	{
		if (OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("Folder permissions are a Unix matter, and the test server is Unix only.");

			return;
		}

		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		await using SftpSession session = await ConnectAsync(sshd);
		using TempDirectory directory = new("remote-start-denied");
		string locked = directory.Combine("locked");
		Directory.CreateDirectory(locked);
		File.SetUnixFileMode(locked, UnixFileMode.None);

		try
		{
			RemoteStartFolder start = await RemoteStart.ResolveAsync(session, directory.Path.Replace('\\', '/') + "/locked/inside", Token);

			Assert.IsTrue(start.FellBack, "a folder that the server refuses to look into cannot be shown, and that is not a failed connection");
			Assert.AreEqual(session.InitialDirectory, start.Path);
		}
		finally
		{
			File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_session_that_is_closed_fails_instead_of_starting_somewhere_else()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		SftpSession session = await ConnectAsync(sshd);
		await session.DisposeAsync();

		_ = await Assert.ThrowsAsync<ObjectDisposedException>(async () => await RemoteStart.ResolveAsync(session, "/", Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_canceled_look_is_canceled_and_not_a_fall_back()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		await using SftpSession session = await ConnectAsync(sshd);
		using CancellationTokenSource canceled = new();
		await canceled.CancelAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await RemoteStart.ResolveAsync(session, "/", canceled.Token));
	}

	[TestMethod]
	public async Task Without_a_session_there_is_nothing_to_look_at()
		=> _ = await Assert.ThrowsAsync<ArgumentNullException>(async () => await RemoteStart.ResolveAsync(null!, "/", Token));

	private async Task<SftpSession> ConnectAsync(SshdFixture sshd)
	{
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd);

		return (await harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token)).Session;
	}
}
