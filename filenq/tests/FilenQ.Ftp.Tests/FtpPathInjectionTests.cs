// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.TestSupport;

namespace FilenQ.Ftp.Tests;

/// <summary>
/// A command of the protocol is a line, so a path with a line break in it would end the command and start another. Every public method that takes a path must refuse such a path before anything is sent,
/// and the server must see exactly the text of a path that is allowed, never a decoded or altered one. The server is <see cref="FakeFtpServer"/>, which keeps every line that reached it.
/// </summary>
[TestClass]
public sealed class FtpPathInjectionTests
{
	private static readonly string[] s_hostileCharacters = ["\r", "\n", "\0", "\u0085", "\u2028", "\u2029", "\t", "\u001b", "\u007f", "\u009b"];

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	/// <summary>
	/// Paths that must never reach the server: with a control character in the middle, at the front and at the end, the classic payloads that try to say another command, and the paths that the client library would
	/// not send as written (a backslash becomes a separator, white space at the ends is cut), which would name another file than the one meant.
	/// </summary>
	private static List<string> RefusedPaths()
	{
		List<string> paths =
		[
			"/ok\r\nDELE /important",
			"/ok\nSITE CHMOD 777 /",
			"/ok\r\nQUIT",
			"/ok\u2028DELE /important",
			"/ok\u0085DELE /important",
			"/ok\r\n\r\nRNFR /important",
			"/a\\b",
			"\\a",
			"/a\\",
			"/..\\..\\etc",
			"/trail ",
			"/trail\u00a0",
			"/trail\u3000",
			"rel ",
			" rel",
			"/dir/trail /",
			"/dir/ ",
		];

		foreach (string character in s_hostileCharacters)
		{
			paths.Add($"/a{character}b");
			paths.Add($"{character}/a");
			paths.Add($"/a{character}");
			paths.Add($"rel{character}ative");
		}

		return paths;
	}

	/// <summary>Calls <paramref name="call"/> with every hostile path and checks that each was refused and that the server saw nothing of it.</summary>
	private async Task AssertRefusedBeforeAnythingIsSentAsync(Func<FtpSession, string, Task> call)
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		await using FtpSession session = await server.ConnectAsync(Token);
		string[] before = [.. server.Commands];

		foreach (string path in RefusedPaths())
		{
			ArgumentException refusal = await Assert.ThrowsAsync<ArgumentException>(() => call(session, path), $"The path {Escape(path)} was not refused.");
			Assert.IsNotNull(refusal.ParamName);
		}

		CollectionAssert.AreEqual(before, server.Commands.ToArray(), "A hostile path reached the server.");
		Assert.AreEqual(FtpSessionState.Connected, session.State);
	}

	private static string Escape(string text)
		=> string.Concat(text.Select(static c => char.IsControl(c) || c is '\u2028' or '\u2029' ? $"\\u{(int)c:x4}" : c.ToString()));

	[TestMethod]
	public Task Listing_refuses_a_hostile_path()
		=> AssertRefusedBeforeAnythingIsSentAsync(async (session, path) =>
		{
			await foreach (FtpEntry entry in session.ListAsync(path, Token))
				Assert.IsNotNull(entry);
		});

	[TestMethod]
	public Task Stat_refuses_a_hostile_path()
		=> AssertRefusedBeforeAnythingIsSentAsync((session, path) => session.StatAsync(path, Token));

	[TestMethod]
	public Task Exists_refuses_a_hostile_path()
		=> AssertRefusedBeforeAnythingIsSentAsync((session, path) => session.ExistsAsync(path, Token));

	[TestMethod]
	public Task Creating_a_folder_refuses_a_hostile_path()
		=> AssertRefusedBeforeAnythingIsSentAsync((session, path) => session.CreateDirectoryAsync(path, createParents: false, Token));

	[TestMethod]
	public Task Creating_a_folder_with_its_parents_refuses_a_hostile_path()
		=> AssertRefusedBeforeAnythingIsSentAsync((session, path) => session.CreateDirectoryAsync(path, createParents: true, Token));

	[TestMethod]
	public Task Deleting_refuses_a_hostile_path()
		=> AssertRefusedBeforeAnythingIsSentAsync((session, path) => session.DeleteAsync(path, recursive: false, Token));

	[TestMethod]
	public Task Deleting_recursively_refuses_a_hostile_path()
		=> AssertRefusedBeforeAnythingIsSentAsync((session, path) => session.DeleteAsync(path, recursive: true, Token));

	[TestMethod]
	public Task Renaming_refuses_a_hostile_old_path()
		=> AssertRefusedBeforeAnythingIsSentAsync((session, path) => session.RenameAsync(path, "/new-name", overwrite: false, Token));

	[TestMethod]
	public Task Renaming_refuses_a_hostile_new_path()
		=> AssertRefusedBeforeAnythingIsSentAsync((session, path) => session.RenameAsync("/old-name", path, overwrite: true, Token));

	[TestMethod]
	public Task Setting_permissions_refuses_a_hostile_path()
		=> AssertRefusedBeforeAnythingIsSentAsync((session, path) => session.SetPermissionsAsync(path, 0x1ED, Token));

	[TestMethod]
	public Task Setting_the_time_refuses_a_hostile_path()
		=> AssertRefusedBeforeAnythingIsSentAsync((session, path) => session.SetModifiedTimeAsync(path, DateTimeOffset.UnixEpoch, Token));

	[TestMethod]
	public Task Creating_a_file_refuses_a_hostile_path()
		=> AssertRefusedBeforeAnythingIsSentAsync((session, path) => session.CreateFileAsync(path, overwrite: true, Token));

	[TestMethod]
	public async Task Downloading_refuses_a_hostile_path()
	{
		using TempDirectory local = new("filenq-ftp-local");

		await AssertRefusedBeforeAnythingIsSentAsync((session, path) => session.DownloadFileAsync(path, local.Combine("a.bin"), cancellationToken: Token));

		Assert.IsEmpty(Directory.GetFileSystemEntries(local.Path), "A local file was made for a path that was refused.");
	}

	[TestMethod]
	public async Task Uploading_refuses_a_hostile_path()
	{
		using TempDirectory local = new("filenq-ftp-local");
		await File.WriteAllTextAsync(local.Combine("a.bin"), "content", Token);

		await AssertRefusedBeforeAnythingIsSentAsync((session, path) => session.UploadFileAsync(local.Combine("a.bin"), path, cancellationToken: Token));
	}

	[TestMethod]
	public async Task A_path_that_is_too_long_is_refused_before_anything_is_sent()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		await using FtpSession session = await server.ConnectAsync(Token);
		string[] before = [.. server.Commands];
		string tooLong = "/" + new string('a', FtpPath.MaxPathBytes);

		await Assert.ThrowsAsync<ArgumentException>(() => session.StatAsync(tooLong, Token));
		await Assert.ThrowsAsync<ArgumentException>(() => session.DeleteAsync(tooLong, recursive: false, Token));
		await Assert.ThrowsAsync<ArgumentException>(() => session.CreateFileAsync("/" + new string('b', FtpPath.MaxNameBytes + 1), overwrite: false, Token));

		CollectionAssert.AreEqual(before, server.Commands.ToArray());
	}

	[TestMethod]
	[DataRow("/")]
	[DataRow("/folder/.")]
	[DataRow("/folder/..")]
	[DataRow("..")]
	public async Task A_path_that_names_no_entry_is_no_target_for_a_delete_a_rename_or_a_write(string path)
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		await using FtpSession session = await server.ConnectAsync(Token);
		string[] before = [.. server.Commands];

		await Assert.ThrowsAsync<ArgumentException>(() => session.DeleteAsync(path, recursive: true, Token));
		await Assert.ThrowsAsync<ArgumentException>(() => session.RenameAsync(path, "/x", overwrite: false, Token));
		await Assert.ThrowsAsync<ArgumentException>(() => session.RenameAsync("/x", path, overwrite: false, Token));
		await Assert.ThrowsAsync<ArgumentException>(() => session.CreateFileAsync(path, overwrite: false, Token));

		CollectionAssert.AreEqual(before, server.Commands.ToArray(), "A path that names no entry reached the server.");
	}

	[TestMethod]
	public async Task A_line_break_written_as_text_stays_text_and_is_not_decoded_by_the_library()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		string[] names = ["/a%0d%0aDELE%20x", "/a%0D%0ADELE x", "/a%250d", "/%2e%2e", "/a;b&c"];

		foreach (string name in names)
			server.Add(name, [1, 2, 3]);

		await using FtpSession session = await server.ConnectAsync(Token);

		foreach (string name in names)
		{
			FtpEntry entry;

			try
			{
				entry = await session.StatAsync(name, Token);
			}
			catch (FtpOperationException ex)
			{
				Assert.Fail($"{name} was not found as the text that it is: {ex.Message} Commands: {string.Join(" | ", server.Commands)}");
				throw;
			}

			Assert.AreEqual(3L, entry.Size, $"{name} was not found as the text that it is.");
			Assert.Contains($"MLST {name}", server.Commands, $"The server did not receive {name} as it was written.");
		}

		Assert.DoesNotContain(static line => line.StartsWith("DELE", StringComparison.OrdinalIgnoreCase) || line.StartsWith("RNFR", StringComparison.OrdinalIgnoreCase), server.Commands);
	}

	[TestMethod]
	public async Task A_path_that_is_a_valid_name_with_spaces_and_dots_goes_to_the_server_exactly_as_written()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		string[] names = ["/with space.txt", "/ lead", "/a  b", "/.hidden", "/dots...", "/složka/žluťoučký", "/x/ y /z", "/\u200bzw", "/$HOME", "/`id`", "/$(id)", "/a%00b", "/--help", "/~", "/-", "/*star", "/?q", "/[br]", "/a\u00a0b"];

		foreach (string name in names)
			server.Add(name, [1]);

		await using FtpSession session = await server.ConnectAsync(Token);

		foreach (string name in names)
		{
			try
			{
				_ = await session.StatAsync(name, Token);
			}
			catch (FtpOperationException ex)
			{
				Assert.Fail($"{Escape(name)} was not found: {ex.Message} Commands: {string.Join(" | ", server.Commands.Select(Escape))}");
			}

			Assert.Contains($"MLST {name}", server.Commands, $"The server did not receive {name} as it was written.");
		}
	}
}
