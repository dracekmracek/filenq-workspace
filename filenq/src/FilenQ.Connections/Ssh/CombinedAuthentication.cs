// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Connections.Ssh;

/// <summary>
/// Several logins that a server requires one after the other (OpenSSH <c>AuthenticationMethods publickey,keyboard-interactive</c>): a key and then the code of a second factor, or a
/// password and then a code. The server says after every login that was accepted which one it wants next, and the connection offers the next of these that the server names; the order of the parts
/// matters only when the server names several at once.
/// </summary>
/// <remarks>
/// Nothing is asked before it is needed: a part that is not named by the server is not used, so the questions of a <see cref="KeyboardInteractiveAuthentication"/> are not asked when the key
/// that comes first is refused. Every part is prepared before the connection is made, as it is when it stands alone (a key is opened, a password is asked for), so a part that cannot be prepared fails the
/// connection before anything is sent, and what the other parts had prepared is released.
/// </remarks>
public sealed class CombinedAuthentication : SshAuthentication
{
	private readonly SshAuthentication[] _parts;

	/// <param name="parts">At least two logins that use different methods (one key or agent login, one password, one keyboard-interactive login), in the order in which the server is expected to want them.</param>
	/// <exception cref="ArgumentException">There are fewer than two, one is missing, one is a combination itself or two use the same method.</exception>
	public CombinedAuthentication(params SshAuthentication[] parts)
	{
		ArgumentNullException.ThrowIfNull(parts);

		if (parts.Length < 2)
			throw new ArgumentException("A combination needs at least two logins.", nameof(parts));

		HashSet<string> methods = new(StringComparer.Ordinal);

		foreach (SshAuthentication part in parts)
		{
			if (part is null)
				throw new ArgumentException("A login of the combination is missing.", nameof(parts));

			if (part is CombinedAuthentication)
				throw new ArgumentException("A combination cannot hold another combination: list the logins in one.", nameof(parts));

			if (!methods.Add(part.WireName))
				throw new ArgumentException($"Two logins of the combination use the method '{part.WireName}'.", nameof(parts));
		}

		_parts = [.. parts];
	}

	internal override string WireName
		=> string.Join(',', _parts.Select(static part => part.WireName));

	internal override async ValueTask<PreparedAuthentication> PrepareAsync(string userName, CancellationToken cancellationToken)
	{
		List<PreparedAuthentication> prepared = new(_parts.Length);

		try
		{
			foreach (SshAuthentication part in _parts)
				prepared.Add(await part.PrepareAsync(userName, cancellationToken).ConfigureAwait(false));

			return new PreparedAuthentication([.. prepared.SelectMany(static item => item.Methods)], [.. prepared]);
		}
		catch
		{
			foreach (PreparedAuthentication item in prepared)
				item.Dispose();

			throw;
		}
	}
}
