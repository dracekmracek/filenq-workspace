// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Renci.SshNet;
using Renci.SshNet.Common;

namespace FilenQ.Connections.Ssh;

/// <summary>Credential material resolved just before connecting. Owns the SSH.NET key objects until disposed.</summary>
internal sealed class PreparedAuthentication : IDisposable
{
	private readonly IDisposable[] _owned;

	public PreparedAuthentication(AuthenticationMethod method, params IDisposable[] owned)
	{
		Method = method;
		_owned = owned;
	}

	public AuthenticationMethod Method { get; }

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

	internal abstract ValueTask<PreparedAuthentication> PrepareAsync(string userName, CancellationToken cancellationToken);
}

/// <summary>Public-key authentication with a private key file (OpenSSH, PEM or PuTTY format).</summary>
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

	internal override async ValueTask<PreparedAuthentication> PrepareAsync(string userName, CancellationToken cancellationToken)
	{
		string? passphrase = _passphraseProvider is null
			? null
			: await _passphraseProvider(cancellationToken).ConfigureAwait(false);

		for (int requests = 0; ; requests++)
		{
			PrivateKeyFile? keyFile = null;
			try
			{
				keyFile = string.IsNullOrEmpty(passphrase)
					? new PrivateKeyFile(_privateKeyPath)
					: new PrivateKeyFile(_privateKeyPath, passphrase);

				return new PreparedAuthentication(new PrivateKeyAuthenticationMethod(userName, keyFile), keyFile);
			}
			catch (Exception ex) when (ex is SshException or IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
			{
				keyFile?.Dispose();

				if (_passphraseRequester is null || requests >= MaxPassphraseRequests || !MayOpenWithAnotherPassphrase(ex, passphrase))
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
	/// SSH.NET says that a key is encrypted and no passphrase was given, or it fails after one was given. The second case is a wrong passphrase or a damaged
	/// key, which SSH.NET does not tell apart; asking again does no harm in either. Without a passphrase, any other failure is not about one.
	/// </summary>
	private static bool MayOpenWithAnotherPassphrase(Exception exception, string? passphrase)
		=> exception is SshPassPhraseNullOrEmptyException || (exception is SshException && !string.IsNullOrEmpty(passphrase));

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

	internal override async ValueTask<PreparedAuthentication> PrepareAsync(string userName, CancellationToken cancellationToken)
	{
		string? password = await _passwordProvider(cancellationToken).ConfigureAwait(false);

		if (password is null)
			throw new SshConnectionFailedException(SshConnectionFailureReason.AuthenticationFailed, $"No password was supplied for user '{userName}'.");

		return new PreparedAuthentication(new PasswordAuthenticationMethod(userName, password));
	}
}
