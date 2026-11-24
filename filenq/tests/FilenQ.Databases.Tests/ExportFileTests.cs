// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;
using FilenQ.Databases.Export;

namespace FilenQ.Databases.Tests;

/// <summary>
/// The file of an export on a real file system: the rows go to a file beside the target, the target is never touched until the file is whole, and what is not committed is gone. The permission
/// tests run as the person who runs the tests, and are not run by a privileged account, which can write anywhere.
/// </summary>
[TestClass]
public sealed partial class ExportFileTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	[TestMethod]
	public async Task The_rows_go_to_a_file_beside_the_target_and_it_takes_the_place_of_the_target_when_it_is_committed()
	{
		using ExportFolder folder = new();
		string target = folder.File("out.csv");

		await using (ExportFile file = ExportFile.Create(target, overwrite: false))
		{
			Assert.IsFalse(File.Exists(target), "nothing is at the target while the file is written");
			Assert.HasCount(1, folder.Parts());
			Assert.MatchesRegex(PartName(), folder.Parts()[0]);

			await file.Stream.WriteAsync("hello"u8.ToArray(), Token);
			await file.CommitAsync(Token);

			Assert.IsEmpty(folder.Parts(), "the file that was written is the target now");
		}

		Assert.AreEqual("hello", await File.ReadAllTextAsync(target, Token));
		CollectionAssert.AreEqual(new[] { "out.csv" }, folder.Names());
	}

	[TestMethod]
	public async Task A_file_that_is_not_committed_is_deleted_when_it_is_disposed_and_the_target_was_never_there()
	{
		using ExportFolder folder = new();
		string target = folder.File("out.csv");

		await using (ExportFile file = ExportFile.Create(target, overwrite: false))
			await file.Stream.WriteAsync("half of it"u8.ToArray(), Token);

		Assert.IsEmpty(folder.Names());
	}

	[TestMethod]
	public async Task A_file_that_is_replaced_stays_as_it_was_while_the_new_one_is_written_and_when_it_is_not_committed()
	{
		using ExportFolder folder = new();
		string target = folder.File("out.csv");

		await File.WriteAllTextAsync(target, "the old file", Token);

		await using (ExportFile file = ExportFile.Create(target, overwrite: true))
		{
			await file.Stream.WriteAsync("the new file, half of it"u8.ToArray(), Token);

			Assert.AreEqual("the old file", await File.ReadAllTextAsync(target, Token), "a person who opens the file while the export runs finds the old one whole");
		}

		Assert.AreEqual("the old file", await File.ReadAllTextAsync(target, Token));
		CollectionAssert.AreEqual(new[] { "out.csv" }, folder.Names());
	}

	[TestMethod]
	public async Task A_file_that_is_replaced_is_replaced_whole_by_the_commit()
	{
		using ExportFolder folder = new();
		string target = folder.File("out.csv");

		await File.WriteAllTextAsync(target, "the old file, which is longer than the new one", Token);

		await using ExportFile file = ExportFile.Create(target, overwrite: true);

		await file.Stream.WriteAsync("new"u8.ToArray(), Token);
		await file.CommitAsync(Token);

		Assert.AreEqual("new", await File.ReadAllTextAsync(target, Token));
	}

	[TestMethod]
	public async Task A_file_that_is_there_is_not_replaced_unless_the_export_was_asked_to_and_nothing_is_made_beside_it()
	{
		using ExportFolder folder = new();
		string target = folder.File("out.csv");

		await File.WriteAllTextAsync(target, "keep me", Token);

		ExportFileException refused = Assert.ThrowsExactly<ExportFileException>(() => ExportFile.Create(target, overwrite: false));

		Assert.AreEqual(ExportFailureKind.TargetExists, refused.Kind);
		Assert.AreEqual("keep me", await File.ReadAllTextAsync(target, Token));
		CollectionAssert.AreEqual(new[] { "out.csv" }, folder.Names());
	}

	[TestMethod]
	public async Task A_file_that_appears_while_the_export_runs_is_not_replaced_by_it_unless_the_export_was_asked_to()
	{
		using ExportFolder folder = new();
		string target = folder.File("out.csv");

		await using ExportFile file = ExportFile.Create(target, overwrite: false);

		await file.Stream.WriteAsync("the export"u8.ToArray(), Token);
		await File.WriteAllTextAsync(target, "made by someone else", Token);

		ExportFileException refused = await Assert.ThrowsExactlyAsync<ExportFileException>(() => file.CommitAsync(Token));

		Assert.AreEqual(ExportFailureKind.TargetExists, refused.Kind);
		Assert.AreEqual("made by someone else", await File.ReadAllTextAsync(target, Token));
	}

	[TestMethod]
	public async Task A_commit_that_is_canceled_leaves_the_target_as_it_was_and_the_dispose_removes_the_file()
	{
		using ExportFolder folder = new();
		string target = folder.File("out.csv");
		using CancellationTokenSource canceled = new();

		await File.WriteAllTextAsync(target, "the old file", Token);

		await using (ExportFile file = ExportFile.Create(target, overwrite: true))
		{
			await file.Stream.WriteAsync("the new file"u8.ToArray(), Token);
			await canceled.CancelAsync();

			_ = await Assert.ThrowsAsync<OperationCanceledException>(() => file.CommitAsync(canceled.Token));
		}

		Assert.AreEqual("the old file", await File.ReadAllTextAsync(target, Token));
		CollectionAssert.AreEqual(new[] { "out.csv" }, folder.Names());
	}

	[TestMethod]
	public async Task A_committed_file_stays_when_the_export_file_is_disposed_and_a_second_dispose_does_nothing()
	{
		using ExportFolder folder = new();
		string target = folder.File("out.csv");
		ExportFile file = ExportFile.Create(target, overwrite: false);

		await file.Stream.WriteAsync("kept"u8.ToArray(), Token);
		await file.CommitAsync(Token);
		await file.DisposeAsync();
		await file.DisposeAsync();

		Assert.AreEqual("kept", await File.ReadAllTextAsync(target, Token));
		CollectionAssert.AreEqual(new[] { "out.csv" }, folder.Names());
	}

	[TestMethod]
	[UnsupportedOSPlatform("windows")]
	public async Task The_file_is_readable_by_its_owner_alone_on_a_system_that_has_modes_and_so_is_the_target()
	{
		if (OperatingSystem.IsWindows())
			Assert.Inconclusive("Windows gives the file the permissions of the folder; there are no modes to look at.");

		using ExportFolder folder = new();
		string target = folder.File("out.csv");

		await using ExportFile file = ExportFile.Create(target, overwrite: false);

		string part = Path.Combine(folder.Path, folder.Parts()[0]);

		Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(part));

		await file.Stream.WriteAsync("secret rows"u8.ToArray(), Token);
		await file.CommitAsync(Token);

		Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(target), "the file that was written is the one that is put in place, with its mode");
	}

	[TestMethod]
	public async Task A_file_that_nobody_else_can_open_is_held_while_it_is_written()
	{
		using ExportFolder folder = new();

		await using ExportFile file = ExportFile.Create(folder.File("out.csv"), overwrite: false);

		string part = Path.Combine(folder.Path, folder.Parts()[0]);

		_ = Assert.ThrowsExactly<IOException>(() => File.OpenRead(part).Dispose(), "the file is opened for nobody else to share");
	}

	[TestMethod]
	public void A_missing_folder_is_refused_and_not_made()
	{
		using ExportFolder folder = new();

		ExportFileException refused = Assert.ThrowsExactly<ExportFileException>(() => ExportFile.Create(folder.File("missing/deeper/out.csv"), overwrite: false));

		Assert.AreEqual(ExportFailureKind.FolderMissing, refused.Kind);
		Assert.IsEmpty(folder.Names());
	}

	[TestMethod]
	public void A_folder_where_the_file_is_to_be_is_refused_whether_or_not_the_file_may_be_replaced()
	{
		using ExportFolder folder = new();
		string target = folder.File("out.csv");

		_ = Directory.CreateDirectory(target);

		Assert.AreEqual(ExportFailureKind.TargetIsFolder, Assert.ThrowsExactly<ExportFileException>(() => ExportFile.Create(target, overwrite: false)).Kind);
		Assert.AreEqual(ExportFailureKind.TargetIsFolder, Assert.ThrowsExactly<ExportFileException>(() => ExportFile.Create(target, overwrite: true)).Kind);
		CollectionAssert.AreEqual(new[] { "out.csv" }, folder.Names());
	}

	[TestMethod]
	public void A_path_that_is_not_a_full_path_to_a_file_is_refused()
	{
		using ExportFolder folder = new();

		string[] invalid =
		[
			"out.csv",
			"./out.csv",
			"../out.csv",
			"folder/out.csv",
			string.Empty,
			"   ",
			folder.Path + Path.DirectorySeparatorChar,
			Path.GetPathRoot(folder.Path)!,
			folder.File("with\0nul.csv"),
		];

		foreach (string path in invalid)
		{
			ExportFileException refused = Assert.ThrowsExactly<ExportFileException>(() => ExportFile.Create(path, overwrite: false), $"'{path.Replace("\0", "\\0", StringComparison.Ordinal)}'");

			Assert.AreEqual(ExportFailureKind.InvalidPath, refused.Kind);
		}

		Assert.IsEmpty(folder.Names());
	}

	[TestMethod]
	public async Task A_path_with_dots_and_a_double_separator_is_taken_as_the_path_it_names()
	{
		using ExportFolder folder = new();
		string sub = Path.Combine(folder.Path, "sub");

		_ = Directory.CreateDirectory(sub);

		string roundabout = Path.Combine(folder.Path, "sub", "..", "sub") + Path.DirectorySeparatorChar + Path.DirectorySeparatorChar + "out.csv";

		await using (ExportFile file = ExportFile.Create(roundabout, overwrite: false))
		{
			Assert.HasCount(1, Directory.GetFiles(sub, "*.filenq-part"), "the part is beside the target that the path names");

			await file.Stream.WriteAsync("x"u8.ToArray(), Token);
			await file.CommitAsync(Token);
		}

		Assert.AreEqual("x", await File.ReadAllTextAsync(Path.Combine(sub, "out.csv"), Token));
	}

	[TestMethod]
	public void A_folder_that_cannot_be_written_is_refused_and_nothing_is_made_in_it()
	{
		RequireUnprivilegedUnix();

		using ExportFolder folder = new();

		folder.ReadOnly(true);

		ExportFileException refused = Assert.ThrowsExactly<ExportFileException>(() => ExportFile.Create(folder.File("out.csv"), overwrite: false));

		folder.ReadOnly(false);

		Assert.AreEqual(ExportFailureKind.AccessDenied, refused.Kind);
		Assert.IsEmpty(folder.Names());
	}

	[TestMethod]
	[UnsupportedOSPlatform("windows")]
	public async Task A_file_that_is_to_be_replaced_and_cannot_be_written_is_found_out_before_anything_is_read()
	{
		RequireUnprivilegedUnix();

		using ExportFolder folder = new();
		string target = folder.File("out.csv");

		await File.WriteAllTextAsync(target, "read-only", Token);
		File.SetUnixFileMode(target, UnixFileMode.UserRead);

		try
		{
			ExportFileException refused = Assert.ThrowsExactly<ExportFileException>(() => ExportFile.Create(target, overwrite: true));

			Assert.AreEqual(ExportFailureKind.AccessDenied, refused.Kind);
			CollectionAssert.AreEqual(new[] { "out.csv" }, folder.Names(), "no file was made beside it");
		}
		finally
		{
			File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite);
		}

		Assert.AreEqual("read-only", await File.ReadAllTextAsync(target, Token));
	}

	[TestMethod]
	public async Task A_name_that_the_file_system_cannot_have_is_told_as_a_path_that_cannot_be_used_when_the_file_is_put_in_place()
	{
		using ExportFolder folder = new();
		string target = folder.File(new string('n', 300) + ".csv");

		await using ExportFile file = ExportFile.Create(target, overwrite: false);

		await file.Stream.WriteAsync("x"u8.ToArray(), Token);

		ExportFileException refused = await Assert.ThrowsExactlyAsync<ExportFileException>(() => file.CommitAsync(Token));

		Assert.AreEqual(ExportFailureKind.InvalidPath, refused.Kind);
	}

	[TestMethod]
	public async Task The_parts_of_two_exports_to_the_same_folder_do_not_meet()
	{
		using ExportFolder folder = new();

		await using ExportFile first = ExportFile.Create(folder.File("a.csv"), overwrite: false);
		await using ExportFile second = ExportFile.Create(folder.File("b.csv"), overwrite: false);

		await first.Stream.WriteAsync("first"u8.ToArray(), Token);
		await second.Stream.WriteAsync("second"u8.ToArray(), Token);
		await first.CommitAsync(Token);
		await second.CommitAsync(Token);

		Assert.AreEqual("first", await File.ReadAllTextAsync(folder.File("a.csv"), Token));
		Assert.AreEqual("second", await File.ReadAllTextAsync(folder.File("b.csv"), Token));
	}

	[TestMethod]
	public async Task A_name_with_spaces_and_accents_and_astral_characters_is_a_name()
	{
		using ExportFolder folder = new();
		string target = folder.File("zprávy za říjen 😀.csv");

		await using (ExportFile file = ExportFile.Create(target, overwrite: false))
		{
			await file.Stream.WriteAsync(Encoding.UTF8.GetBytes("č"), Token);
			await file.CommitAsync(Token);
		}

		Assert.AreEqual("č", await File.ReadAllTextAsync(target, Token));
	}

	private static void RequireUnprivilegedUnix()
	{
		if (OperatingSystem.IsWindows())
			Assert.Inconclusive("The test takes permissions away with modes, which Windows does not have.");

		if (Environment.IsPrivilegedProcess)
			Assert.Inconclusive("A privileged account can write where the test says it cannot.");
	}

	[GeneratedRegex("^[0-9a-f]{32}\\.filenq-part$")]
	private static partial Regex PartName();
}
