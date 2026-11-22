// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.Keys;

namespace FilenQ.TestSupport;

/// <summary>A throwaway key that <c>ssh-keygen</c> made for a test: the private file, and the public key as the library reads it.</summary>
public sealed record AgentTestKey(string PrivatePath, string PublicLine, SshPublicKey Public)
{
	public string PublicPath
		=> PrivatePath + ".pub";
}

public static class AgentKeys
{
	/// <summary>Makes an unencrypted key of a type with <c>ssh-keygen</c> in a folder that the test owns.</summary>
	/// <param name="folder">Where the key files are written.</param>
	/// <param name="name">The file name; the comment of the key is the same.</param>
	/// <param name="type"><c>ed25519</c>, <c>ecdsa</c> or <c>rsa</c>.</param>
	/// <param name="bits">The size for <c>ecdsa</c> (256, 384, 521) and <c>rsa</c>; ignored for <c>ed25519</c>.</param>
	public static async Task<AgentTestKey> GenerateAsync(string folder, string name, string type, int bits = 0)
	{
		string path = Path.Combine(folder, name);
		List<string> arguments = ["-q", "-t", type];

		if (type != "ed25519")
		{
			arguments.Add("-b");
			arguments.Add((bits == 0 ? (type == "rsa" ? 3072 : 256) : bits).ToString(System.Globalization.CultureInfo.InvariantCulture));
		}

		arguments.AddRange(["-N", string.Empty, "-C", name, "-f", path]);
		await ManagedProcess.RunAsync(ToolLocator.SshKeygen, arguments, TimeSpan.FromSeconds(60)).ConfigureAwait(false);

		string line = (await File.ReadAllTextAsync(path + ".pub").ConfigureAwait(false)).Trim();

		return new AgentTestKey(path, line, SshPublicKey.Parse(line));
	}
}
