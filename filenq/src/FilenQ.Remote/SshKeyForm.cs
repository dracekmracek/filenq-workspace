// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using FilenQ.Connections.Keys;

namespace FilenQ.Remote;

/// <summary>What is wrong with the form of the key generator, in the order that the form asks for things.</summary>
public enum SshKeyFormProblem
{
	/// <summary>Nothing: the form can be used.</summary>
	None = 0,

	/// <summary>There is no folder to save the key in, or it is not a full path.</summary>
	NoFolder,

	/// <summary>The name of the file will not do; <see cref="SshKeyForm.FileNameProblem"/> says why.</summary>
	FileName,

	/// <summary>The comment is longer than a key can carry.</summary>
	CommentTooLong,

	/// <summary>The comment has a line break or another control character in it.</summary>
	CommentHasControlCharacter,

	/// <summary>A passphrase was typed, and it is shorter than the shortest that OpenSSH takes.</summary>
	PassphraseTooShort,

	/// <summary>The passphrase and its repetition are not the same.</summary>
	PassphraseDiffers,
}

/// <summary>
/// The key generator of the details pane without a screen: what is typed, what it means, and what is wrong with it. The screen shows the fields and asks <see cref="Check"/>; when it
/// says <see cref="SshKeyFormProblem.None"/>, the kind, the comment, the file name and <see cref="ChosenPassphrase"/> go to <see cref="SshKeyGenerator"/> and <see cref="SshKeyFiles"/>.
/// The form never reads the disk: it is told by a function which names are taken (<see cref="FreeFileName"/>).
/// </summary>
public sealed class SshKeyForm
{
	/// <summary>The highest number that <see cref="FreeFileName"/> puts behind a name: a folder with so many keys has other problems.</summary>
	private const int MaxFreeNameNumber = 1000;

	private SshKeyKind _kind = SshKeyKind.Ed25519;
	private string? _typedFileName;

	/// <summary>The kind of key. The file name follows it (<c>id_ed25519</c>, <c>id_rsa</c>, <c>id_ecdsa</c>) until a name was typed.</summary>
	/// <exception cref="ArgumentOutOfRangeException">The value is not a kind that exists.</exception>
	public SshKeyKind Kind
	{
		get => _kind;
		set
		{
			if (!Enum.IsDefined(value))
				throw new ArgumentOutOfRangeException(nameof(value), value, "This kind of key is not known.");

			_kind = value;
		}
	}

	/// <summary>The name of the file of the private key: what was typed, or the name that <c>ssh-keygen</c> proposes for the kind.</summary>
	public string FileName
	{
		get => _typedFileName ?? SshKeyGenerator.DefaultFileName(_kind);
		set => _typedFileName = value ?? string.Empty;
	}

	/// <summary>The comment of the key. It may be empty.</summary>
	public string Comment { get; set; } = string.Empty;

	/// <summary>The passphrase that protects the private key. Empty for a key without one.</summary>
	public string Passphrase { get; set; } = string.Empty;

	/// <summary>The passphrase typed a second time.</summary>
	public string PassphraseRepeat { get; set; } = string.Empty;

	/// <summary>The folder to save the two files in, as a full path.</summary>
	public string? Folder { get; set; }

	/// <summary>What is wrong with <see cref="FileName"/>, or <see langword="null"/> when it will do.</summary>
	public SshKeyFileNameProblem? FileNameProblem
		=> SshKeyFiles.CheckFileName(FileName);

	/// <summary>The passphrase to protect the key with, or <see langword="null"/> for a key without one.</summary>
	public string? ChosenPassphrase
		=> Passphrase.Length > 0 ? Passphrase : null;

	/// <summary>The first problem of the form, or <see cref="SshKeyFormProblem.None"/> when the key can be made and saved.</summary>
	public SshKeyFormProblem Check()
	{
		if (string.IsNullOrWhiteSpace(Folder) || !Path.IsPathFullyQualified(Folder))
			return SshKeyFormProblem.NoFolder;

		if (FileNameProblem is not null)
			return SshKeyFormProblem.FileName;

		if (Comment.Length > SshKeyGenerator.MaxCommentLength)
			return SshKeyFormProblem.CommentTooLong;

		if (Comment.Any(char.IsControl))
			return SshKeyFormProblem.CommentHasControlCharacter;

		if (Passphrase.Length > 0 && Passphrase.Length < GeneratedSshKey.MinimumPassphraseLength)
			return SshKeyFormProblem.PassphraseTooShort;

		return string.Equals(Passphrase, PassphraseRepeat, StringComparison.Ordinal) ? SshKeyFormProblem.None : SshKeyFormProblem.PassphraseDiffers;
	}

	/// <summary>
	/// A name for the private key file that no file in the folder has, neither for the key nor for its <c>.pub</c> file: <see cref="FileName"/> itself when it is free, otherwise the
	/// name and <c>_2</c>, <c>_3</c> and so on. The name that comes out is not set; the caller decides what to do with it. When even the numbers up to 1000 are taken, <see cref="FileName"/>
	/// comes back, and saving it fails without replacing anything.
	/// </summary>
	/// <param name="exists">Tells whether a file of the folder has the name that it is given (a plain name, with <c>.pub</c> for the public key).</param>
	public string FreeFileName(Func<string, bool> exists)
	{
		ArgumentNullException.ThrowIfNull(exists);

		string name = FileName;

		if (IsFree(name, exists))
			return name;

		for (int number = 2; number <= MaxFreeNameNumber; number++)
		{
			string candidate = name + "_" + number.ToString(CultureInfo.InvariantCulture);

			if (IsFree(candidate, exists))
				return candidate;
		}

		return name;
	}

	/// <summary>The comment that <c>ssh-keygen</c> proposes: the user and the computer, as <c>user@computer</c>, made fit for a comment (no control characters, no longer than a comment can be).</summary>
	public static string DefaultComment(string? userName, string? machineName)
	{
		string user = Clean(userName);
		string machine = Clean(machineName);

		string comment = user.Length > 0 && machine.Length > 0 ? $"{user}@{machine}" : user.Length > 0 ? user : machine;

		return comment.Length > SshKeyGenerator.MaxCommentLength ? comment[..SshKeyGenerator.MaxCommentLength] : comment;
	}

	/// <summary>The comment for this user on this computer.</summary>
	public static string DefaultComment()
		=> DefaultComment(Environment.UserName, Environment.MachineName);

	private static bool IsFree(string name, Func<string, bool> exists)
		=> !exists(name) && !exists(name + ".pub");

	private static string Clean(string? text)
		=> string.Concat((text ?? string.Empty).Where(static c => !char.IsControl(c))).Trim();
}
