// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Connections.Ssh;

/// <summary>The algorithms an established SSH connection agreed on. Names are the SSH wire names; a MAC is empty for an authenticated cipher such as AES-GCM.</summary>
public sealed record SshNegotiatedAlgorithms(
	string KeyExchange,
	string HostKey,
	string ClientCipher,
	string ServerCipher,
	string ClientMac,
	string ServerMac)
{
	/// <summary>The negotiated algorithms that exist only because of an <see cref="SshLegacyAlgorithms"/> opt-in. Empty for a fully modern connection.</summary>
	public IReadOnlyList<string> LegacyInUse
	{
		get
		{
			List<string> names = [];

			foreach (string name in new[] { KeyExchange, HostKey, ClientCipher, ServerCipher, ClientMac, ServerMac })
			{
				if (SshAlgorithmPolicy.FlagFor(name) is not SshLegacyAlgorithms.None && !names.Contains(name))
					names.Add(name);
			}

			return names;
		}
	}

	/// <summary>The opt-ins that this connection actually needed. A subset of what the options allowed.</summary>
	public SshLegacyAlgorithms LegacyFlagsInUse
	{
		get
		{
			SshLegacyAlgorithms flags = SshLegacyAlgorithms.None;

			foreach (string name in new[] { KeyExchange, HostKey, ClientCipher, ServerCipher, ClientMac, ServerMac })
				flags |= SshAlgorithmPolicy.FlagFor(name);

			return flags;
		}
	}
}
