// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.RemoteFiles;
using FilenQ.TestSupport;
using static FilenQ.Ftp.Tests.FtpTestHelpers;

namespace FilenQ.Ftp.Tests;

/// <summary>What a session writes to its log: counts, sizes and reasons, and nothing that a person typed or that a server wrote.</summary>
[TestClass]
public sealed class FtpLogContentTests
{
	private static readonly FtpServerOptions s_plain = new() { Mode = FtpServerMode.Plain };

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Closing_a_session_twice_logs_the_closing_once()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		CapturingLogger logger = new();
		FtpSession session = await server.ConnectAsync(Token, logger: logger);

		await session.DisposeAsync();
		await session.DisposeAsync();

		Assert.HasCount(1, logger.Messages.Where(static text => text.Contains("closed.", StringComparison.Ordinal)), string.Join(" | ", logger.Messages));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_change_of_permissions_logs_how_many_items_it_changed_left_out_and_failed_and_no_path_or_name()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		_ = Directory.CreateDirectory(server.Path("Zq-secret-tree"));
		File.WriteAllText(server.Path("Zq-secret-tree/Zq-secret-file.txt"), "x");
		File.CreateSymbolicLink(server.Path("Zq-secret-tree/Zq-secret-link"), "Zq-secret-file.txt");
		CapturingLogger logger = new();
		FtpSession session = await server.ConnectAsync(Token, logger: logger);

		PermissionChangeResult result = await ((IRemoteFileSession)session).ChangePermissionsAsync("/Zq-secret-tree", PermissionChange.Exact(Convert.ToInt32("700", 8)), new PermissionChangeOptions { Recursive = true }, cancellationToken: Token);
		await session.DisposeAsync();

		Assert.AreEqual((2, 0, 1, 0), (result.Changed, result.Unchanged, result.LinksSkipped, result.FailuresTotal));

		string[] logged = [.. logger.Messages];

		Assert.HasCount(1, logged.Where(static text => text.StartsWith("Change of permissions on ", StringComparison.Ordinal)), string.Join(" | ", logged));
		Assert.IsTrue(logged.Any(static text => text.Contains(" finished: 2 changed, 0 as wanted already, 1 left out, 0 failed.", StringComparison.Ordinal)), string.Join(" | ", logged));

		foreach (string text in logged)
			Assert.IsFalse(text.Contains("Zq-secret", StringComparison.Ordinal), $"The log carries a name: {text}");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_log_of_a_session_holds_no_path_no_name_no_password_and_nothing_the_server_wrote()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		using TempDirectory local = new("filenq-ftp-log");
		CapturingLogger logger = new();
		File.WriteAllText(local.Combine("Zq-secret-upload.txt"), "Zq-secret-content");
		File.WriteAllText(server.Path("Zq-secret-bad\\name.txt"), "x");
		FtpSession session = await server.ConnectAsync(Token, logger: logger);

		await session.CreateDirectoryAsync("/Zq-secret-folder", cancellationToken: Token);
		await session.UploadFileAsync(local.Combine("Zq-secret-upload.txt"), "/Zq-secret-folder/Zq-secret-upload.txt", cancellationToken: Token);
		List<FtpEntry> root = await session.ListAsync("/", Token).ReadAsync(Token);
		await session.StatAsync("/Zq-secret-folder/Zq-secret-upload.txt", Token);
		await session.DownloadFileAsync("/Zq-secret-folder/Zq-secret-upload.txt", local.Combine("Zq-secret-download.txt"), cancellationToken: Token);
		await session.RenameAsync("/Zq-secret-folder/Zq-secret-upload.txt", "/Zq-secret-folder/Zq-secret-renamed.txt", cancellationToken: Token);
		FtpOperationException missing = await Assert.ThrowsAsync<FtpOperationException>(() => session.StatAsync("/Zq-secret-missing", Token));
		FtpOperationException notThere = await Assert.ThrowsAsync<FtpOperationException>(
			() => session.DownloadFileAsync("/Zq-secret-missing.txt", local.Combine("Zq-secret-nothing.txt"), cancellationToken: Token));
		await session.DeleteAsync("/Zq-secret-folder", recursive: true, cancellationToken: Token);
		await session.DisposeAsync();

		Assert.AreEqual(FtpFailureReason.NotFound, missing.Reason);
		Assert.AreEqual(FtpFailureReason.NotFound, notThere.Reason);
		Assert.HasCount(1, root.Where(static entry => entry.Name.StartsWith("Zq-secret-f", StringComparison.Ordinal)), "The listing did not show the folder that was made.");

		string[] logged = [.. logger.Messages];
		string[] forbidden = [FtpServerFixture.UserName, server.Fixture.Password, "Zq-secret", "Zq-secret-bad", "No such file"];

		// What the log must say, so that the check below is not a check of an empty log.
		Assert.IsTrue(logged.Any(static text => text.StartsWith("FTP session to ", StringComparison.Ordinal) && text.Contains("is open", StringComparison.Ordinal)), "The opening is not logged.");
		Assert.IsTrue(logged.Any(static text => text.StartsWith("Uploaded 17 bytes", StringComparison.Ordinal)), "The upload is not logged with its size.");
		Assert.IsTrue(logged.Any(static text => text.StartsWith("Downloaded 17 bytes", StringComparison.Ordinal)), "The download is not logged with its size.");
		Assert.IsTrue(logged.Any(static text => text.StartsWith("Skipped 1 entries", StringComparison.Ordinal)), "The name that cannot be a file name is not counted.");
		Assert.IsTrue(logged.Any(static text => text.Contains("closed.", StringComparison.Ordinal)), "The closing is not logged.");

		foreach (string text in logged)
		{
			foreach (string word in forbidden)
				Assert.IsFalse(text.Contains(word, StringComparison.Ordinal), $"The log carries '{word}': {text}");
		}

		foreach (FtpOperationException failure in new[] { missing, notThere })
		{
			Assert.IsFalse(failure.Message.Contains("Zq-secret", StringComparison.Ordinal), "A message names a path: " + failure.Message);
			Assert.IsFalse(failure.Message.Contains(server.Fixture.Password, StringComparison.Ordinal), "A message carries the password.");
		}
	}
}
