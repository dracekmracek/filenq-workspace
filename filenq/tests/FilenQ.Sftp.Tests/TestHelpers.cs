// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.RemoteFiles;

namespace FilenQ.Sftp.Tests;

/// <summary>A progress that runs its handler on the reporting thread, in order. <see cref="Progress{T}"/> posts and would let a test see reports late and unordered.</summary>
internal sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
{
	public void Report(T value)
		=> handler(value);
}

internal static class SftpTestHelpers
{
	public const long MiB = 1024 * 1024;

	public static async Task<List<SftpEntry>> ToListAsync(IAsyncEnumerable<SftpEntry> entries)
	{
		List<SftpEntry> result = [];

		await foreach (SftpEntry entry in entries)
			result.Add(entry);

		return result;
	}

	/// <summary>The names in a served folder, as the local file system sees them (the independent witness).</summary>
	public static string[] LocalNames(string directory)
		=> [.. Directory.EnumerateFileSystemEntries(directory).Select(static p => Path.GetFileName(p)).Order(StringComparer.Ordinal)];

	/// <summary>The names in the folder of a working copy without the journal and the lock that every working folder has: what a program or a save could have left there.</summary>
	public static string[] WorkingNames(string directory)
		=> [.. LocalNames(directory).Where(static name => name is not (".filenq-edit.json" or ".filenq-edit.lock"))];

	/// <summary>
	/// Ends the test as inconclusive when <paramref name="mode"/> asks for the set-group-id bit and <paramref name="folder"/> cannot hold it. The system drops that bit, without a word,
	/// from an item whose group is not one of the user's groups, and a new item takes the group of its folder: on macOS that is the case in <c>/tmp</c> (group <c>wheel</c>), which
	/// is where <see cref="Path.GetTempPath"/> points when <c>TMPDIR</c> is not set.
	/// </summary>
	public static void RequireSetGroupToStick(string folder, int mode, bool directory)
	{
		if (!((UnixFileMode)mode).HasFlag(UnixFileMode.SetGroup))
			return;

		string probe = Path.Combine(folder, "setgid-probe-" + Guid.NewGuid().ToString("N"));

		if (directory)
			_ = Directory.CreateDirectory(probe);
		else
			File.WriteAllText(probe, string.Empty);

		try
		{
			File.SetUnixFileMode(probe, (UnixFileMode)mode);

			if (!File.GetUnixFileMode(probe).HasFlag(UnixFileMode.SetGroup))
				Assert.Inconclusive($"The system drops the set-group-id bit in '{folder}', because the group of the folder is not one of this user's groups. Run with TMPDIR set to a folder of your own.");
		}
		finally
		{
			if (directory)
				Directory.Delete(probe);
			else
				File.Delete(probe);
		}
	}

	/// <summary>Cancels <paramref name="source"/> when a transfer has moved <paramref name="bytes"/>, to stop it at a known point.</summary>
	public static IProgress<SftpTransferProgress> CancelAt(long bytes, CancellationTokenSource source)
		=> new SyncProgress<SftpTransferProgress>(progress =>
		{
			if (progress.BytesTransferred >= bytes)
				source.Cancel();
		});

	/// <summary>The same for a transfer made through the interface that every protocol shares, as an edit session does.</summary>
	public static IProgress<RemoteTransferProgress> CancelEditAt(long bytes, CancellationTokenSource source)
		=> new SyncProgress<RemoteTransferProgress>(progress =>
		{
			if (progress.BytesTransferred >= bytes)
				source.Cancel();
		});
}

/// <summary>Freezes the server (see <see cref="FilenQ.TestSupport.SshdFixture.FreezeServerAsync"/>) when a transfer has moved a given number of bytes.</summary>
internal sealed class ServerFreezer(SftpServer server, long atBytes) : IProgress<SftpTransferProgress>
{
	private readonly TaskCompletionSource _frozen = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private int _started;

	/// <summary>Completes when the server is frozen, and fails when it could not be.</summary>
	public Task Frozen
		=> _frozen.Task;

	public void Report(SftpTransferProgress progress)
	{
		if (progress.BytesTransferred < atBytes || Interlocked.Exchange(ref _started, 1) is not 0)
			return;

		_ = Task.Run(server.Sshd.FreezeServerAsync).ContinueWith(
			finished =>
			{
				if (finished.IsFaulted)
					_frozen.TrySetException(finished.Exception.InnerExceptions);
				else
					_frozen.TrySetResult();
			},
			TaskScheduler.Default);
	}
}
