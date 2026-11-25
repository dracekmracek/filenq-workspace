// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using System.Text;
using FilenQ.Connections.Keys;
using FilenQ.Connections.Ssh;
using FilenQ.Connections.Tests.Keys;
using Renci.SshNet;

namespace FilenQ.Connections.Tests;

/// <summary>
/// The guard against a key file that asks for too much (<see cref="PrivateKeyFileGuard"/>) must see what SSH.NET sees, in every form in which SSH.NET sees it. Every form is first shown to
/// open a real key with SSH.NET (that is the oracle: a form that SSH.NET refuses is of no interest), and then the same form that asks for billions of rounds, or for terabytes of memory,
/// must be refused by the guard, and the same form that asks for what <c>ssh-keygen</c> asks for must pass.
/// </summary>
[TestClass]
public sealed class PrivateKeyFileFormsTests
{
	private const string Passphrase = "a passphrase for the forms of a key file";

	private static readonly string[] PuttyFormNames =
	[
		"as the writer of the tests writes it",
		"Windows line breaks",
		"a byte order mark of UTF-8",
		"UTF-16 little endian",
		"UTF-16 big endian",
		"UTF-32 little endian",
		"UTF-32 big endian",
	];

	public static IEnumerable<object[]> OpenSshForms { get; } = [.. OpenSshKeyForms.Names.Select(static name => new object[] { name })];

	public static IEnumerable<object[]> PuttyForms { get; } = [.. PuttyFormNames.Select(static name => new object[] { name })];

	private static byte[] OpenSshFile()
		=> SshKeyGeneratorTests.SharedKey(SshKeyKind.Ed25519).ExportPrivateKey(Passphrase, kdfRounds: 2);

	private static byte[] PuttyFile()
		=> PuttyKeyFileWriter.Write(SshKeyGeneratorTests.SharedKey(SshKeyKind.Ed25519), PuttyKeyVersion.Version3, Passphrase, "a comment");

	private static byte[] PuttyIn(string form, byte[] file)
	{
		string text = Encoding.UTF8.GetString(file);

		return form switch
		{
			"as the writer of the tests writes it" => file,
			"Windows line breaks" => Encoding.UTF8.GetBytes(text.Replace("\n", "\r\n", StringComparison.Ordinal)),
			"a byte order mark of UTF-8" => OpenSshKeyForms.WithMark(new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), text),
			"UTF-16 little endian" => OpenSshKeyForms.WithMark(new UnicodeEncoding(bigEndian: false, byteOrderMark: true), text),
			"UTF-16 big endian" => OpenSshKeyForms.WithMark(new UnicodeEncoding(bigEndian: true, byteOrderMark: true), text),
			"UTF-32 little endian" => OpenSshKeyForms.WithMark(new UTF32Encoding(bigEndian: false, byteOrderMark: true), text),
			"UTF-32 big endian" => OpenSshKeyForms.WithMark(new UTF32Encoding(bigEndian: true, byteOrderMark: true), text),
			_ => throw new ArgumentOutOfRangeException(nameof(form), form, "no such form"),
		};
	}

	private static void AssertOpensWithSshNet(byte[] file)
	{
		using MemoryStream stream = new(file, writable: false);
		using PrivateKeyFile key = new(stream, Passphrase);

		Assert.IsNotNull(key.Key);
	}

	[TestMethod]
	[DynamicData(nameof(OpenSshForms))]
	public void SSH_NET_opens_a_key_that_is_written_in_the_form_of_an_openssh_file(string form)
		=> AssertOpensWithSshNet(OpenSshKeyForms.Make(form, OpenSshFile(), rounds: 2));

	[TestMethod]
	[DynamicData(nameof(OpenSshForms))]
	public void The_guard_refuses_a_key_in_the_form_that_asks_for_billions_of_rounds(string form)
	{
		string? found = PrivateKeyFileGuard.FindExcessiveCost(OpenSshKeyForms.Make(form, OpenSshFile(), rounds: 4294967295));

		Assert.Contains("4294967295 rounds of bcrypt", found ?? string.Empty);
	}

	[TestMethod]
	[DynamicData(nameof(OpenSshForms))]
	public void The_guard_refuses_a_key_in_the_form_that_asks_for_one_round_more_than_it_gives(string form)
	{
		string limit = (PrivateKeyFileGuard.MaxBcryptRounds + 1).ToString(CultureInfo.InvariantCulture);
		string? found = PrivateKeyFileGuard.FindExcessiveCost(OpenSshKeyForms.Make(form, OpenSshFile(), PrivateKeyFileGuard.MaxBcryptRounds + 1));

		Assert.Contains($"{limit} rounds of bcrypt", found ?? string.Empty);
	}

	[TestMethod]
	[DynamicData(nameof(OpenSshForms))]
	public void The_guard_lets_a_key_in_the_form_pass_when_it_asks_for_what_ssh_keygen_asks_for(string form)
	{
		Assert.IsNull(PrivateKeyFileGuard.FindExcessiveCost(OpenSshKeyForms.Make(form, OpenSshFile(), rounds: 16)));
		Assert.IsNull(PrivateKeyFileGuard.FindExcessiveCost(OpenSshKeyForms.Make(form, OpenSshFile(), PrivateKeyFileGuard.MaxBcryptRounds)));
	}

	[TestMethod]
	[DynamicData(nameof(PuttyForms))]
	public void SSH_NET_opens_a_key_that_is_written_in_the_form_of_a_putty_file(string form)
		=> AssertOpensWithSshNet(PuttyIn(form, PuttyFile()));

	[TestMethod]
	[DynamicData(nameof(PuttyForms))]
	public void The_guard_refuses_a_putty_file_in_the_form_that_asks_for_terabytes_of_memory(string form)
	{
		string hostile = Encoding.UTF8.GetString(PuttyFile()).Replace("Argon2-Memory: 8192", "Argon2-Memory: 2147483647", StringComparison.Ordinal);

		Assert.Contains("2147483647 KiB of memory", PrivateKeyFileGuard.FindExcessiveCost(PuttyIn(form, Encoding.UTF8.GetBytes(hostile))) ?? string.Empty);
	}

	[TestMethod]
	[DynamicData(nameof(PuttyForms))]
	public void The_guard_lets_a_putty_file_in_the_form_pass_when_it_asks_for_what_the_writer_asks_for(string form)
		=> Assert.IsNull(PrivateKeyFileGuard.FindExcessiveCost(PuttyIn(form, PuttyFile())));
}
