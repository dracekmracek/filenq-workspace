// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.Certificates;
using FilenQ.Connections.HostKeys;
using FilenQ.TestSupport;

namespace FilenQ.Connections.Tests;

/// <summary>
/// The rules of <see cref="ICertificateStore"/>, which every store keeps: what is not known is not trusted, a server has one trusted certificate, and a trusted certificate
/// is replaced only by forgetting it first. The in-memory store and the file store run the same tests.
/// </summary>
[TestClass]
public abstract class CertificateStoreContractTests
{
	protected static readonly HostEndpoint Host = new("ftp.example.test", 21);

	public TestContext TestContext { get; set; } = null!;

	protected CancellationToken Token => TestContext.CancellationToken;

	protected ICertificateStore Store { get; private set; } = null!;

	[TestInitialize]
	public void CreateTheStore()
		=> Store = CreateStore();

	/// <summary>Creates the store for one test: empty, and not shared with another test.</summary>
	protected abstract ICertificateStore CreateStore();

	[TestMethod]
	public async Task A_server_that_is_not_known_has_no_certificate_and_the_list_is_empty()
	{
		Assert.IsNull(await Store.FindAsync(Host, Token));
		Assert.IsEmpty(await Store.ListAsync(Token));
	}

	[TestMethod]
	public async Task A_trusted_certificate_is_found_for_its_server_and_listed()
	{
		TrustedCertificate certificate = TestCertificateData.Trusted(Host, 1, "CN=ftp.example.test, O=Example");

		await Store.AddAsync(certificate, Token);

		Assert.AreEqual(certificate, await Store.FindAsync(Host, Token));
		Assert.AreEqual(certificate, await Store.FindAsync(new HostEndpoint("ftp.example.test", 21), Token));
		CollectionAssert.AreEqual(new[] { certificate }, (await Store.ListAsync(Token)).ToArray());
		Assert.IsNull(await Store.FindAsync(new HostEndpoint("other.example.test", 21), Token), "another server does not share it");
	}

	[TestMethod]
	public async Task Trusting_the_certificate_that_is_trusted_changes_nothing()
	{
		TrustedCertificate first = TestCertificateData.Trusted(Host, 1, "CN=first", TestCertificateData.Added);
		TrustedCertificate again = TestCertificateData.Trusted(Host, 1, "CN=second", TestCertificateData.Added.AddDays(30));

		await Store.AddAsync(first, Token);
		await Store.AddAsync(again, Token);

		CollectionAssert.AreEqual(new[] { first }, (await Store.ListAsync(Token)).ToArray(), "the decision that was made first stays as it was made");
	}

	[TestMethod]
	public async Task The_host_name_is_normalized_but_the_port_is_part_of_the_identity()
	{
		await Store.AddAsync(TestCertificateData.Trusted(new HostEndpoint("FTP.Example.TEST.", 21), 1), Token);

		Assert.IsNotNull(await Store.FindAsync(new HostEndpoint("ftp.example.test", 21), Token));
		Assert.IsNull(await Store.FindAsync(new HostEndpoint("ftp.example.test", 2121), Token), "another port is another server");
		Assert.IsNull(await Store.FindAsync(new HostEndpoint("ftp.example.test", 990), Token));
	}

	[TestMethod]
	public async Task Another_certificate_for_a_server_that_has_one_is_a_conflict_and_changes_nothing()
	{
		TrustedCertificate trusted = TestCertificateData.Trusted(Host, 1);
		TrustedCertificate offered = TestCertificateData.Trusted(Host, 2);
		await Store.AddAsync(trusted, Token);

		CertificateConflictException conflict = await Assert.ThrowsAsync<CertificateConflictException>(async () => await Store.AddAsync(offered, Token));

		Assert.AreEqual(Host, conflict.Host);
		Assert.AreEqual(trusted, conflict.Trusted);
		Assert.AreEqual(offered, conflict.Offered);
		Assert.Contains(trusted.FingerprintSha256, conflict.Message, StringComparison.Ordinal);
		Assert.Contains(offered.FingerprintSha256, conflict.Message, StringComparison.Ordinal);
		CollectionAssert.AreEqual(new[] { trusted }, (await Store.ListAsync(Token)).ToArray());
	}

	[TestMethod]
	public async Task A_certificate_is_replaced_by_forgetting_the_server_first()
	{
		await Store.AddAsync(TestCertificateData.Trusted(Host, 1), Token);
		TrustedCertificate renewed = TestCertificateData.Trusted(Host, 2);

		Assert.IsTrue(await Store.RemoveHostAsync(Host, Token));
		await Store.AddAsync(renewed, Token);

		CollectionAssert.AreEqual(new[] { renewed }, (await Store.ListAsync(Token)).ToArray());
	}

	[TestMethod]
	public async Task Forgetting_a_server_forgets_that_server_only_and_says_whether_there_was_something_to_forget()
	{
		HostEndpoint other = new("other.example.test", 21);
		await Store.AddAsync(TestCertificateData.Trusted(Host, 1), Token);
		await Store.AddAsync(TestCertificateData.Trusted(other, 2), Token);
		await Store.AddAsync(TestCertificateData.Trusted(new HostEndpoint(Host.Host, 2121), 3), Token);

		Assert.IsTrue(await Store.RemoveHostAsync(Host, Token));
		Assert.IsFalse(await Store.RemoveHostAsync(Host, Token), "nothing is left to forget");
		Assert.IsFalse(await Store.RemoveHostAsync(new HostEndpoint("never.example.test", 21), Token));

		Assert.IsNull(await Store.FindAsync(Host, Token));
		Assert.IsNotNull(await Store.FindAsync(other, Token));
		Assert.IsNotNull(await Store.FindAsync(new HostEndpoint(Host.Host, 2121), Token));
		Assert.HasCount(2, await Store.ListAsync(Token));
	}

	[TestMethod]
	public async Task The_list_is_ordered_by_host_and_port_whatever_the_order_of_adding()
	{
		await Store.AddAsync(TestCertificateData.Trusted(new HostEndpoint("b.example", 21), 1), Token);
		await Store.AddAsync(TestCertificateData.Trusted(new HostEndpoint("a.example", 2121), 2), Token);
		await Store.AddAsync(TestCertificateData.Trusted(new HostEndpoint("a.example", 21), 3), Token);
		await Store.AddAsync(TestCertificateData.Trusted(new HostEndpoint("A1.example", 21), 4), Token);

		CollectionAssert.AreEqual(
			new[] { "a.example:21", "a.example:2121", "a1.example:21", "b.example:21" },
			(await Store.ListAsync(Token)).Select(certificate => $"{certificate.Host.Host}:{certificate.Host.Port}").ToArray());
	}

	[TestMethod]
	public async Task Hosts_are_ordered_by_the_code_of_their_characters_and_not_by_a_rule_of_the_alphabet()
	{
		// "_" lies between the capital letters and the small ones: by code it comes before "b", by a case-blind rule after it.
		await Store.AddAsync(TestCertificateData.Trusted(new HostEndpoint("ab.example", 21), 1), Token);
		await Store.AddAsync(TestCertificateData.Trusted(new HostEndpoint("a_b.example", 21), 2), Token);
		await Store.AddAsync(TestCertificateData.Trusted(new HostEndpoint("a-b.example", 21), 3), Token);

		CollectionAssert.AreEqual(
			new[] { "a-b.example", "a_b.example", "ab.example" },
			(await Store.ListAsync(Token)).Select(certificate => certificate.Host.Host).ToArray());
	}

	[TestMethod]
	public async Task A_fingerprint_that_differs_only_in_the_case_of_its_letters_is_another_certificate()
	{
		// Base64 tells a small letter from a capital one, so this is a different digest and not another way of writing the same one.
		TrustedCertificate trusted = TestCertificateData.Trusted(Host, 1);
		TrustedCertificate offered = new(Host, TestCertificateData.WithOtherCase(trusted.FingerprintSha256), trusted.Subject, trusted.NotAfterUtc, trusted.AddedAtUtc);
		Assert.AreNotEqual(trusted.FingerprintSha256, offered.FingerprintSha256);
		await Store.AddAsync(trusted, Token);

		_ = await Assert.ThrowsAsync<CertificateConflictException>(async () => await Store.AddAsync(offered, Token));

		CollectionAssert.AreEqual(new[] { trusted }, (await Store.ListAsync(Token)).ToArray());
	}

	[TestMethod]
	public async Task A_canceled_call_does_nothing()
	{
		using CancellationTokenSource canceled = new();
		await canceled.CancelAsync();
		await Store.AddAsync(TestCertificateData.Trusted(Host, 1), Token);

		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await Store.FindAsync(Host, canceled.Token));
		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await Store.ListAsync(canceled.Token));
		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await Store.AddAsync(TestCertificateData.Trusted(new HostEndpoint("other.example.test", 21), 2), canceled.Token));
		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await Store.RemoveHostAsync(Host, canceled.Token));

		Assert.HasCount(1, await Store.ListAsync(Token), "nothing was added and nothing was forgotten");
	}

	[TestMethod]
	public async Task The_arguments_are_checked()
	{
		_ = await Assert.ThrowsAsync<ArgumentNullException>(async () => await Store.FindAsync(null!, Token));
		_ = await Assert.ThrowsAsync<ArgumentNullException>(async () => await Store.AddAsync(null!, Token));
		_ = await Assert.ThrowsAsync<ArgumentNullException>(async () => await Store.RemoveHostAsync(null!, Token));
	}

	[TestMethod]
	public async Task Many_changes_at_once_lose_nothing_and_trust_one_certificate_for_a_server()
	{
		await Task.WhenAll(Enumerable.Range(0, 40).Select(index => Task.Run(
			async () => await Store.AddAsync(TestCertificateData.Trusted(new HostEndpoint($"host-{index}.example.test", 21), index), Token),
			Token)));

		Assert.HasCount(40, await Store.ListAsync(Token));

		// The same certificate for one server, from many callers at once: one entry.
		HostEndpoint shared = new("shared.example.test", 21);
		await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(async () => await Store.AddAsync(TestCertificateData.Trusted(shared, 500), Token), Token)));

		// Different certificates for one server, at once: one is trusted and every other caller is told about the conflict.
		HostEndpoint contested = new("contested.example.test", 21);
		Task[] attempts = [.. Enumerable.Range(0, 8).Select(index => Task.Run(async () => await Store.AddAsync(TestCertificateData.Trusted(contested, 600 + index), Token), Token))];

		int conflicts = 0;

		foreach (Task attempt in attempts)
		{
			try
			{
				await attempt;
			}
			catch (CertificateConflictException)
			{
				conflicts++;
			}
		}

		Assert.AreEqual(7, conflicts, "one of the eight got in");
		Assert.IsNotNull(await Store.FindAsync(contested, Token));
		Assert.IsNotNull(await Store.FindAsync(shared, Token));
		Assert.HasCount(42, await Store.ListAsync(Token));
	}
}

[TestClass]
public sealed class InMemoryCertificateStoreTests : CertificateStoreContractTests
{
	protected override ICertificateStore CreateStore()
		=> new InMemoryCertificateStore();

	[TestMethod]
	public async Task A_new_store_knows_nothing_of_another_one()
	{
		await Store.AddAsync(TestCertificateData.Trusted(Host, 1), Token);

		Assert.IsNull(await new InMemoryCertificateStore().FindAsync(Host, Token), "what was trusted lasts as long as the store does");
	}
}

[TestClass]
public sealed class FileCertificateStoreContractTests : CertificateStoreContractTests, IDisposable
{
	private readonly TempDirectory _directory = new("certificates");

	protected override ICertificateStore CreateStore()
		=> new FileCertificateStore(_directory.Combine("trusted.json"));

	// MSTest disposes the instance after each test.
	public void Dispose()
		=> _directory.Dispose();
}
