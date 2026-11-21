// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.Ssh;
using FilenQ.TestSupport;

namespace FilenQ.Connections.Tests;

/// <summary>
/// The question for a key's passphrase: when it is asked, how often, what is said about the answer before, and that nothing about it leaks. The keys
/// are made by the real <c>ssh-keygen</c> (<see cref="SshdFixture"/>), so these tests need it and are inconclusive without.
/// </summary>
[TestClass]
public sealed class PrivateKeyPassphraseRequestTests
{
	private const string WrongPassphrase = "definitely-not-the-passphrase-5c2e";

	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_encrypted_key_without_a_known_passphrase_asks_and_opens_with_the_answer()
	{
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync());
		List<bool> asked = [];

		PrivateKeyAuthentication authentication = new(
			sshd.PassphraseProtectedClientKeyPath,
			passphraseRequester: (refused, _) =>
			{
				asked.Add(refused);
				return ValueTask.FromResult<string?>(sshd.Passphrase);
			});

		using PreparedAuthentication prepared = await authentication.PrepareAsync("user", TestContext.CancellationToken);

		Assert.IsNotNull(prepared.Method);
		CollectionAssert.AreEqual(new[] { false }, asked, "asked once, and without any note about a wrong answer");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_wrong_answer_is_asked_again_and_the_question_says_that_the_last_one_was_refused()
	{
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync());
		List<bool> asked = [];
		string[] answers = [WrongPassphrase, sshd.Passphrase];

		PrivateKeyAuthentication authentication = new(
			sshd.PassphraseProtectedClientKeyPath,
			passphraseRequester: (refused, _) =>
			{
				asked.Add(refused);
				return ValueTask.FromResult<string?>(answers[asked.Count - 1]);
			});

		using PreparedAuthentication prepared = await authentication.PrepareAsync("user", TestContext.CancellationToken);

		Assert.IsNotNull(prepared.Method);
		CollectionAssert.AreEqual(new[] { false, true }, asked);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_stored_passphrase_that_does_not_open_the_key_leads_to_a_question_that_says_so()
	{
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync());
		List<bool> asked = [];

		PrivateKeyAuthentication authentication = new(
			sshd.PassphraseProtectedClientKeyPath,
			_ => ValueTask.FromResult<string?>(WrongPassphrase),
			(refused, _) =>
			{
				asked.Add(refused);
				return ValueTask.FromResult<string?>(sshd.Passphrase);
			});

		using PreparedAuthentication prepared = await authentication.PrepareAsync("user", TestContext.CancellationToken);

		Assert.IsNotNull(prepared.Method);
		CollectionAssert.AreEqual(new[] { true }, asked);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_stored_passphrase_that_opens_the_key_is_never_asked_about()
	{
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync());

		PrivateKeyAuthentication authentication = new(
			sshd.PassphraseProtectedClientKeyPath,
			_ => ValueTask.FromResult<string?>(sshd.Passphrase),
			(_, _) => throw new AssertFailedException("the person must not be asked when the stored passphrase opens the key"));

		using PreparedAuthentication prepared = await authentication.PrepareAsync("user", TestContext.CancellationToken);

		Assert.IsNotNull(prepared.Method);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_person_is_asked_three_times_at_most_and_the_key_then_counts_as_unusable()
	{
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync());
		List<bool> asked = [];

		PrivateKeyAuthentication authentication = new(
			sshd.PassphraseProtectedClientKeyPath,
			passphraseRequester: (refused, _) =>
			{
				asked.Add(refused);
				return ValueTask.FromResult<string?>(WrongPassphrase);
			});

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(
			async () => (await authentication.PrepareAsync("user", TestContext.CancellationToken)).Dispose());

		Assert.AreEqual(SshConnectionFailureReason.KeyLoadFailed, failure.Reason);
		CollectionAssert.AreEqual(new[] { false, true, true }, asked);
		Assert.AreEqual(PrivateKeyAuthentication.MaxPassphraseRequests, asked.Count);
		Assert.DoesNotContain(WrongPassphrase, failure.ToString(), StringComparison.Ordinal);
		Assert.DoesNotContain(sshd.Passphrase, failure.ToString(), StringComparison.Ordinal);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Declining_the_question_is_a_key_failure_and_nothing_is_asked_again()
	{
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync());
		int asked = 0;

		PrivateKeyAuthentication authentication = new(
			sshd.PassphraseProtectedClientKeyPath,
			passphraseRequester: (_, _) =>
			{
				asked++;
				return ValueTask.FromResult<string?>(null);
			});

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(
			async () => (await authentication.PrepareAsync("user", TestContext.CancellationToken)).Dispose());

		Assert.AreEqual(SshConnectionFailureReason.KeyLoadFailed, failure.Reason);
		Assert.AreEqual(1, asked);
		Assert.Contains(Path.GetFileName(sshd.PassphraseProtectedClientKeyPath), failure.Message, StringComparison.Ordinal);
		Assert.DoesNotContain(Path.GetDirectoryName(sshd.PassphraseProtectedClientKeyPath)!, failure.Message, StringComparison.Ordinal);
		Assert.IsNotNull(failure.InnerException, "the cause is kept for the log");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_empty_answer_is_the_same_as_declining()
	{
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync());
		int asked = 0;

		PrivateKeyAuthentication authentication = new(
			sshd.PassphraseProtectedClientKeyPath,
			passphraseRequester: (_, _) =>
			{
				asked++;
				return ValueTask.FromResult<string?>(string.Empty);
			});

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(
			async () => (await authentication.PrepareAsync("user", TestContext.CancellationToken)).Dispose());

		Assert.AreEqual(SshConnectionFailureReason.KeyLoadFailed, failure.Reason);
		Assert.AreEqual(1, asked);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_key_that_opens_without_a_passphrase_is_never_asked_about()
	{
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync());

		PrivateKeyAuthentication authentication = new(
			sshd.AuthorizedClientKeyPath,
			passphraseRequester: (_, _) => throw new AssertFailedException("an unencrypted key needs no passphrase"));

		using PreparedAuthentication prepared = await authentication.PrepareAsync("user", TestContext.CancellationToken);

		Assert.IsNotNull(prepared.Method);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_that_is_not_a_key_or_not_there_is_never_asked_about()
	{
		using TempDirectory directory = new("keys");
		string garbage = directory.Combine("id_garbage");
		await File.WriteAllTextAsync(garbage, "this is not a key\n", TestContext.CancellationToken);

		foreach (string path in new[] { garbage, directory.Combine("id_missing") })
		{
			PrivateKeyAuthentication authentication = new(
				path,
				passphraseRequester: (_, _) => throw new AssertFailedException("a file that cannot be read as a key is not a matter of a passphrase"));

			SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(
				async () => (await authentication.PrepareAsync("user", TestContext.CancellationToken)).Dispose());

			Assert.AreEqual(SshConnectionFailureReason.KeyLoadFailed, failure.Reason);
			Assert.Contains(Path.GetFileName(path), failure.Message, StringComparison.Ordinal, "the message names the file");
			Assert.DoesNotContain(directory.Path, failure.Message, StringComparison.Ordinal, "and not the folder it is in");
			Assert.IsNotNull(failure.InnerException, "the cause is kept for the log");
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Without_a_requester_an_encrypted_key_fails_at_once_as_before()
	{
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync());

		PrivateKeyAuthentication authentication = new(sshd.PassphraseProtectedClientKeyPath);

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(
			async () => (await authentication.PrepareAsync("user", TestContext.CancellationToken)).Dispose());

		Assert.AreEqual(SshConnectionFailureReason.KeyLoadFailed, failure.Reason);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_canceled_question_surfaces_as_cancellation_and_not_as_a_key_failure()
	{
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync());
		using CancellationTokenSource source = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);

		PrivateKeyAuthentication authentication = new(
			sshd.PassphraseProtectedClientKeyPath,
			passphraseRequester: async (_, token) =>
			{
				await source.CancelAsync();
				token.ThrowIfCancellationRequested();

				return sshd.Passphrase;
			});

		await Assert.ThrowsAsync<OperationCanceledException>(
			async () => (await authentication.PrepareAsync("user", source.Token)).Dispose());
	}
}
