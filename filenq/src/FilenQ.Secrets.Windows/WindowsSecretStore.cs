// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers.Binary;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using FilenQ.Profiles.Secrets;
using FilenQ.Secrets.Windows.Credentials;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilenQ.Secrets.Windows;

/// <summary>
/// <see cref="ISecretStore"/> over the Windows Credential Manager (<c>docs/DECISIONS/ADR-002-windows-secret-storage.md</c>, provisional). One generic
/// credential holds one secret. The credential's target name is the key of the <see cref="SecretRef"/>, the data is the secret as UTF-16
/// (little endian), and the credential is persisted for this user on this computer only, so it neither roams to other computers nor is visible
/// to other users. Windows protects it with the user's logon credentials; it is readable by every process that runs as the same user, and the
/// user can see and delete it in the Windows credential list. This is a decision about where secrets live, not a defence against malware that
/// runs as the user.
/// </summary>
/// <remarks>
/// <para>The Windows API calls are synchronous and are run on a thread-pool thread, so that no caller, in particular not the user interface
/// thread, waits for them. A cancellation takes effect only before a call starts: a call that reached Windows is not interrupted.</para>
/// <para>A .NET string cannot be erased from memory. The buffers this class creates are cleared as soon as they are no longer needed; the
/// <see cref="string"/> that <see cref="GetAsync"/> returns, and the one that was passed to <see cref="SetAsync"/>, stay in memory until the
/// garbage collector reclaims them.</para>
/// <para>The code compiles on every platform but only runs on Windows, and has not been executed there.</para>
/// </remarks>
public sealed class WindowsSecretStore : ISecretStore
{
	/// <summary>The most UTF-16 code units one secret may have: the Credential Manager limits a credential's data to 2,560 bytes, and each unit takes two.</summary>
	public const int MaxSecretLength = NativeMethods.MaxCredentialBlobSize / sizeof(char);

	private readonly ICredentialApi _api;
	private readonly ILogger _logger;

	/// <summary>Creates the store over the Windows Credential Manager of the current user.</summary>
	[SupportedOSPlatform("windows")]
	public WindowsSecretStore(ILogger? logger = null)
		: this(new NativeCredentialApi(), logger)
	{
	}

	internal WindowsSecretStore(ICredentialApi api, ILogger? logger = null)
	{
		ArgumentNullException.ThrowIfNull(api);

		_api = api;
		_logger = logger ?? NullLogger.Instance;
	}

	public async ValueTask<string?> GetAsync(SecretRef reference, CancellationToken cancellationToken)
	{
		ThrowIfEmpty(reference);
		cancellationToken.ThrowIfCancellationRequested();

		string target = reference.Key;
		CredentialReadResult result = await Task.Run(() => _api.Read(target), cancellationToken).ConfigureAwait(false);

		if (result.Error == Win32Errors.NotFound)
			return null;

		if (result.Error != Win32Errors.Success)
			throw Failure("read a secret", result.Error);

		byte[] data = result.Data ?? [];
		try
		{
			if (data.Length == 0)
				throw InvalidData("the stored value is empty");

			if (data.Length % sizeof(char) != 0)
				throw InvalidData("the stored value does not have a whole number of characters");

			return DecodeUtf16(data);
		}
		finally
		{
			CryptographicOperations.ZeroMemory(data);
		}
	}

	public async ValueTask SetAsync(SecretRef reference, string secret, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(secret);
		ThrowIfEmpty(reference);

		if (secret.Length == 0)
			throw new ArgumentException("A secret cannot be empty. Delete the secret instead.", nameof(secret));

		if (secret.Length > MaxSecretLength)
			throw new ArgumentException($"A secret can have at most {MaxSecretLength} characters in the Windows credential store.", nameof(secret));

		cancellationToken.ThrowIfCancellationRequested();

		string target = reference.Key;
		byte[] data = EncodeUtf16(secret);
		try
		{
			int error = await Task.Run(() => _api.Write(target, data), cancellationToken).ConfigureAwait(false);

			if (error != Win32Errors.Success)
				throw Failure("store a secret", error);
		}
		finally
		{
			// After the awaited call: when the token was cancelled before the call started, the work item never ran and nothing else uses the array.
			CryptographicOperations.ZeroMemory(data);
		}
	}

	public async ValueTask<bool> DeleteAsync(SecretRef reference, CancellationToken cancellationToken)
	{
		ThrowIfEmpty(reference);
		cancellationToken.ThrowIfCancellationRequested();

		string target = reference.Key;
		int error = await Task.Run(() => _api.Delete(target), cancellationToken).ConfigureAwait(false);

		return error switch
		{
			Win32Errors.Success => true,
			Win32Errors.NotFound => false,
			_ => throw Failure("delete a secret", error),
		};
	}

	private static void ThrowIfEmpty(SecretRef reference)
	{
		if (reference.IsEmpty)
			throw new ArgumentException("An empty secret reference refers to nothing.", nameof(reference));
	}

	private SecretStoreException Failure(string operation, int error)
	{
		WindowsSecretStoreLog.OperationFailed(_logger, operation, error);

		return error switch
		{
			Win32Errors.NoSuchLogonSession => new SecretStoreException(
				SecretStoreFailure.Unavailable,
				$"The Windows credential store cannot be used in this logon session, so a secret could not be handled (error {error}).",
				error),
			Win32Errors.AccessDenied => new SecretStoreException(
				SecretStoreFailure.AccessDenied,
				$"Windows refused access to the credential store when trying to {operation} (error {error}).",
				error),
			_ => new SecretStoreException(
				SecretStoreFailure.Failed,
				$"The Windows credential store failed to {operation} (error {error}).",
				error),
		};
	}

	private SecretStoreException InvalidData(string problem)
	{
		WindowsSecretStoreLog.InvalidData(_logger, problem);

		return new SecretStoreException(
			SecretStoreFailure.InvalidData,
			"A value in the Windows credential store is not text that this application wrote; it was probably changed by something else.");
	}

	/// <summary>The characters of the string as 16-bit values, least significant byte first, so the bytes do not depend on the platform and every string, even one that is not valid UTF-16, comes back unchanged.</summary>
	private static byte[] EncodeUtf16(string text)
	{
		byte[] data = new byte[text.Length * sizeof(char)];
		for (int i = 0; i < text.Length; i++)
			BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(i * sizeof(char)), text[i]);

		return data;
	}

	private static string DecodeUtf16(byte[] data)
		=> string.Create(data.Length / sizeof(char), data, static (characters, bytes) =>
		{
			for (int i = 0; i < characters.Length; i++)
				characters[i] = (char)BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i * sizeof(char)));
		});
}
