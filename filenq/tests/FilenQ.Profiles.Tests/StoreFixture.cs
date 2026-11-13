// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles.Secrets;
using FilenQ.Profiles.Storage;
using FilenQ.TestSupport;

namespace FilenQ.Profiles.Tests;

/// <summary>A profile store in a private temporary folder that does not exist yet (the first write has to create it), with a manual clock and a capturing logger.</summary>
internal sealed class StoreFixture : IDisposable
{
	public static readonly DateTimeOffset Start = new(2026, 1, 1, 10, 0, 0, TimeSpan.Zero);

	private readonly TempDirectory _directory = new("filenq-profiles");
	private readonly List<ProfileStore> _stores = [];

	public StoreFixture(ISecretStore? secrets = null, TimeSpan? lockTimeout = null)
	{
		Secrets = secrets;
		LockTimeout = lockTimeout ?? TimeSpan.FromSeconds(10);
		FilePath = _directory.Combine(System.IO.Path.Combine("data", ProfileStore.DefaultFileName));
		Store = Create();
	}

	public ManualTimeProvider Clock { get; } = new(Start);

	public CapturingLogger Logger { get; } = new();

	public ISecretStore? Secrets { get; }

	public TimeSpan LockTimeout { get; }

	public string FilePath { get; }

	public string FolderPath => System.IO.Path.GetDirectoryName(FilePath)!;

	public string BackupPath => FilePath + ".bak";

	public string TempPath => FilePath + ".tmp";

	public string LockPath => FilePath + ".lock";

	/// <summary>The store most tests use.</summary>
	public ProfileStore Store { get; }

	/// <summary>Another store on the same file, as a second window or process would have.</summary>
	public ProfileStore Create()
	{
		ProfileStore store = new(FilePath, Secrets, Clock, Logger) { LockTimeout = LockTimeout };
		_stores.Add(store);
		return store;
	}

	public byte[] ReadBytes()
		=> File.ReadAllBytes(FilePath);

	public string ReadText()
		=> File.ReadAllText(FilePath);

	public void WriteText(string text)
	{
		Directory.CreateDirectory(FolderPath);
		File.WriteAllText(FilePath, text);
	}

	/// <summary>Files next to the profile file whose name starts with <paramref name="suffixPrefix"/> after the file name, such as <c>.unreadable-</c>.</summary>
	public string[] Siblings(string suffixPrefix)
		=> Directory.Exists(FolderPath)
			? [.. Directory.GetFiles(FolderPath, System.IO.Path.GetFileName(FilePath) + suffixPrefix + "*")]
			: [];

	public void Dispose()
	{
		foreach (ProfileStore store in _stores)
			store.Dispose();

		_directory.Dispose();
	}
}
