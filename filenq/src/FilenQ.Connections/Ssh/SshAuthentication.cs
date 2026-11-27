// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Security.Cryptography;
using Org.BouncyCastle.Crypto;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace FilenQ.Connections.Ssh;

/// <summary>Credential material resolved just before connecting. Owns the SSH.NET key objects until disposed.</summary>
internal sealed class PreparedAuthentication : IDisposable
{
	private readonly IDisposable[] _owned;

	public PreparedAuthentication(AuthenticationMethod method, params IDisposable[] owned)
		: this([method], owned)
	{
	}

	/// <param name="methods">The methods in the order in which they are offered; more than one when the server wants several logins in a row.</param>
	/// <param name="owned">What is released with this object.</param>
	public PreparedAuthentication(IReadOnlyList<AuthenticationMethod> methods, params IDisposable[] owned)
	{
		ArgumentNullException.ThrowIfNull(methods);
		ArgumentOutOfRangeException.ThrowIfZero(methods.Count);

		Methods = methods;
		_owned = owned;
	}

	/// <summary>The method that is offered first.</summary>
	public AuthenticationMethod Method
		=> Methods[0];

	public IReadOnlyList<AuthenticationMethod> Methods { get; }

	public void Dispose()
	{
		foreach (IDisposable item in _owned)
			item.Dispose();
	}
}

/// <summary>How a connection authenticates to the SSH server. Secrets are fetched lazily and never stored in options.</summary>
public abstract class SshAuthentication
{
	internal SshAuthentication()
	{
	}

	/// <summary>The name of the method on the wire (<c>publickey</c>, <c>password</c>, <c>keyboard-interactive</c>): two logins that use the same method cannot be combined.</summary>
	internal abstract string WireName { get; }

	internal abstract ValueTask<PreparedAuthentication> PrepareAsync(string userName, CancellationToken cancellationToken);
}

/// <summary>
/// Public-key authentication with a private key file. SSH.NET reads the OpenSSH format (all kinds of keys), RSA keys in the PEM and PKCS#8 formats and PuTTY <c>.ppk</c> files (versions 2 and 3)
/// and does not read ECDSA keys in the PEM and PKCS#8 formats (<c>docs/KNOWN_LIMITATIONS.md</c>, G13). The file is read at most <see cref="PrivateKeyFileGuard.MaxFileBytes"/> bytes large, is
/// refused when it asks for more work to open than the limits of <c>PrivateKeyFileGuard</c> allow, and is opened on a thread of the pool, so that the caller is not held while the key is derived.
/// </summary>
public sealed class PrivateKeyAuthentication : SshAuthentication
{
	/// <summary>How many times the passphrase requester is asked before the key counts as unusable.</summary>
	internal const int MaxPassphraseRequests = 3;

	private readonly string _privateKeyPath;
	private readonly Func<CancellationToken, ValueTask<string?>>? _passphraseProvider;
	private readonly Func<bool, CancellationToken, ValueTask<string?>>? _passphraseRequester;

	/// <param name="privateKeyPath">Path to the private key file.</param>
	/// <param name="passphraseProvider">
	/// Called only when the key is loaded, so the passphrase can come from a secret vault on demand. Return
	/// <see langword="null"/> or an empty string for an unencrypted key.
	/// </param>
	/// <param name="passphraseRequester">
	/// Called when the key needs a passphrase that is not known (the provider gave none), or when the passphrase that was tried does not open the key. The
	/// argument says whether a passphrase was tried a moment ago and refused, so that a dialog can say so. It is called at most
	/// <see cref="MaxPassphraseRequests"/> times, and never for a key that opens without a passphrase or that cannot be read at all. Return
	/// <see langword="null"/> when the person declines: the connection then fails with <see cref="SshConnectionFailureReason.KeyLoadFailed"/>
	/// before anything is sent to the server.
	/// </param>
	public PrivateKeyAuthentication(
		string privateKeyPath,
		Func<CancellationToken, ValueTask<string?>>? passphraseProvider = null,
		Func<bool, CancellationToken, ValueTask<string?>>? passphraseRequester = null)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(privateKeyPath);

		_privateKeyPath = privateKeyPath;
		_passphraseProvider = passphraseProvider;
		_passphraseRequester = passphraseRequester;
	}

	internal override string WireName
		=> "publickey";

	internal override async ValueTask<PreparedAuthentication> PrepareAsync(string userName, CancellationToken cancellationToken)
	{
		string? passphrase = _passphraseProvider is null
			? null
			: await _passphraseProvider(cancellationToken).ConfigureAwait(false);

		for (int requests = 0; ; requests++)
		{
			PrivateKeyFile? keyFile = null;
			OpeningNotes notes = new();
			try
			{
				keyFile = await OpenAsync(passphrase, notes, cancellationToken).ConfigureAwait(false);

				return new PreparedAuthentication(new PrivateKeyAuthenticationMethod(userName, keyFile), keyFile);
			}

			// SSH.NET does not say in one way that a file is damaged: damaged files of every format that this class opens made it throw an SshException, a FormatException, a
			// CryptographicException, an ArgumentException, a NotSupportedException and an OverflowException, and a wrong passphrase makes it throw a CryptographicException (PEM) or an
			// exception of BouncyCastle (PKCS#8). Whatever it throws, the key cannot be used (PrivateKeyOpeningTests damage files at random and see to that). A cancel is not a failure of
			// the key, and the guard refuses a file in its own words.
			catch (Exception ex) when (ex is not (OperationCanceledException or SshConnectionFailedException))
			{
				keyFile?.Dispose();

				if (_passphraseRequester is null || requests >= MaxPassphraseRequests || !(notes.PassphraseMayBeTheCause || MayOpenWithAnotherPassphrase(ex, passphrase)))
					throw KeyLoadFailure(ex);

				string? answer = await _passphraseRequester(!string.IsNullOrEmpty(passphrase), cancellationToken).ConfigureAwait(false);

				if (string.IsNullOrEmpty(answer))
				{
					throw new SshConnectionFailedException(
						SshConnectionFailureReason.KeyLoadFailed,
						$"No passphrase was supplied for the SSH private key '{Path.GetFileName(_privateKeyPath)}'.",
						ex);
				}

				passphrase = answer;
			}
		}
	}

	/// <summary>
	/// SSH.NET says that a key is encrypted and no passphrase was given (an OpenSSH, PEM or PuTTY key), or it fails after one was given: a wrong passphrase or a damaged key, which it
	/// does not tell apart, and asking again does no harm in either. A PKCS#8 key that needs a passphrase says so with an exception of BouncyCastle (the padding of what a wrong or empty
	/// passphrase decrypts is not right), also when none was given. Without a passphrase, any other failure is not about one, and a failure to read the key after a passphrase opened it
	/// (an ECDSA key in the PEM or PKCS#8 format: <c>AsnContentException</c>) is not either. What these types do not cover, a wrong passphrase of a PEM or PKCS#8 file that happens to leave
	/// a valid padding, is told by the text of the file (<see cref="PrivateKeyFileGuard.PassphraseMayBeTheCause"/>) and reaches this method as <see cref="OpeningNotes"/>.
	/// </summary>
	private static bool MayOpenWithAnotherPassphrase(Exception exception, string? passphrase)
		=> exception is SshPassPhraseNullOrEmptyException or InvalidCipherTextException
			|| (!string.IsNullOrEmpty(passphrase) && exception is SshException or CryptographicException);

	/// <summary>
	/// Reads, checks and opens the key file on a thread of the pool: the derivation of the key of an encrypted file can take seconds, and the caller can be the user interface. A cancel
	/// is honored at once; the derivation itself cannot be stopped, so its result is disposed of when it ends.
	/// </summary>
	private async ValueTask<PrivateKeyFile> OpenAsync(string? passphrase, OpeningNotes notes, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();

		string path = _privateKeyPath;
		Task<PrivateKeyFile> open = Task.Run(() => Open(path, passphrase, notes), CancellationToken.None);

		try
		{
			return await open.WaitAsync(cancellationToken).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (!open.IsCompleted)
		{
			_ = open.ContinueWith(
				static finished =>
				{
					if (finished.IsCompletedSuccessfully)
						finished.Result.Dispose();
					else
						_ = finished.Exception;
				},
				CancellationToken.None,
				TaskContinuationOptions.ExecuteSynchronously,
				TaskScheduler.Default);

			throw;
		}
	}

	private static PrivateKeyFile Open(string path, string? passphrase, OpeningNotes notes)
	{
		byte[] file = PrivateKeyFileGuard.ReadFile(path);

		try
		{
			if (PrivateKeyFileGuard.FindExcessiveCost(file) is { } excess)
			{
				throw new SshConnectionFailedException(
					SshConnectionFailureReason.KeyLoadFailed,
					$"The SSH private key '{Path.GetFileName(path)}' asks for more than FilenQ gives to open a key: {excess}.");
			}

			using MemoryStream stream = new(file, writable: false);

			try
			{
				return string.IsNullOrEmpty(passphrase) ? new PrivateKeyFile(stream) : new PrivateKeyFile(stream, passphrase);
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				notes.PassphraseMayBeTheCause = PrivateKeyFileGuard.PassphraseMayBeTheCause(file, ex);

				throw;
			}
		}
		finally
		{
			CryptographicOperations.ZeroMemory(file);
		}
	}

	/// <summary>What the opening of a file found out about its failure: written on the pool thread before the failure is thrown, read after the failure was awaited.</summary>
	private sealed class OpeningNotes
	{
		public bool PassphraseMayBeTheCause { get; set; }
	}

	private SshConnectionFailedException KeyLoadFailure(Exception ex)
	{
		// Only the file name is reported; the exception chain never contains key bytes or the passphrase.
		return new SshConnectionFailedException(
			SshConnectionFailureReason.KeyLoadFailed,
			$"The SSH private key '{Path.GetFileName(_privateKeyPath)}' could not be loaded: {ex.GetType().Name}.",
			ex);
	}
}

/// <summary>Password authentication. The password is requested when the connection is made and is never stored in the options.</summary>
public sealed class PasswordAuthentication : SshAuthentication
{
	private readonly Func<CancellationToken, ValueTask<string?>> _passwordProvider;

	/// <param name="passwordProvider">
	/// Called when the connection is made, so the password can come from a secret vault or a prompt on demand. Return
	/// <see langword="null"/> when no password is available (for example the user dismissed the prompt); the connection then fails with
	/// <see cref="SshConnectionFailureReason.AuthenticationFailed"/> before anything is sent to the server.
	/// </param>
	public PasswordAuthentication(Func<CancellationToken, ValueTask<string?>> passwordProvider)
	{
		ArgumentNullException.ThrowIfNull(passwordProvider);

		_passwordProvider = passwordProvider;
	}

	internal override string WireName
		=> "password";

	internal override async ValueTask<PreparedAuthentication> PrepareAsync(string userName, CancellationToken cancellationToken)
	{
		string? password = await _passwordProvider(cancellationToken).ConfigureAwait(false);

		if (password is null)
			throw new SshConnectionFailedException(SshConnectionFailureReason.AuthenticationFailed, $"No password was supplied for user '{userName}'.");

		return new PreparedAuthentication(new PasswordAuthenticationMethod(userName, password));
	}
}
