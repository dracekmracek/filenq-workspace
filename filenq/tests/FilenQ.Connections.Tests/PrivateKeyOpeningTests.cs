// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using FilenQ.Connections.Keys;
using FilenQ.Connections.Ssh;
using FilenQ.Connections.Tests.Keys;
using FilenQ.TestSupport;
using Org.BouncyCastle.Crypto;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace FilenQ.Connections.Tests;

/// <summary>
/// How a private key file is opened for a login (<c>PrivateKeyAuthentication</c>, without a server): that a key which cannot be used ends as the failure of an unusable key and never as
/// whatever SSH.NET happened to throw, that the passphrase is asked again for the formats whose wrong passphrase is not an <c>SshException</c>, that a file which asks for too much is
/// refused before anything is spent on it, and that the caller is neither held nor kept waiting while a key is derived. The keys of the PEM and PKCS#8 formats are made by the real
/// <c>ssh-keygen</c>, so the tests that need them are inconclusive without it (<c>docs/KNOWN_LIMITATIONS.md</c>, G13 and G14).
/// </summary>
[TestClass]
public sealed class PrivateKeyOpeningTests
{
	private const string Passphrase = "a passphrase for the opening tests";
	private const string WrongPassphrase = "definitely-not-the-passphrase-3e19";

	public TestContext TestContext { get; set; } = null!;

	// Damaged files at random places (a fixed seed): whatever SSH.NET answers, the key is unusable and nothing else escapes. The files that are encrypted with bcrypt are only cut and have
	// lines taken out, because a changed bit in the number of rounds is a file that asks for a different cost.
	[TestMethod]
	[Timeout(180_000)]
	public async Task A_damaged_key_file_is_an_unusable_key_and_nothing_else()
	{
		using TempDirectory directory = new("filenq-damaged");
		string path = Path.Combine(directory.Path, "damaged.key");
		Random random = new(20261125);
		PuttyArgon2Settings cheap = new(1024, 1, 1);
		int attempts = 0;
		int refused = 0;
		int opened = 0;

		foreach (SshKeyKind kind in new[] { SshKeyKind.Ed25519, SshKeyKind.Rsa3072, SshKeyKind.EcdsaP256 })
		{
			GeneratedSshKey key = SshKeyGeneratorTests.SharedKey(kind);

			(string Format, byte[] Content, string? Passphrase, bool ChangeBytes)[] originals =
			[
				("putty 2", PuttyKeyFileWriter.Write(key, PuttyKeyVersion.Version2, null, "damaged"), null, true),
				("putty 2 encrypted", PuttyKeyFileWriter.Write(key, PuttyKeyVersion.Version2, Passphrase, "damaged"), Passphrase, true),
				("putty 3", PuttyKeyFileWriter.Write(key, PuttyKeyVersion.Version3, null, "damaged"), null, true),
				("putty 3 encrypted", PuttyKeyFileWriter.Write(key, PuttyKeyVersion.Version3, Passphrase, "damaged", cheap), Passphrase, true),
				("openssh", key.ExportPrivateKey(), null, true),
				("openssh encrypted", key.ExportPrivateKey(Passphrase, kdfRounds: 2), Passphrase, false),
			];

			foreach ((string format, byte[] content, string? passphrase, bool changeBytes) in originals)
			{
				foreach ((string how, byte[] damaged) in Damage(content, random, changeBytes))
				{
					await File.WriteAllBytesAsync(path, damaged, TestContext.CancellationToken);
					PrivateKeyAuthentication authentication = new(path, _ => ValueTask.FromResult(passphrase));
					attempts++;

					try
					{
						using PreparedAuthentication prepared = await authentication.PrepareAsync("user", TestContext.CancellationToken);
						opened++;
					}
					catch (SshConnectionFailedException failure)
					{
						Assert.AreEqual(SshConnectionFailureReason.KeyLoadFailed, failure.Reason, $"{kind} {format}, {how}");
						refused++;
					}
					catch (Exception other)
					{
						Assert.Fail($"{kind} {format}, {how}: {other.GetType().FullName} escaped: {other.Message}");
					}
				}
			}
		}

		Assert.IsGreaterThan(2000, attempts, "the test has to damage many files");
		Assert.IsGreaterThan(attempts / 2, refused, "most damaged files cannot be used");
		Assert.IsGreaterThan(0, opened, "some changes (a comment, a padding byte) leave a key that opens, which shows that the files are keys");
	}

	// The exceptions of SSH.NET that are not an SshException, for files that a person may well have made by mistake. Each is what SSH.NET 2026.0.0 throws; if a newer version
	// throws something else, the test says so and the notes on the format (docs/KNOWN_LIMITATIONS.md, G13) are read again.
	[TestMethod]
	public async Task A_putty_file_with_a_changed_hex_string_is_an_unusable_key_and_not_a_format_exception()
	{
		using TempDirectory directory = new("filenq-hex");
		GeneratedSshKey key = SshKeyGeneratorTests.SharedKey(SshKeyKind.Ed25519);
		string text = Encoding.UTF8.GetString(PuttyKeyFileWriter.Write(key, PuttyKeyVersion.Version3, Passphrase, "hex", new PuttyArgon2Settings(1024, 1, 1)));

		foreach (string line in new[] { "Private-MAC", "Argon2-Salt" })
		{
			string path = Path.Combine(directory.Path, $"{line}.ppk");
			string damaged = Regex.Replace(text, $"^{line}: [0-9a-f]+$", $"{line}: abc", RegexOptions.Multiline);
			Assert.AreNotEqual(text, damaged, line);
			await File.WriteAllTextAsync(path, damaged, TestContext.CancellationToken);

			SshConnectionFailedException failure = await RefusedAsync(new PrivateKeyAuthentication(path, _ => ValueTask.FromResult<string?>(Passphrase)));

			Assert.AreEqual(SshConnectionFailureReason.KeyLoadFailed, failure.Reason, line);
			Assert.IsInstanceOfType<FormatException>(failure.InnerException, line);
		}
	}

	[TestMethod]
	public async Task An_openssh_file_with_a_line_too_many_is_an_unusable_key_and_not_a_format_exception()
	{
		using TempDirectory directory = new("filenq-base64");
		string path = Path.Combine(directory.Path, "k");
		string[] lines = Encoding.UTF8.GetString(SshKeyGeneratorTests.SharedKey(SshKeyKind.Ed25519).ExportPrivateKey()).TrimEnd('\n').Split('\n');

		// A line of 70 characters twice: the base 64 text is no longer a whole number of groups of four.
		await File.WriteAllTextAsync(path, string.Join('\n', [.. lines[..3], lines[2], .. lines[3..]]) + "\n", TestContext.CancellationToken);

		SshConnectionFailedException failure = await RefusedAsync(new PrivateKeyAuthentication(path));

		Assert.AreEqual(SshConnectionFailureReason.KeyLoadFailed, failure.Reason);
		Assert.IsInstanceOfType<FormatException>(failure.InnerException);
	}

	[TestMethod]
	public async Task A_pem_key_of_which_the_passphrase_is_wrong_is_asked_again_and_the_right_one_opens_it()
	{
		using TempDirectory directory = new("filenq-pem");
		string path = await MakeKeyFileAsync(directory, SshKeyKind.Rsa3072, "PEM", Passphrase);
		List<bool> asked = [];
		string[] answers = [WrongPassphrase, Passphrase];

		PrivateKeyAuthentication authentication = new(path, passphraseRequester: (refused, _) =>
		{
			asked.Add(refused);
			return ValueTask.FromResult<string?>(answers[asked.Count - 1]);
		});

		using PreparedAuthentication prepared = await authentication.PrepareAsync("user", TestContext.CancellationToken);

		Assert.IsNotNull(prepared.Method);
		CollectionAssert.AreEqual(new[] { false, true }, asked, "asked for the passphrase, then once more because the first one was refused");
	}

	[TestMethod]
	public async Task A_pkcs8_key_without_a_known_passphrase_asks_and_a_wrong_answer_is_asked_again()
	{
		using TempDirectory directory = new("filenq-pkcs8");
		string path = await MakeKeyFileAsync(directory, SshKeyKind.Rsa3072, "PKCS8", Passphrase);
		List<bool> asked = [];
		string[] answers = [WrongPassphrase, Passphrase];

		PrivateKeyAuthentication authentication = new(path, passphraseRequester: (refused, _) =>
		{
			asked.Add(refused);
			return ValueTask.FromResult<string?>(answers[asked.Count - 1]);
		});

		using PreparedAuthentication prepared = await authentication.PrepareAsync("user", TestContext.CancellationToken);

		Assert.IsNotNull(prepared.Method);
		CollectionAssert.AreEqual(new[] { false, true }, asked, "asked because none was known, then because the first answer was refused");
	}

	[TestMethod]
	[DataRow("PEM")]
	[DataRow("PKCS8")]
	public async Task A_key_with_the_passphrase_that_is_known_opens_without_a_question(string format)
	{
		using TempDirectory directory = new("filenq-known");
		string path = await MakeKeyFileAsync(directory, SshKeyKind.Rsa3072, format, Passphrase);
		int asked = 0;

		PrivateKeyAuthentication authentication = new(path, _ => ValueTask.FromResult<string?>(Passphrase), (_, _) =>
		{
			asked++;
			return ValueTask.FromResult<string?>(null);
		});

		using PreparedAuthentication prepared = await authentication.PrepareAsync("user", TestContext.CancellationToken);

		Assert.IsNotNull(prepared.Method);
		Assert.AreEqual(0, asked);
	}

	[TestMethod]
	[DataRow("PEM", typeof(CryptographicException))]
	[DataRow("PKCS8", typeof(InvalidCipherTextException))]
	public async Task A_passphrase_that_is_wrong_every_time_is_asked_for_three_times_and_ends_as_an_unusable_key(string format, Type expectedInner)
	{
		using TempDirectory directory = new("filenq-wrong");
		string path = await MakeKeyFileAsync(directory, SshKeyKind.Rsa3072, format, Passphrase);

		// One wrong passphrase in about 256 ends in another exception (the next test); this one pins the usual one, so it looks for a passphrase that does.
		string wrong = FindPassphrase(await File.ReadAllBytesAsync(path, TestContext.CancellationToken), expectedInner.IsInstanceOfType, 5000);
		int asked = 0;

		PrivateKeyAuthentication authentication = new(path, passphraseRequester: (_, _) =>
		{
			asked++;
			return ValueTask.FromResult<string?>(wrong);
		});

		SshConnectionFailedException failure = await RefusedAsync(authentication);

		Assert.AreEqual(SshConnectionFailureReason.KeyLoadFailed, failure.Reason);
		Assert.AreEqual(PrivateKeyAuthentication.MaxPassphraseRequests, asked);
		Assert.IsInstanceOfType(failure.InnerException, expectedInner);
		Assert.DoesNotContain(wrong, failure.ToString());
		Assert.DoesNotContain(Passphrase, failure.ToString());
	}

	// A PEM or a PKCS#8 file has no check of its passphrase: a wrong one decrypts to garbage, and in about one case in 256 the padding of the garbage is right, so that SSH.NET reads on and
	// throws what its reading of garbage throws (an ArgumentException for PKCS#8, an AsnContentException for PEM) and not what it throws for a wrong passphrase. 8,000 wrong passphrases of
	// each format were tried before this was handled: 38 ended so for PKCS#8 and 32 for PEM, and the person was not asked again. The test looks for such a passphrase for the file that it made,
	// so that it does not depend on luck.
	[TestMethod]
	[DataRow("PEM")]
	[DataRow("PKCS8")]
	public async Task A_wrong_passphrase_that_leaves_a_valid_padding_is_asked_again_like_any_other(string format)
	{
		using TempDirectory directory = new("filenq-unlucky");
		string path = await MakeKeyFileAsync(directory, SshKeyKind.Rsa3072, format, Passphrase);
		string unlucky = FindPassphrase(await File.ReadAllBytesAsync(path, TestContext.CancellationToken), static ex => ex is not (CryptographicException or SshException or InvalidCipherTextException), 5000);
		List<bool> asked = [];

		PrivateKeyAuthentication authentication = new(path, _ => ValueTask.FromResult<string?>(unlucky), (refused, _) =>
		{
			asked.Add(refused);
			return ValueTask.FromResult<string?>(Passphrase);
		});

		using PreparedAuthentication prepared = await authentication.PrepareAsync("user", TestContext.CancellationToken);

		Assert.IsNotNull(prepared.Method);
		CollectionAssert.AreEqual(new[] { true }, asked, "asked once, because the passphrase that was tried is not the one");
	}

	// SSH.NET 2026.0.0 cannot read an ECDSA key in the PEM or the PKCS#8 format that names its curve by its full parameters, which is how the ssh-keygen of macOS (OpenSSH 10.5, LibreSSL 3.3.6) writes
	// every such file, with or without a passphrase, whatever the curve. That is a gap of the library, not of the key: the same key in the OpenSSH format opens. The failure is an unusable key and
	// no passphrase is asked for it again, because the passphrase is not what is wrong. The ssh-keygen of Ubuntu (OpenSSH 9.6, OpenSSL) names the curve, and its files open (first run on Linux,
	// 2026-11-30): what a tool writes is not the same everywhere, so this test accepts both outcomes, each with what it must show. The failure itself is tested with a file that is made here.
	[TestMethod]
	[DataRow(SshKeyKind.EcdsaP256, "PEM", null)]
	[DataRow(SshKeyKind.EcdsaP384, "PEM", null)]
	[DataRow(SshKeyKind.EcdsaP521, "PEM", null)]
	[DataRow(SshKeyKind.EcdsaP256, "PKCS8", null)]
	[DataRow(SshKeyKind.EcdsaP521, "PKCS8", null)]
	[DataRow(SshKeyKind.EcdsaP256, "PEM", "a passphrase for the ecdsa key")]
	[DataRow(SshKeyKind.EcdsaP256, "PKCS8", "a passphrase for the ecdsa key")]
	public async Task An_ecdsa_key_in_the_pem_or_pkcs8_format_that_ssh_keygen_writes_opens_or_is_an_unusable_key_and_no_passphrase_is_asked_for(SshKeyKind kind, string format, string? passphrase)
	{
		using TempDirectory directory = new("filenq-ecdsa");
		string path = await MakeKeyFileAsync(directory, kind, format, passphrase);

		(SshConnectionFailedException? failure, int asked) = await TryOpenAsync(path, passphrase);

		Assert.AreEqual(0, asked, "the passphrase is not what is wrong");

		if (failure is null)
			return;

		Assert.AreEqual(SshConnectionFailureReason.KeyLoadFailed, failure.Reason);
		Assert.IsInstanceOfType<AsnContentException>(failure.InnerException);
	}

	[TestMethod]
	[DataRow("PEM")]
	[DataRow("PKCS8")]
	public async Task An_ecdsa_key_whose_curve_is_written_as_parameters_is_an_unusable_key_that_no_passphrase_is_asked_for(string format)
	{
		using TempDirectory directory = new("filenq-ecdsa-explicit");
		string path = Path.Combine(directory.Path, $"explicit-{format}.key");
		await File.WriteAllTextAsync(path, WriteKeyWithExplicitCurve(format), TestContext.CancellationToken);

		if (!OperatingSystem.IsWindows())
			File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);

		(SshConnectionFailedException? failure, int asked) = await TryOpenAsync(path, null);

		Assert.AreEqual(0, asked, "the passphrase is not what is wrong");
		Assert.IsNotNull(failure, "SSH.NET read a key whose curve is written as parameters; the limit of the library that FilenQ reports as an unusable key is gone.");
		Assert.AreEqual(SshConnectionFailureReason.KeyLoadFailed, failure.Reason);
		Assert.IsInstanceOfType<AsnContentException>(failure.InnerException);
	}

	[TestMethod]
	public async Task The_same_ecdsa_key_in_the_openssh_format_opens()
	{
		using TempDirectory directory = new("filenq-ecdsa-openssh");
		string path = await MakeKeyFileAsync(directory, SshKeyKind.EcdsaP256, "RFC4716", Passphrase);

		using PreparedAuthentication prepared = await new PrivateKeyAuthentication(path, _ => ValueTask.FromResult<string?>(Passphrase)).PrepareAsync("user", TestContext.CancellationToken);

		Assert.IsNotNull(prepared.Method);
	}

	[TestMethod]
	public async Task A_putty_file_that_asks_for_more_memory_than_is_allowed_is_refused_and_nothing_is_derived()
	{
		using TempDirectory directory = new("filenq-hostile");
		string path = await WriteHostilePuttyFileAsync(directory, "Argon2-Memory: 1024", "Argon2-Memory: 2097152");
		int asked = 0;

		PrivateKeyAuthentication authentication = new(path, _ => ValueTask.FromResult<string?>(Passphrase), (_, _) =>
		{
			asked++;
			return ValueTask.FromResult<string?>(Passphrase);
		});

		SshConnectionFailedException failure = await RefusedAsync(authentication);

		Assert.AreEqual(SshConnectionFailureReason.KeyLoadFailed, failure.Reason);
		Assert.Contains("asks for more than FilenQ gives to open a key", failure.Message);
		Assert.Contains("2097152 KiB of memory", failure.Message);
		Assert.Contains("'hostile.ppk'", failure.Message);
		Assert.DoesNotContain(directory.Path, failure.Message);
		Assert.DoesNotContain(Passphrase, failure.ToString());
		Assert.AreEqual(0, asked, "another passphrase would not make the file cost less");
	}

	[TestMethod]
	public async Task A_putty_file_that_asks_for_years_of_passes_is_refused_at_once()
	{
		using TempDirectory directory = new("filenq-hostile-passes");
		string path = await WriteHostilePuttyFileAsync(directory, "Argon2-Passes: 1", "Argon2-Passes: 4000000000");

		SshConnectionFailedException failure = await RefusedAsync(new PrivateKeyAuthentication(path, _ => ValueTask.FromResult<string?>(Passphrase)));

		Assert.Contains("4000000000 passes over 1024 KiB", failure.Message);
	}

	[TestMethod]
	public async Task An_openssh_file_that_asks_for_billions_of_rounds_is_refused_at_once()
	{
		using TempDirectory directory = new("filenq-hostile-rounds");
		string path = Path.Combine(directory.Path, "rounds.key");
		await File.WriteAllBytesAsync(path, OpenSshKeyEdit.WithBcryptRounds(SshKeyGeneratorTests.SharedKey(SshKeyKind.Ed25519).ExportPrivateKey(Passphrase, kdfRounds: 2), 4000000000), TestContext.CancellationToken);

		SshConnectionFailedException failure = await RefusedAsync(new PrivateKeyAuthentication(path, _ => ValueTask.FromResult<string?>(Passphrase)));

		Assert.Contains("4000000000 rounds of bcrypt", failure.Message);
		Assert.Contains("'rounds.key'", failure.Message);
	}

	[TestMethod]
	[DataRow("four dashes")]
	[DataRow("a comment line")]
	[DataRow("another opening in front")]
	[DataRow("UTF-16 little endian")]
	[DataRow("UTF-32 big endian")]
	[DataRow(OpenSshKeyForms.OptionsLengthOfOne)]
	public async Task An_openssh_file_in_a_form_that_ssh_keygen_does_not_write_is_refused_at_once_all_the_same(string form)
	{
		using TempDirectory directory = new("filenq-hostile-form");
		string path = Path.Combine(directory.Path, "form.key");
		await File.WriteAllBytesAsync(path, OpenSshKeyForms.Make(form, SshKeyGeneratorTests.SharedKey(SshKeyKind.Ed25519).ExportPrivateKey(Passphrase, kdfRounds: 2), 4000000000), TestContext.CancellationToken);

		SshConnectionFailedException failure = await RefusedAsync(new PrivateKeyAuthentication(path, _ => ValueTask.FromResult<string?>(Passphrase)));

		Assert.Contains("4000000000 rounds of bcrypt", failure.Message);
	}

	[TestMethod]
	public async Task A_putty_file_in_utf_16_that_asks_for_terabytes_of_memory_is_refused_at_once_all_the_same()
	{
		using TempDirectory directory = new("filenq-hostile-form");
		string path = Path.Combine(directory.Path, "form.ppk");
		string hostile = Encoding.UTF8.GetString(PuttyKeyFileWriter.Write(SshKeyGeneratorTests.SharedKey(SshKeyKind.Ed25519), PuttyKeyVersion.Version3, Passphrase, "form")).Replace("Argon2-Memory: 8192", "Argon2-Memory: 2147483647", StringComparison.Ordinal);
		await File.WriteAllBytesAsync(path, OpenSshKeyForms.WithMark(new UnicodeEncoding(bigEndian: false, byteOrderMark: true), hostile), TestContext.CancellationToken);

		SshConnectionFailedException failure = await RefusedAsync(new PrivateKeyAuthentication(path, _ => ValueTask.FromResult<string?>(Passphrase)));

		Assert.Contains("2147483647 KiB of memory", failure.Message);
	}

	[TestMethod]
	public async Task A_file_that_is_too_large_to_be_a_key_is_refused_without_being_read_into_ssh_net()
	{
		using TempDirectory directory = new("filenq-large");
		string path = Path.Combine(directory.Path, "movie.mkv");
		await File.WriteAllBytesAsync(path, new byte[PrivateKeyFileGuard.MaxFileBytes + 1], TestContext.CancellationToken);

		SshConnectionFailedException failure = await RefusedAsync(new PrivateKeyAuthentication(path));

		Assert.AreEqual(SshConnectionFailureReason.KeyLoadFailed, failure.Reason);
		Assert.Contains("larger than the 262144 bytes", failure.Message);
		Assert.IsNull(failure.InnerException);
	}

	[TestMethod]
	public async Task A_file_that_is_not_there_is_an_unusable_key_that_names_the_file()
	{
		using TempDirectory directory = new("filenq-missing");

		SshConnectionFailedException failure = await RefusedAsync(new PrivateKeyAuthentication(Path.Combine(directory.Path, "missing.key")));

		Assert.AreEqual(SshConnectionFailureReason.KeyLoadFailed, failure.Reason);
		Assert.Contains("'missing.key'", failure.Message);
		Assert.IsInstanceOfType<FileNotFoundException>(failure.InnerException);
	}

	// The derivation of 128 MiB over four passes takes about half a second; the call has to return before it ends, whoever calls.
	[TestMethod]
	public async Task The_caller_is_not_held_while_the_key_is_derived()
	{
		using TempDirectory directory = new("filenq-held");
		string path = await WriteHeavyPuttyFileAsync(directory);

		ValueTask<PreparedAuthentication> pending = new PrivateKeyAuthentication(path, _ => ValueTask.FromResult<string?>(Passphrase)).PrepareAsync("user", TestContext.CancellationToken);

		Assert.IsFalse(pending.IsCompleted, "the derivation has to run on another thread than the caller's");

		using PreparedAuthentication prepared = await pending;

		Assert.IsNotNull(prepared.Method);
	}

	[TestMethod]
	public async Task A_cancel_ends_the_wait_for_a_derivation_at_once()
	{
		using TempDirectory directory = new("filenq-cancel");
		string path = await WriteHeavyPuttyFileAsync(directory);
		PrivateKeyAuthentication authentication = new(path, _ => ValueTask.FromResult<string?>(Passphrase));

		Stopwatch whole = Stopwatch.StartNew();
		using (PreparedAuthentication first = await authentication.PrepareAsync("user", TestContext.CancellationToken))
			Assert.IsNotNull(first.Method);

		TimeSpan fullDerivation = whole.Elapsed;

		using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		cancellation.CancelAfter(TimeSpan.FromMilliseconds(30));
		Stopwatch canceled = Stopwatch.StartNew();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () =>
		{
			using PreparedAuthentication prepared = await authentication.PrepareAsync("user", cancellation.Token);
		});

		Assert.IsLessThan(fullDerivation / 2, canceled.Elapsed, "the wait ends when the cancel comes and not when the derivation does");

		// The derivation goes on in the background and its key is disposed of when it ends; the next open of the same file is as it was.
		using PreparedAuthentication again = await authentication.PrepareAsync("user", TestContext.CancellationToken);
		Assert.IsNotNull(again.Method);
	}

	[TestMethod]
	public async Task A_token_that_is_canceled_before_the_call_is_not_waited_for()
	{
		using TempDirectory directory = new("filenq-precanceled");
		string path = await WriteHeavyPuttyFileAsync(directory);
		using CancellationTokenSource cancellation = new();
		await cancellation.CancelAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () =>
		{
			using PreparedAuthentication prepared = await new PrivateKeyAuthentication(path, _ => ValueTask.FromResult<string?>(Passphrase)).PrepareAsync("user", cancellation.Token);
		});
	}

	private async Task<SshConnectionFailedException> RefusedAsync(PrivateKeyAuthentication authentication)
	{
		using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		limit.CancelAfter(TimeSpan.FromSeconds(30));

		return await Assert.ThrowsAsync<SshConnectionFailedException>(async () =>
		{
			using PreparedAuthentication prepared = await authentication.PrepareAsync("user", limit.Token);
		});
	}

	/// <summary>
	/// Opens the key file for a login the way the connector does and reports how that ended: the failure (<see langword="null"/> when the key opened) and how often the person was asked
	/// for another passphrase.
	/// </summary>
	private async Task<(SshConnectionFailedException? Failure, int Asked)> TryOpenAsync(string path, string? passphrase)
	{
		int asked = 0;

		PrivateKeyAuthentication authentication = new(path, _ => ValueTask.FromResult(passphrase), (_, _) =>
		{
			asked++;
			return ValueTask.FromResult<string?>("another passphrase");
		});

		using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		limit.CancelAfter(TimeSpan.FromSeconds(30));

		try
		{
			using PreparedAuthentication prepared = await authentication.PrepareAsync("user", limit.Token);

			Assert.IsNotNull(prepared.Method);

			return (null, asked);
		}
		catch (SshConnectionFailedException ex)
		{
			return (ex, asked);
		}
	}

	/// <summary>
	/// A new ECDSA key (NIST P-256) in the PEM (SEC1) or the PKCS#8 format, with its curve written as the full parameters (RFC 3279: the prime field, the coefficients, the base point, the order, the cofactor
	/// and the seed) and not as the name of the curve, which is how the ssh-keygen of macOS writes it. The values are those of the curve in SEC 2.
	/// </summary>
	private static string WriteKeyWithExplicitCurve(string format)
	{
		using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
		ECParameters parameters = key.ExportParameters(includePrivateParameters: true);
		byte[] point = [0x04, .. parameters.Q.X!, .. parameters.Q.Y!];

		AsnWriter curve = new(AsnEncodingRules.DER);

		using (curve.PushSequence())
		{
			curve.WriteInteger(1);

			using (curve.PushSequence())
			{
				curve.WriteObjectIdentifier("1.2.840.10045.1.1");
				curve.WriteIntegerUnsigned(Convert.FromHexString("FFFFFFFF00000001000000000000000000000000FFFFFFFFFFFFFFFFFFFFFFFF"));
			}

			using (curve.PushSequence())
			{
				curve.WriteOctetString(Convert.FromHexString("FFFFFFFF00000001000000000000000000000000FFFFFFFFFFFFFFFFFFFFFFFC"));
				curve.WriteOctetString(Convert.FromHexString("5AC635D8AA3A93E7B3EBBD55769886BC651D06B0CC53B0F63BCE3C3E27D2604B"));
				curve.WriteBitString(Convert.FromHexString("C49D360886E704936A6678E1139D26B7819F7E90"));
			}

			curve.WriteOctetString(Convert.FromHexString("046B17D1F2E12C4247F8BCE6E563A440F277037D812DEB33A0F4A13945D898C2964FE342E2FE1A7F9B8EE7EB4A7C0F9E162BCE33576B315ECECBB6406837BF51F5"));
			curve.WriteIntegerUnsigned(Convert.FromHexString("FFFFFFFF00000000FFFFFFFFFFFFFFFFBCE6FAADA7179E84F3B9CAC2FC632551"));
			curve.WriteInteger(1);
		}

		bool pem = format == "PEM";
		AsnWriter ecPrivateKey = new(AsnEncodingRules.DER);

		using (ecPrivateKey.PushSequence())
		{
			ecPrivateKey.WriteInteger(1);
			ecPrivateKey.WriteOctetString(parameters.D!);

			if (pem)
			{
				using (ecPrivateKey.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0)))
					ecPrivateKey.WriteEncodedValue(curve.Encode());
			}

			using (ecPrivateKey.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 1)))
				ecPrivateKey.WriteBitString(point);
		}

		if (pem)
			return PemEncoding.WriteString("EC PRIVATE KEY", ecPrivateKey.Encode());

		AsnWriter pkcs8 = new(AsnEncodingRules.DER);

		using (pkcs8.PushSequence())
		{
			pkcs8.WriteInteger(0);

			using (pkcs8.PushSequence())
			{
				pkcs8.WriteObjectIdentifier("1.2.840.10045.2.1");
				pkcs8.WriteEncodedValue(curve.Encode());
			}

			pkcs8.WriteOctetString(ecPrivateKey.Encode());
		}

		return PemEncoding.WriteString("PRIVATE KEY", pkcs8.Encode());
	}

	/// <summary>A key made by the generator, written in a format that the generator does not write: <c>ssh-keygen -p</c> converts it, and gives it a passphrase (or none).</summary>
	private async Task<string> MakeKeyFileAsync(TempDirectory directory, SshKeyKind kind, string format, string? passphrase)
	{
		string keygen = Integration.Require(() => ToolLocator.SshKeygen);
		string path = Path.Combine(directory.Path, $"{kind}-{format}.key");
		await File.WriteAllBytesAsync(path, SshKeyGeneratorTests.SharedKey(kind).ExportPrivateKey(), TestContext.CancellationToken);

		if (!OperatingSystem.IsWindows())
			File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);

		_ = await ManagedProcess.RunAsync(keygen, ["-q", "-p", "-P", string.Empty, "-N", passphrase ?? string.Empty, "-m", format, "-f", path], TimeSpan.FromSeconds(30));

		return path;
	}

	/// <summary>The first of the passphrases <c>"{WrongPassphrase}-0"</c>, <c>"-1"</c> and so on with which SSH.NET fails in the way that <paramref name="failureIs"/> says; none of them is the right one.</summary>
	private static string FindPassphrase(byte[] file, Func<Exception, bool> failureIs, int attempts)
	{
		for (int i = 0; i < attempts; i++)
		{
			string candidate = $"{WrongPassphrase}-{i}";

			try
			{
				using MemoryStream stream = new(file, writable: false);
				using PrivateKeyFile opened = new(stream, candidate);
			}
			catch (Exception ex) when (failureIs(ex))
			{
				return candidate;
			}
			catch (Exception)
			{
				// another way to fail: the next passphrase
			}
		}

		Assert.Inconclusive($"none of {attempts} wrong passphrases made SSH.NET fail in the way that the test needs");

		return string.Empty;
	}

	/// <summary>A version 3 file that is cheap to make and whose header is then changed to ask for what no tool writes.</summary>
	private async Task<string> WriteHostilePuttyFileAsync(TempDirectory directory, string find, string replace)
	{
		string text = Encoding.UTF8.GetString(PuttyKeyFileWriter.Write(SshKeyGeneratorTests.SharedKey(SshKeyKind.Ed25519), PuttyKeyVersion.Version3, Passphrase, "hostile", new PuttyArgon2Settings(1024, 1, 1)));
		Assert.Contains(find, text);

		string path = Path.Combine(directory.Path, "hostile.ppk");
		await File.WriteAllTextAsync(path, text.Replace(find, replace, StringComparison.Ordinal), TestContext.CancellationToken);

		return path;
	}

	private async Task<string> WriteHeavyPuttyFileAsync(TempDirectory directory)
	{
		string path = Path.Combine(directory.Path, "heavy.ppk");
		await File.WriteAllBytesAsync(
			path,
			PuttyKeyFileWriter.Write(SshKeyGeneratorTests.SharedKey(SshKeyKind.Ed25519), PuttyKeyVersion.Version3, Passphrase, "heavy", new PuttyArgon2Settings(131072, 4, 1)),
			TestContext.CancellationToken);

		return path;
	}

	/// <summary>The file cut at several lengths, changed in single bits and bytes (when <paramref name="changeBytes"/>), and with each line taken out and doubled.</summary>
	private static IEnumerable<(string How, byte[] Damaged)> Damage(byte[] content, Random random, bool changeBytes)
	{
		for (int i = 0; i < 25; i++)
		{
			int length = (int)((long)content.Length * i / 25);
			yield return ($"cut at {length}", content[..length]);
		}

		yield return ($"cut at {content.Length - 1}", content[..^1]);

		for (int i = 0; changeBytes && i < 40; i++)
		{
			int position = random.Next(content.Length);
			byte[] flipped = (byte[])content.Clone();
			flipped[position] ^= (byte)(1 << random.Next(8));
			yield return ($"bit changed at {position}", flipped);

			byte[] replaced = (byte[])content.Clone();
			replaced[position] = (byte)random.Next(32, 127);
			yield return ($"byte {position} replaced", replaced);
		}

		string[] lines = Encoding.UTF8.GetString(content).Split('\n');

		for (int i = 0; i < lines.Length; i++)
		{
			yield return ($"line {i} taken out", Encoding.UTF8.GetBytes(string.Join('\n', lines.Where((_, index) => index != i))));
			yield return ($"line {i} doubled", Encoding.UTF8.GetBytes(string.Join('\n', lines.SelectMany((line, index) => index == i ? new[] { line, line } : new[] { line }))));
		}
	}
}
