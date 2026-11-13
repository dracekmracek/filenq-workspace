// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Concurrent;
using FilenQ.Secrets.Windows.Credentials;

namespace FilenQ.Secrets.Windows.Tests;

/// <summary>
/// A stand-in for the Windows credential API that behaves the way Microsoft's documentation says the real one does: a target name is
/// case-insensitive, writing replaces, reading or deleting a missing credential reports ERROR_NOT_FOUND, and the API works on copies (the
/// caller may clear its own buffers afterwards). What the real API does beyond that is untested here, and that is why the native tests exist.
/// </summary>
internal sealed class FakeCredentialApi : ICredentialApi, IDisposable
{
	private readonly ConcurrentDictionary<string, byte[]> _credentials = new(StringComparer.OrdinalIgnoreCase);
	private int _reads;
	private int _writes;
	private int _deletes;

	/// <summary>When set, every call fails with this Win32 error and changes nothing.</summary>
	public int? FailWith { get; set; }

	/// <summary>When set, a write waits until this is signalled and reports through <see cref="WriteEntered"/> that it started.</summary>
	public ManualResetEventSlim? WriteGate { get; set; }

	public ManualResetEventSlim WriteEntered { get; } = new(false);

	public int Reads
		=> Volatile.Read(ref _reads);

	public int Writes
		=> Volatile.Read(ref _writes);

	public int Deletes
		=> Volatile.Read(ref _deletes);

	public int Calls
		=> Reads + Writes + Deletes;

	/// <summary>The target name of the last call.</summary>
	public string? LastTarget { get; private set; }

	/// <summary>The very array the store passed to the last write (the store clears it after the call).</summary>
	public byte[]? LastWrittenArray { get; private set; }

	/// <summary>The very array the last read handed to the store (the store clears it after decoding).</summary>
	public byte[]? LastReturnedArray { get; private set; }

	public int CredentialCount
		=> _credentials.Count;

	/// <summary>Puts a credential in place as if another program had written it.</summary>
	public void Seed(string targetName, byte[] data)
		=> _credentials[targetName] = data;

	/// <summary>A copy of what is stored, or null.</summary>
	public byte[]? Peek(string targetName)
		=> _credentials.TryGetValue(targetName, out byte[]? data) ? [.. data] : null;

	public CredentialReadResult Read(string targetName)
	{
		Interlocked.Increment(ref _reads);
		LastTarget = targetName;

		if (FailWith is int error)
			return new CredentialReadResult(error, null);

		if (!_credentials.TryGetValue(targetName, out byte[]? data))
			return new CredentialReadResult(Win32Errors.NotFound, null);

		byte[] copy = [.. data];
		LastReturnedArray = copy;
		return new CredentialReadResult(Win32Errors.Success, copy);
	}

	public int Write(string targetName, byte[] data)
	{
		Interlocked.Increment(ref _writes);
		LastTarget = targetName;
		LastWrittenArray = data;

		if (WriteGate is { } gate)
		{
			WriteEntered.Set();
			gate.Wait(TimeSpan.FromSeconds(30));
		}

		if (FailWith is int error)
			return error;

		if (data.Length > 5 * 512)
			return Win32Errors.InvalidParameter;

		_credentials[targetName] = [.. data];
		return Win32Errors.Success;
	}

	public int Delete(string targetName)
	{
		Interlocked.Increment(ref _deletes);
		LastTarget = targetName;

		if (FailWith is int error)
			return error;

		return _credentials.TryRemove(targetName, out _) ? Win32Errors.Success : Win32Errors.NotFound;
	}

	public void Dispose()
		=> WriteEntered.Dispose();
}
