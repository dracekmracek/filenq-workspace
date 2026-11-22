// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles.Endpoints;

namespace FilenQ.Remote;

/// <summary>
/// The password or key passphrase that a person typed for one login and that the server accepted, kept in memory so that a further connection of the
/// same login (a session of its own for a big transfer, a reconnect after the connection was lost) does not ask again. Nothing in it is saved,
/// logged or shown; it lives as long as its owner keeps it and is dropped by <see cref="Clear"/>.
/// </summary>
/// <remarks>
/// A .NET string cannot be wiped from memory, so <see cref="Clear"/> only drops the reference. A password or passphrase that the server refuses is
/// dropped at once, and the person is asked again.
/// </remarks>
public sealed class RemoteCredentialCache
{
	private readonly object _gate = new();
	private readonly Dictionary<EndpointRef, RemoteCredentialCache> _jumpHosts = [];
	private string? _password;
	private string? _keyPassphrase;

	/// <summary>True when nothing is remembered.</summary>
	public bool IsEmpty
	{
		get
		{
			lock (_gate)
				return _password is null && _keyPassphrase is null && _jumpHosts.Values.All(static cache => cache.IsEmpty);
		}
	}

	internal string? Password
	{
		get
		{
			lock (_gate)
				return _password;
		}
	}

	internal string? KeyPassphrase
	{
		get
		{
			lock (_gate)
				return _keyPassphrase;
		}
	}

	/// <summary>Forgets everything that was remembered, for the login and for the jump hosts that it goes through.</summary>
	public void Clear()
	{
		lock (_gate)
		{
			_password = null;
			_keyPassphrase = null;

			foreach (RemoteCredentialCache jumpHost in _jumpHosts.Values)
				jumpHost.Clear();
		}
	}

	/// <summary>What the person typed for a jump host that the login goes through. It belongs to this login: another login that goes through the same jump host has its own.</summary>
	internal RemoteCredentialCache ForJumpHost(EndpointRef jumpHost)
	{
		lock (_gate)
		{
			if (!_jumpHosts.TryGetValue(jumpHost, out RemoteCredentialCache? cache))
				_jumpHosts[jumpHost] = cache = new RemoteCredentialCache();

			return cache;
		}
	}

	internal void RememberPassword(string password)
	{
		ArgumentNullException.ThrowIfNull(password);

		lock (_gate)
			_password = password;
	}

	internal void RememberPassphrase(string passphrase)
	{
		ArgumentNullException.ThrowIfNull(passphrase);

		lock (_gate)
			_keyPassphrase = passphrase;
	}

	/// <summary>Forgets the password, but only when it is the one that was refused: another connection may have stored a newer one meanwhile.</summary>
	internal void ForgetPassword(string refused)
	{
		lock (_gate)
		{
			if (string.Equals(_password, refused, StringComparison.Ordinal))
				_password = null;
		}
	}

	/// <summary>Forgets the passphrase, but only when it is the one that was refused.</summary>
	internal void ForgetPassphrase(string refused)
	{
		lock (_gate)
		{
			if (string.Equals(_keyPassphrase, refused, StringComparison.Ordinal))
				_keyPassphrase = null;
		}
	}
}
