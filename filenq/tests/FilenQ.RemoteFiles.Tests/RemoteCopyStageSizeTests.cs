// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Remote;
using FilenQ.TestSupport;

namespace FilenQ.RemoteFiles.Tests;

/// <summary>What <see cref="RemoteCopy.StageAsync"/> does with a file whose size the server does not say: a limit is only a limit when the size is known.</summary>
[TestClass]
public sealed class RemoteCopyStageSizeTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	[TestMethod]
	public async Task A_file_of_unknown_size_is_not_fetched_under_a_limit()
	{
		using TempDirectory area = new("filenq-stage-area");
		FakeRemoteSession session = new() { ReportNoSizes = true };
		_ = session.AddFile("/a.bin", 1000);

		RemoteFileException refused = await Assert.ThrowsAsync<RemoteFileException>(async () => await RemoteCopy.StageAsync(session, "/a.bin", new WorkArea(area.Path), maxBytes: 1_000_000, cancellationToken: Token));

		Assert.AreEqual(RemoteFailureReason.Unsupported, refused.Reason);
		Assert.AreEqual("/a.bin", refused.Path);
		Assert.DoesNotContain("download /a.bin", session.Calls, "nothing was downloaded: the limit could not have been kept");
		Assert.AreEqual(0, Directory.GetFileSystemEntries(area.Path).Length, "no work folder is left");
	}

	[TestMethod]
	public async Task A_file_of_unknown_size_is_fetched_when_there_is_no_limit()
	{
		using TempDirectory area = new("filenq-stage-area");
		FakeRemoteSession session = new() { ReportNoSizes = true };
		byte[] content = FakeRemoteSession.Pattern("/a.bin", 1000);
		_ = session.AddFile("/a.bin", content);

		using StagedFile staged = await RemoteCopy.StageAsync(session, "/a.bin", new WorkArea(area.Path), long.MaxValue, cancellationToken: Token);

		Assert.IsTrue(content.AsSpan().SequenceEqual(File.ReadAllBytes(staged.Path)));
	}

	[TestMethod]
	public async Task A_file_of_known_size_is_held_to_the_limit_exactly()
	{
		using TempDirectory area = new("filenq-stage-area");
		FakeRemoteSession session = new();
		_ = session.AddFile("/a.bin", 1000);
		WorkArea work = new(area.Path);

		RemoteFileException tooLarge = await Assert.ThrowsAsync<RemoteFileException>(async () => await RemoteCopy.StageAsync(session, "/a.bin", work, maxBytes: 999, cancellationToken: Token));

		Assert.AreEqual(RemoteFailureReason.Unsupported, tooLarge.Reason);

		using StagedFile staged = await RemoteCopy.StageAsync(session, "/a.bin", work, maxBytes: 1000, cancellationToken: Token);

		Assert.AreEqual(1000, new FileInfo(staged.Path).Length);
	}
}
