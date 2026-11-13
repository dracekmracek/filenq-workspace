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
	private readonly string _privateKeyPath;
	private readonly Func<CancellationToken, ValueTask<string?>>? _passphraseProvider;

	/// <param name="privateKeyPath">Path to the private key file.</param>
	/// <param name="passphraseProvider">
	/// Called only when the key is loaded, so the passphrase can come from a secret vault on demand. Return
	/// <see langword="null"/> or an empty string for an unencrypted key.
	/// </param>
	public PrivateKeyAuthentication(string privateKeyPath, Func<CancellationToken, ValueTask<string?>>? passphraseProvider = null)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(privateKeyPath);

		_privateKeyPath = privateKeyPath;
		_passphraseProvider = passphraseProvider;
	}

	internal override async ValueTask<PreparedAuthentication> PrepareAsync(string userName, CancellationToken cancellationToken)
	{
		string? passphrase = _passphraseProvider is null
			? null
			: await _passphraseProvider(cancellationToken).ConfigureAwait(false);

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

			// Only the file name is reported; the exception chain never contains key bytes or the passphrase.
			throw new SshConnectionFailedException(
				SshConnectionFailureReason.KeyLoadFailed,
				$"The SSH private key '{Path.GetFileName(_privateKeyPath)}' could not be loaded: {ex.GetType().Name}.",
				ex);
		}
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
