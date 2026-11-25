// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Security.Cryptography;
using FilenQ.Remote;
using FilenQ.TestSupport;

namespace FilenQ.RemoteFiles.Tests;

/// <summary>
/// A file copied from a server of one protocol to a server of the same or the other one: the case that makes a file manager with two panels worth having. The data goes through the work area,
/// so nothing may depend on which protocol is on which side.
/// </summary>
[TestClass]
public sealed class RemoteCopyBetweenServersTests
{
	private static readonly DateTimeOffset s_longAgo = new(2001, 2, 3, 4, 5, 6, TimeSpan.Zero);

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	private static async Task<ContractServer> StartAsync(RemoteProtocol protocol)
		=> protocol is RemoteProtocol.Sftp ? await SftpContractServer.StartAsync() : await FtpContractServer.StartAsync();

	[TestMethod]
	[DataRow(RemoteProtocol.Sftp, RemoteProtocol.Sftp)]
	[DataRow(RemoteProtocol.Ftp, RemoteProtocol.Ftp)]
	[DataRow(RemoteProtocol.Sftp, RemoteProtocol.Ftp)]
	[DataRow(RemoteProtocol.Ftp, RemoteProtocol.Sftp)]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_is_copied_from_one_server_to_another_with_its_content_and_its_time(RemoteProtocol from, RemoteProtocol to)
	{
		await using ContractServer source = await Integration.RequireAsync(() => StartAsync(from));
		await using ContractServer destination = await Integration.RequireAsync(() => StartAsync(to));
		using TempDirectory area = new("filenq-copy-area");
		byte[] data = RandomNumberGenerator.GetBytes(2_000_000);
		File.WriteAllBytes(source.Local("a.bin"), data);
		File.SetLastWriteTimeUtc(source.Local("a.bin"), s_longAgo.UtcDateTime);
		await using IRemoteFileSession fromSession = await source.ConnectAsync(Token);
		await using IRemoteFileSession toSession = await destination.ConnectAsync(Token);

		RemoteEntry copied = await RemoteCopy.CopyAsync(fromSession, source.Remote("a.bin"), toSession, new WorkArea(area.Path), destination.RemoteRoot, "b.bin", RemoteCollision.FailIfExists, cancellationToken: Token);

		Assert.AreEqual("b.bin", copied.Name);
		Assert.AreEqual(data.Length, copied.Size);
		Assert.IsTrue(data.AsSpan().SequenceEqual(File.ReadAllBytes(destination.Local("b.bin"))));
		Assert.AreEqual(s_longAgo.UtcDateTime, File.GetLastWriteTimeUtc(destination.Local("b.bin")), "a copy keeps the time of its original");
		Assert.IsTrue(File.Exists(source.Local("a.bin")), "the original stays");
		Assert.AreEqual(1, Directory.GetFileSystemEntries(destination.LocalRoot).Length, "no temporary file is left on the destination");
		Assert.AreEqual(0, Directory.GetFileSystemEntries(area.Path).Length, "nothing is left staged");
	}

	[TestMethod]
	[DataRow(RemoteProtocol.Sftp, RemoteProtocol.Ftp)]
	[DataRow(RemoteProtocol.Ftp, RemoteProtocol.Sftp)]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_copy_between_two_protocols_reports_one_transfer_of_twice_the_size(RemoteProtocol from, RemoteProtocol to)
	{
		await using ContractServer source = await Integration.RequireAsync(() => StartAsync(from));
		await using ContractServer destination = await Integration.RequireAsync(() => StartAsync(to));
		using TempDirectory area = new("filenq-copy-area");
		const int size = 3_000_000;
		File.WriteAllBytes(source.Local("a.bin"), RandomNumberGenerator.GetBytes(size));
		await using IRemoteFileSession fromSession = await source.ConnectAsync(Token);
		await using IRemoteFileSession toSession = await destination.ConnectAsync(Token);
		List<RemoteTransferProgress> reports = [];

		_ = await RemoteCopy.CopyAsync(fromSession, source.Remote("a.bin"), toSession, new WorkArea(area.Path), destination.RemoteRoot, "b.bin", RemoteCollision.FailIfExists, new Collected(reports), Token);

		Assert.IsNotEmpty(reports);
		Assert.IsTrue(reports.All(report => report.TotalBytes == 2L * size), "every report is about the whole of both legs");
		Assert.IsTrue(reports.Zip(reports.Skip(1)).All(pair => pair.Second.BytesTransferred >= pair.First.BytesTransferred), "the numbers only grow");
		Assert.IsTrue(reports.Any(report => report.BytesTransferred < size), "the download is the first half");
		Assert.IsTrue(reports.Any(report => report.BytesTransferred > size), "the upload is the second");
		Assert.AreEqual(2L * size, reports.Max(report => report.BytesTransferred), "and the end is the whole");
	}

	[TestMethod]
	[DataRow(RemoteProtocol.Sftp, RemoteProtocol.Ftp)]
	[DataRow(RemoteProtocol.Ftp, RemoteProtocol.Sftp)]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_copy_to_a_name_that_is_taken_on_the_other_server_follows_the_rule(RemoteProtocol from, RemoteProtocol to)
	{
		await using ContractServer source = await Integration.RequireAsync(() => StartAsync(from));
		await using ContractServer destination = await Integration.RequireAsync(() => StartAsync(to));
		using TempDirectory area = new("filenq-copy-area");
		File.WriteAllText(source.Local("a.txt"), "new");
		File.WriteAllText(destination.Local("a.txt"), "old");
		await using IRemoteFileSession fromSession = await source.ConnectAsync(Token);
		await using IRemoteFileSession toSession = await destination.ConnectAsync(Token);
		WorkArea work = new(area.Path);

		RemoteFileException refused = await Assert.ThrowsAsync<RemoteFileException>(async () =>
			await RemoteCopy.CopyAsync(fromSession, source.Remote("a.txt"), toSession, work, destination.RemoteRoot, "a.txt", RemoteCollision.FailIfExists, cancellationToken: Token));

		Assert.AreEqual(RemoteFailureReason.AlreadyExists, refused.Reason);
		Assert.AreEqual("old", File.ReadAllText(destination.Local("a.txt")));

		RemoteEntry unique = await RemoteCopy.CopyAsync(fromSession, source.Remote("a.txt"), toSession, work, destination.RemoteRoot, "a.txt", RemoteCollision.GenerateUniqueName, cancellationToken: Token);

		Assert.AreEqual("a (1).txt", unique.Name);
		Assert.AreEqual("new", File.ReadAllText(destination.Local("a (1).txt")));

		_ = await RemoteCopy.CopyAsync(fromSession, source.Remote("a.txt"), toSession, work, destination.RemoteRoot, "a.txt", RemoteCollision.ReplaceExisting, cancellationToken: Token);

		Assert.AreEqual("new", File.ReadAllText(destination.Local("a.txt")));
		Assert.AreEqual(0, Directory.GetFileSystemEntries(area.Path).Length);
	}

	/// <summary>Keeps what a transfer reports, in the order it reports it: unlike <see cref="Progress{T}"/> it does not hand the reports to another thread.</summary>
	private sealed class Collected(List<RemoteTransferProgress> reports) : IProgress<RemoteTransferProgress>
	{
		public void Report(RemoteTransferProgress value)
		{
			lock (reports)
				reports.Add(value);
		}
	}
}
