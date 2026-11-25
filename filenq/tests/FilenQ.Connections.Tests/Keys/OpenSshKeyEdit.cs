// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;
using FilenQ.Connections.Keys;

namespace FilenQ.Connections.Tests.Keys;

/// <summary>Changes one field of an OpenSSH private key file that test code made, and writes the file again in the form of <c>ssh-keygen</c>. For files that ask for something that no tool would write.</summary>
internal static class OpenSshKeyEdit
{
	private const string Header = "-----BEGIN OPENSSH PRIVATE KEY-----\n";
	private const string Footer = "-----END OPENSSH PRIVATE KEY-----\n";

	/// <summary>
	/// The same file with another number of <c>bcrypt_pbkdf</c> rounds in its container, and with another name for the derivation when <paramref name="kdfName"/> is given. The section is
	/// not encrypted again, so the key does not open with it.
	/// </summary>
	public static byte[] WithBcryptRounds(byte[] file, uint rounds, string? kdfName = null)
		=> Armor(ContainerWithBcryptRounds(file, rounds, kdfName));

	/// <summary>
	/// The container of the same file (the bytes that the armor holds) with another number of rounds. With <paramref name="declaredOptionsLength"/> the options are written after that length
	/// and not after their own: SSH.NET reads the salt and the rounds from what follows the length, and does not look at how large the length says they are.
	/// </summary>
	public static byte[] ContainerWithBcryptRounds(byte[] file, uint rounds, string? kdfName = null, uint? declaredOptionsLength = null)
	{
		OpenSshKeyContainer container = OpenSshKeyContainer.Parse(file);
		Assert.AreEqual("bcrypt", container.KdfName, "the file must be encrypted: it needs a derivation to change");

		byte[] salt = new SshWireReader(container.KdfOptions).ReadString();
		byte[] options = new SshWireWriter().WriteString(salt).WriteUInt32(rounds).ToArray();

		SshWireWriter blob = new SshWireWriter()
			.WriteRaw("openssh-key-v1\0"u8)
			.WriteString(container.CipherName)
			.WriteString(kdfName ?? container.KdfName);

		_ = declaredOptionsLength is { } declared ? blob.WriteUInt32(declared).WriteRaw(options) : blob.WriteString(options);

		return blob
			.WriteUInt32(1)
			.WriteString(container.PublicBlob)
			.WriteString(container.PrivateSection)
			.ToArray();
	}

	/// <summary>A container in the armor of an OpenSSH file: the header, lines of 70 characters, the footer.</summary>
	public static byte[] Armor(byte[] container)
	{
		string base64 = Convert.ToBase64String(container);
		StringBuilder text = new(Header);

		for (int start = 0; start < base64.Length; start += 70)
			text.Append(base64, start, Math.Min(70, base64.Length - start)).Append('\n');

		text.Append(Footer);

		return Encoding.UTF8.GetBytes(text.ToString());
	}
}
