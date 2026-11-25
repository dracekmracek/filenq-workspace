// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Runtime.CompilerServices;
using System.Text;

namespace FilenQ.RemoteFiles.Tests;

/// <summary>
/// A server's file system in memory behind <see cref="IRemoteFileSession"/>, for the tests of what sits on top of the interface (the folder transfers): every call is logged in <see cref="Calls"/>, and a
/// script (<see cref="Script"/>) can make any call fail or react, so that the failures that are hard to bring about on a real server (a connection that is lost at the fifth file) happen on the line
/// where the test wants them. The local side of a transfer is the real file system, as with a real session. It implements only what the folder transfers use; the rest throws.
/// </summary>
internal sealed class FakeRemoteSession : IRemoteFileSession
{
	private sealed class Node
	{
		public required RemoteEntryKind Kind { get; init; }

		public byte[] Content { get; set; } = [];

		public DateTimeOffset Modified { get; set; }

		public string? LinkTarget { get; init; }

		public int? Mode { get; set; }
	}

	private readonly Dictionary<string, Node> _nodes = new(StringComparer.Ordinal);
	private readonly Lock _gate = new();
	private readonly List<string> _calls = [];

	public FakeRemoteSession()
	{
		_nodes["/"] = new Node { Kind = RemoteEntryKind.Directory, Modified = Epoch };
	}

	public static DateTimeOffset Epoch { get; } = new(2024, 3, 4, 5, 6, 7, TimeSpan.Zero);

	/// <summary>The calls that were made, as <c>operation path</c>, in order.</summary>
	public IReadOnlyList<string> Calls
	{
		get
		{
			lock (_gate)
				return [.. _calls];
		}
	}

	/// <summary>Runs at the start of every call (<c>list</c>, <c>stat</c>, <c>exists</c>, <c>mkdir</c>, <c>download</c>, <c>upload</c>) with the path; it may throw to make the call fail.</summary>
	public Action<string, string>? Script { get; set; }

	/// <summary>When true, no listing, look or change reads its token, as with a protocol whose cheap calls do not: a walk that is to stop on a cancel must stop by looking itself.</summary>
	public bool IgnoreCancellation { get; set; }

	/// <summary>Runs after each block of a transfer has moved, with the path of the remote file and the bytes moved so far; the test may cancel here.</summary>
	public Action<string, long>? OnBlock { get; set; }

	/// <summary>When set, the entries that a listing of the path returns, in place of the tree: for a server that lists what no honest server does.</summary>
	public Func<string, IReadOnlyList<RemoteEntry>?>? ListingOverride { get; set; }

	/// <summary>When set, a stat does not say how large a file is, as a server that lists no sizes does not.</summary>
	public bool ReportNoSizes { get; set; }

	/// <summary>When set, a stat describes a link as a link and not as what it points to, as a server does that has no machine-readable listing.</summary>
	public bool StatReportsLinks { get; set; }

	/// <summary>The size of the blocks in which a transfer moves its data, so that a file of a few kilobytes is moved in several steps.</summary>
	public int BlockBytes { get; set; } = 1024;

	/// <summary>The longest name that <see cref="IsValidName"/> takes, in bytes of UTF-8.</summary>
	public int MaxNameBytes { get; set; } = 255;

	/// <summary>Bytes that uploads have read from the local files.</summary>
	public long BytesReceived { get; private set; }

	public RemoteProtocol Protocol
		=> RemoteProtocol.Sftp;

	public string Endpoint
		=> "fake.test:22";

	public RemoteSessionState State { get; set; } = RemoteSessionState.Connected;

	public RemoteFeatures Features
		=> FeaturesValue;

	/// <summary>What the session says it can do; a test takes a feature away to see how the code above copes with a server that lacks it.</summary>
	public RemoteFeatures FeaturesValue { get; set; } = RemoteFeatures.SetModifiedTime | RemoteFeatures.ExactModifiedTimes;

	/// <summary>When set, the listing gives local times to the minute that are not exact (<see cref="RemoteEntry.IsModifiedExact"/> is false), as the listing of an FTP server in the style of <c>ls -l</c> does.</summary>
	public bool InexactTimes { get; set; }

	public string InitialDirectory
		=> "/";

	public event EventHandler<RemoteSessionFaultedEventArgs>? Faulted
	{
		add { }
		remove { }
	}

	// ------------------------------------------------------------------ building the tree

	public FakeRemoteSession AddDirectory(string path, int? mode = null)
	{
		lock (_gate)
		{
			string normalized = Normalize(path);
			EnsureFolders(normalized);
			_nodes[normalized].Mode = mode ?? _nodes[normalized].Mode;
		}

		return this;
	}

	public FakeRemoteSession AddFile(string path, int length, DateTimeOffset? modified = null, int? mode = null)
		=> AddFile(path, Pattern(path, length), modified, mode);

	public FakeRemoteSession AddFile(string path, byte[] content, DateTimeOffset? modified = null, int? mode = null)
	{
		lock (_gate)
		{
			string normalized = Normalize(path);
			EnsureFolders(Parent(normalized));
			_nodes[normalized] = new Node { Kind = RemoteEntryKind.File, Content = content, Modified = modified ?? Epoch, Mode = mode };
		}

		return this;
	}

	public FakeRemoteSession AddLink(string path, string target, int? mode = null)
	{
		lock (_gate)
		{
			string normalized = Normalize(path);
			EnsureFolders(Parent(normalized));
			_nodes[normalized] = new Node { Kind = RemoteEntryKind.SymbolicLink, LinkTarget = Normalize(target), Modified = Epoch, Mode = mode };
		}

		return this;
	}

	public FakeRemoteSession AddSpecial(string path, int? mode = null)
	{
		lock (_gate)
		{
			string normalized = Normalize(path);
			EnsureFolders(Parent(normalized));
			_nodes[normalized] = new Node { Kind = RemoteEntryKind.Other, Modified = Epoch, Mode = mode };
		}

		return this;
	}

	/// <summary>What a file of <paramref name="length"/> bytes holds: the same for the same path, different for different paths.</summary>
	public static byte[] Pattern(string path, int length)
	{
		byte[] bytes = new byte[length];
		int seed = 17;

		foreach (char c in path)
			seed = unchecked((seed * 31) + c);

		for (int i = 0; i < length; i++)
			bytes[i] = unchecked((byte)(seed + (i * 7)));

		return bytes;
	}

	public bool Exists(string path)
	{
		lock (_gate)
			return _nodes.ContainsKey(Normalize(path));
	}

	public byte[]? ContentOf(string path)
	{
		lock (_gate)
			return _nodes.TryGetValue(Normalize(path), out Node? node) && node.Kind is RemoteEntryKind.File ? node.Content : null;
	}

	public DateTimeOffset? ModifiedOf(string path)
	{
		lock (_gate)
			return _nodes.TryGetValue(Normalize(path), out Node? node) ? node.Modified : null;
	}

	/// <summary>The permission bits of the entry at the path itself (a link is not followed), or <see langword="null"/> when it has none that are known or is not there.</summary>
	public int? ModeOf(string path)
	{
		lock (_gate)
			return _nodes.TryGetValue(Normalize(path), out Node? node) ? node.Mode : null;
	}

	/// <summary>
	/// Every entry below <paramref name="folder"/>, as text that two trees can be compared by: <c>path/</c> for a folder, <c>path:size:seconds:hash</c> for a file and <c>path -> target</c> for a link, sorted
	/// as the local tree of the synchronization tests is.
	/// </summary>
	public string[] Tree(string folder)
	{
		lock (_gate)
		{
			string root = Normalize(folder);
			string prefix = root is "/" ? "/" : root + "/";

			return [.. _nodes
				.Where(pair => pair.Key.Length > prefix.Length && pair.Key.StartsWith(prefix, StringComparison.Ordinal))
				.Select(pair => (Relative: pair.Key[prefix.Length..], pair.Value))
				.Select(item => item.Value.Kind switch
				{
					RemoteEntryKind.Directory => item.Relative + "/",
					RemoteEntryKind.File => $"{item.Relative}:{item.Value.Content.Length}:{item.Value.Modified.ToUnixTimeSeconds()}:{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(item.Value.Content))[..8]}",
					_ => $"{item.Relative} -> {item.Value.LinkTarget}",
				})
				.Order(StringComparer.Ordinal)];
		}
	}

	public bool IsFolder(string path)
	{
		lock (_gate)
			return _nodes.TryGetValue(Normalize(path), out Node? node) && node.Kind is RemoteEntryKind.Directory;
	}

	// ------------------------------------------------------------------ the interface

	public bool IsValidName(string? name)
		=> !string.IsNullOrEmpty(name) && name is not ("." or "..") && name.AsSpan().IndexOfAny('/', '\0') < 0 && Encoding.UTF8.GetByteCount(name) <= MaxNameBytes;

	public async IAsyncEnumerable<RemoteEntry> ListAsync(string path, [EnumeratorCancellation] CancellationToken cancellationToken = default)
	{
		Begin("list", path, cancellationToken);

		List<RemoteEntry> children;

		lock (_gate)
		{
			string normalized = Normalize(path);

			if (ListingOverride?.Invoke(normalized) is { } injected)
			{
				children = [.. injected];
			}
			else
			{
				(string resolved, Node? folder) = Locate(normalized, followLast: true);

				if (folder is null)
					throw NotFound(path);

				if (folder.Kind is not RemoteEntryKind.Directory)
					throw new RemoteFileException(RemoteFailureReason.NotADirectory, "Not a folder.", path);

				string prefix = resolved is "/" ? "/" : resolved + "/";

				// Descending, so that a caller that relies on the order of the server shows it.
				children = [.. _nodes
					.Where(pair => pair.Key.Length > prefix.Length && pair.Key.StartsWith(prefix, StringComparison.Ordinal) && !pair.Key.AsSpan(prefix.Length).Contains('/'))
					.OrderByDescending(pair => pair.Key, StringComparer.Ordinal)
					.Select(pair => Entry(normalized is "/" ? "/" + pair.Key[prefix.Length..] : normalized + "/" + pair.Key[prefix.Length..], pair.Value))];
			}
		}

		foreach (RemoteEntry child in children)
		{
			if (!IgnoreCancellation)
				cancellationToken.ThrowIfCancellationRequested();

			await Task.Yield();

			yield return child;
		}
	}

	public Task<RemoteEntry> StatAsync(string path, CancellationToken cancellationToken = default)
	{
		Begin("stat", path, cancellationToken);

		lock (_gate)
		{
			string normalized = Normalize(path);
			Node node = (StatReportsLinks ? Locate(normalized, followLast: false).Node : Resolve(normalized)) ?? throw NotFound(path);
			RemoteEntry entry = Entry(normalized, node);

			return Task.FromResult(ReportNoSizes ? entry with { Size = null } : entry);
		}
	}

	public Task<RemoteEntry> StatWithPermissionsAsync(string path, CancellationToken cancellationToken = default)
		=> StatAsync(path, cancellationToken);

	public Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default)
	{
		Begin("exists", path, cancellationToken);

		lock (_gate)
			return Task.FromResult(Resolve(Normalize(path)) is not null);
	}

	public Task CreateDirectoryAsync(string path, bool createParents = false, CancellationToken cancellationToken = default)
	{
		Begin("mkdir", path, cancellationToken);

		lock (_gate)
		{
			string normalized = Normalize(path);

			if (_nodes.TryGetValue(normalized, out Node? existing))
			{
				if (createParents && existing.Kind is RemoteEntryKind.Directory)
					return Task.CompletedTask;

				throw new RemoteFileException(RemoteFailureReason.AlreadyExists, "Exists already.", path);
			}

			string parent = Parent(normalized);

			if (!createParents && !_nodes.ContainsKey(parent))
				throw NotFound(parent);

			EnsureFolders(normalized);
		}

		return Task.CompletedTask;
	}

	public async Task<RemoteDownloadResult> DownloadFileAsync(string remotePath, string localPath, RemoteDownloadOptions? options = null, IProgress<RemoteTransferProgress>? progress = null, CancellationToken cancellationToken = default)
	{
		Begin("download", remotePath, cancellationToken);
		options ??= new RemoteDownloadOptions();
		byte[] content;
		DateTimeOffset modified;

		lock (_gate)
		{
			Node node = Resolve(Normalize(remotePath)) ?? throw NotFound(remotePath);

			if (node.Kind is not RemoteEntryKind.File)
				throw new RemoteFileException(RemoteFailureReason.NotAFile, "Not a file.", remotePath);

			content = node.Content;
			modified = node.Modified;
		}

		if (Directory.Exists(localPath))
			throw new IOException("A folder is where the file should go.");

		if (File.Exists(localPath) && !options.Overwrite)
			throw new IOException("The file exists already.");

		string part = localPath + ".part-fake";

		try
		{
			await using (FileStream stream = new(part, FileMode.Create, FileAccess.Write, FileShare.None))
			{
				for (int offset = 0; offset < content.Length; offset += BlockBytes)
				{
					cancellationToken.ThrowIfCancellationRequested();
					int count = Math.Min(BlockBytes, content.Length - offset);
					await stream.WriteAsync(content.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);
					progress?.Report(new RemoteTransferProgress(offset + count, content.Length));
					OnBlock?.Invoke(remotePath, offset + count);
				}
			}

			File.Move(part, localPath, overwrite: true);

			if (options.PreserveModifiedTime)
				File.SetLastWriteTimeUtc(localPath, modified.UtcDateTime);
		}
		catch
		{
			File.Delete(part);

			throw;
		}

		return new RemoteDownloadResult(content.Length, 0);
	}

	public async Task<RemoteEntry> UploadFileAsync(string localPath, string remotePath, RemoteUploadOptions? options = null, IProgress<RemoteTransferProgress>? progress = null, CancellationToken cancellationToken = default)
	{
		Begin("upload", remotePath, cancellationToken);
		options ??= new RemoteUploadOptions();
		string normalized = Normalize(remotePath);

		lock (_gate)
		{
			if (!_nodes.TryGetValue(Parent(normalized), out Node? parent) || parent.Kind is not RemoteEntryKind.Directory)
				throw NotFound(Parent(normalized));

			if (options.ExpectedRemoteVersion is { } expected)
			{
				if (!_nodes.TryGetValue(normalized, out Node? replaced) || replaced.Kind is not RemoteEntryKind.File || RemoteFileVersion.Of(Entry(normalized, replaced)) is not { } actual || !actual.Matches(expected))
					throw new RemoteFileException(RemoteFailureReason.Conflict, "The file changed on the server.", remotePath);
			}
			else if (_nodes.TryGetValue(normalized, out Node? existing) && (!options.Overwrite || existing.Kind is not RemoteEntryKind.File))
			{
				throw new RemoteFileException(RemoteFailureReason.AlreadyExists, "Exists already.", remotePath);
			}
		}

		FileInfo info = new(localPath);
		List<byte> received = [];

		await using (FileStream stream = new(localPath, FileMode.Open, FileAccess.Read, FileShare.Read))
		{
			byte[] block = new byte[BlockBytes];
			int read;

			while ((read = await stream.ReadAsync(block, cancellationToken).ConfigureAwait(false)) > 0)
			{
				cancellationToken.ThrowIfCancellationRequested();
				received.AddRange(block.AsSpan(0, read));
				BytesReceived += read;
				progress?.Report(new RemoteTransferProgress(received.Count, info.Length));
				OnBlock?.Invoke(remotePath, received.Count);
			}
		}

		lock (_gate)
		{
			Node node = new() { Kind = RemoteEntryKind.File, Content = [.. received], Modified = options.PreserveModifiedTime ? info.LastWriteTimeUtc : DateTimeOffset.UtcNow };
			_nodes[normalized] = node;

			return Entry(normalized, node);
		}
	}

	public Task CreateFileAsync(string path, bool overwrite = false, CancellationToken cancellationToken = default)
		=> throw new NotSupportedException("The folder transfers do not use this.");

	public Task DeleteAsync(string path, bool recursive = false, CancellationToken cancellationToken = default)
	{
		Begin("delete", path, cancellationToken);

		lock (_gate)
		{
			string normalized = Normalize(path);

			// A link is deleted, never what it points to.
			if (!_nodes.TryGetValue(normalized, out Node? node))
				throw NotFound(path);

			string prefix = normalized + "/";
			List<string> below = [.. _nodes.Keys.Where(key => key.StartsWith(prefix, StringComparison.Ordinal))];

			if (node.Kind is RemoteEntryKind.Directory && below.Count > 0 && !recursive)
				throw new RemoteFileException(RemoteFailureReason.Failure, "The folder is not empty.", path);

			foreach (string key in below)
				_ = _nodes.Remove(key);

			_ = _nodes.Remove(normalized);
		}

		return Task.CompletedTask;
	}

	public Task RenameAsync(string oldPath, string newPath, bool overwrite = false, CancellationToken cancellationToken = default)
		=> throw new NotSupportedException("The folder transfers do not use this.");

	public Task SetPermissionsAsync(string path, int mode, CancellationToken cancellationToken = default)
	{
		Begin("chmod", path, cancellationToken);

		lock (_gate)
		{
			// Like chmod: what a link points to is changed.
			Node node = Resolve(Normalize(path)) ?? throw NotFound(path);
			node.Mode = mode;
		}

		return Task.CompletedTask;
	}

	public Task<PermissionChangeResult> ChangePermissionsAsync(
		string path,
		PermissionChange change,
		PermissionChangeOptions? options = null,
		IProgress<PermissionChangeProgress>? progress = null,
		CancellationToken cancellationToken = default)
		=> RemotePermissionChanger.ChangeAsync(this, path, change, options, progress, cancellationToken: cancellationToken);

	public Task SetModifiedTimeAsync(string path, DateTimeOffset modified, CancellationToken cancellationToken = default)
	{
		Begin("settime", path, cancellationToken);

		lock (_gate)
			(Resolve(Normalize(path)) ?? throw NotFound(path)).Modified = modified;

		return Task.CompletedTask;
	}

	public ValueTask DisposeAsync()
	{
		State = RemoteSessionState.Closed;

		return ValueTask.CompletedTask;
	}

	// ------------------------------------------------------------------ helpers

	private void Begin(string operation, string path, CancellationToken cancellationToken)
	{
		if (!IgnoreCancellation)
			cancellationToken.ThrowIfCancellationRequested();

		ObjectDisposedException.ThrowIf(State is RemoteSessionState.Closed, this);

		lock (_gate)
			_calls.Add(operation + " " + path);

		Script?.Invoke(operation, path);
	}

	private static RemoteFileException NotFound(string path)
		=> new(RemoteFailureReason.NotFound, "Not found.", path);

	/// <summary>The node at the path, with every link on the way and the one at the end followed to what it points to.</summary>
	private Node? Resolve(string normalized)
		=> Locate(normalized, followLast: true).Node;

	/// <summary>Walks a path as a file system does: a link in the middle is followed to its target, the last one only when asked. Returns the real path and the node there, which is <see langword="null"/> when nothing is.</summary>
	private (string Path, Node? Node) Locate(string normalized, bool followLast)
	{
		string current = "/";
		string[] segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);

		for (int i = 0; i < segments.Length; i++)
		{
			current = current is "/" ? "/" + segments[i] : current + "/" + segments[i];
			bool last = i == segments.Length - 1;

			for (int hops = 0; _nodes.TryGetValue(current, out Node? node) && node.Kind is RemoteEntryKind.SymbolicLink && node.LinkTarget is not null && (!last || followLast); hops++)
			{
				if (hops > 20)
					throw new RemoteFileException(RemoteFailureReason.Failure, "Too many links.", normalized);

				current = node.LinkTarget;
			}
		}

		return (current, _nodes.GetValueOrDefault(current));
	}

	private RemoteEntry Entry(string path, Node node)
		=> new()
		{
			Name = path is "/" ? string.Empty : path[(path.LastIndexOf('/') + 1)..],
			FullPath = path,
			Kind = node.Kind,
			Size = node.Kind is RemoteEntryKind.File ? node.Content.Length : null,
			Modified = node.Modified,
			IsModifiedExact = !InexactTimes,
			Mode = node.Mode,
			LinkTarget = node.LinkTarget,
		};

	private void EnsureFolders(string normalized)
	{
		if (normalized is "/" || _nodes.ContainsKey(normalized))
			return;

		EnsureFolders(Parent(normalized));
		_nodes[normalized] = new Node { Kind = RemoteEntryKind.Directory, Modified = Epoch };
	}

	private static string Parent(string normalized)
	{
		int slash = normalized.LastIndexOf('/');

		return slash <= 0 ? "/" : normalized[..slash];
	}

	private static string Normalize(string path)
	{
		string[] segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);

		return segments.Length is 0 ? "/" : "/" + string.Join('/', segments);
	}
}
