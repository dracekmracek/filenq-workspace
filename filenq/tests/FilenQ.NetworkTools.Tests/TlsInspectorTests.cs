// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using System.Formats.Asn1;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FilenQ.NetworkTools.Tls;
using FilenQ.TestSupport;

namespace FilenQ.NetworkTools.Tests;

[TestClass]
public sealed class TlsInspectorTests
{
	private static readonly IPAddress First = IPAddress.Parse("192.0.2.1");
	private static readonly IPAddress Second = IPAddress.Parse("192.0.2.2");
	private static readonly IPAddress Third = IPAddress.Parse("192.0.2.3");

	public TestContext TestContext { get; set; } = null!;

	private static NetworkTarget Local(int port)
		=> new("127.0.0.1", port);

	private static TlsInspectionOptions Trusting(X509Certificate2 root, string serverName = "app.test.local")
		=> new() { ServerName = serverName, RootCertificates = [TlsTestCertificates.PublicPart(root)] };

	private Task<TlsInspection> InspectAsync(TlsTestServer server, TlsInspectionOptions? options)
		=> new TlsInspector().InspectAsync(Local(server.Port), options, TestContext.CancellationToken);

	/// <summary>
	/// One connection that takes no part in what a test measures. The TLS server of Windows asks the address that its certificate names for the issuer, once, when it first uses the
	/// certificate (observed on a hosted runner: a server alone, without any client looking at the certificate, made that request); a test that counts the requests to that address
	/// would count the server's own.
	/// </summary>
	private async Task WarmUpAsync(TlsTestServer server, X509Certificate2 presented)
	{
		using TcpClient connection = new();

		await connection.ConnectAsync(IPAddress.Loopback, server.Port, TestContext.CancellationToken);

		using SslStream tls = new(connection.GetStream(), leaveInnerStreamOpen: false);

		await tls.AuthenticateAsClientAsync(
			new SslClientAuthenticationOptions
			{
				TargetHost = "app.test.local",
				AllowTlsResume = false,
				RemoteCertificateValidationCallback = (_, certificate, _, _) => certificate is not null && certificate.GetRawCertData().AsSpan().SequenceEqual(presented.RawData),
			},
			TestContext.CancellationToken);

		// The request of the server, if there is one, reaches the address a moment after the handshake that caused it is over.
		await Task.Delay(TimeSpan.FromMilliseconds(300), TestContext.CancellationToken);
	}

	private static string Fingerprint(X509Certificate2 certificate)
		=> TlsCertificateFingerprint.Compute(certificate.RawData);

	// ---- the verdict of a chain ---------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task A_server_with_a_trusted_chain_is_described_and_accepted()
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 intermediate = TlsTestCertificates.CreateIntermediate(root, "FilenQ Test Intermediate");
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(intermediate, "app.test.local", dnsNames: ["app.test.local", "*.svc.test.local"], addresses: [IPAddress.Loopback]);

		await using TlsTestServer server = new(leaf, chain: [intermediate]);

		TlsInspection result = await InspectAsync(server, Trusting(root));

		Assert.AreEqual(TlsInspectionOutcome.Completed, result.Outcome);
		Assert.IsTrue(result.Accepted);
		Assert.AreEqual(TlsCertificateProblems.None, result.Problems);
		Assert.AreEqual("app.test.local", result.ServerName);
		Assert.AreEqual(NameResolution.NotNeeded, result.Resolution);
		Assert.AreEqual(IPAddress.Loopback, result.Address);
		Assert.AreEqual(1, result.Attempts.Count);
		Assert.AreEqual(TcpAttemptOutcome.Connected, result.Attempts[0].Outcome);
		Assert.IsNull(result.FailureDetail);
		Assert.IsGreaterThanOrEqualTo(TimeSpan.Zero, result.HandshakeElapsed);
		Assert.IsTrue(result.Protocol is TlsProtocolVersion.Tls12 or TlsProtocolVersion.Tls13, $"Protocol: {result.Protocol}");
		Assert.IsFalse(string.IsNullOrWhiteSpace(result.CipherSuite));
		Assert.IsNull(result.ApplicationProtocol);

		Assert.IsGreaterThanOrEqualTo(2, result.Chain.Count);
		Assert.AreEqual(Fingerprint(leaf), result.Chain[0].FingerprintSha256);
		Assert.AreEqual(Fingerprint(intermediate), result.Chain[1].FingerprintSha256);
		Assert.IsFalse(result.Chain[0].IsCertificateAuthority);
		Assert.IsTrue(result.Chain[1].IsCertificateAuthority);
		CollectionAssert.AreEqual(new[] { "app.test.local", "*.svc.test.local", "127.0.0.1" }, result.Chain[0].Names.ToArray());
		Assert.AreEqual(3, result.Chain[0].NameCount);

		TimeSpan remaining = result.RemainingValidity!.Value;
		Assert.IsGreaterThan(TimeSpan.FromDays(88), remaining);
		Assert.IsLessThan(TimeSpan.FromDays(91), remaining);
	}

	[TestMethod]
	[DataRow("app.test.local", TlsCertificateProblems.None)]
	[DataRow("APP.Test.LOCAL", TlsCertificateProblems.None)]
	[DataRow("web.svc.test.local", TlsCertificateProblems.None)]
	[DataRow("a.b.svc.test.local", TlsCertificateProblems.NameMismatch)]
	[DataRow("svc.test.local", TlsCertificateProblems.NameMismatch)]
	[DataRow("other.test.local", TlsCertificateProblems.NameMismatch)]
	[DataRow("test.local", TlsCertificateProblems.NameMismatch)]
	public async Task A_name_that_the_certificate_lists_is_accepted_and_one_that_it_does_not_is_a_mismatch(string serverName, TlsCertificateProblems expected)
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(root, "ignored common name", dnsNames: ["app.test.local", "*.svc.test.local"]);

		await using TlsTestServer server = new(leaf);

		TlsInspection result = await InspectAsync(server, Trusting(root, serverName));

		Assert.AreEqual(TlsInspectionOutcome.Completed, result.Outcome);
		Assert.AreEqual(expected, result.Problems);
		Assert.AreEqual(expected is TlsCertificateProblems.None, result.Accepted);
	}

	[TestMethod]
	public async Task The_name_that_was_given_is_checked_and_sent_in_its_one_plain_form()
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(root, "app.test.local", dnsNames: ["app.test.local"]);

		await using TlsTestServer server = new(leaf);

		TlsInspection result = await InspectAsync(server, Trusting(root, "App.TEST.local."));

		Assert.AreEqual("app.test.local", result.ServerName);
		Assert.IsTrue(result.Accepted);
		CollectionAssert.AreEqual(new[] { "app.test.local" }, server.ServerNames.ToArray());
	}

	[TestMethod]
	public async Task The_host_of_the_target_is_the_name_when_none_is_given_and_an_address_is_sent_as_no_name()
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(root, "by address", addresses: [IPAddress.Loopback]);

		await using TlsTestServer server = new(leaf);

		TlsInspection result = await new TlsInspector().InspectAsync(Local(server.Port), new TlsInspectionOptions { RootCertificates = [TlsTestCertificates.PublicPart(root)] }, TestContext.CancellationToken);

		Assert.AreEqual("127.0.0.1", result.ServerName);
		Assert.IsTrue(result.Accepted);
		CollectionAssert.AreEqual(new[] { string.Empty }, server.ServerNames.ToArray());
	}

	[TestMethod]
	public async Task The_common_name_of_a_certificate_does_not_name_a_server()
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(root, "app.test.local", dnsNames: ["other.test.local"]);

		await using TlsTestServer server = new(leaf);

		TlsInspection result = await InspectAsync(server, Trusting(root));

		Assert.AreEqual(TlsCertificateProblems.NameMismatch, result.Problems);
		Assert.IsFalse(result.Accepted);
	}

	[TestMethod]
	public async Task An_address_is_checked_against_the_addresses_of_the_certificate_and_not_against_its_names()
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 byAddress = TlsTestCertificates.CreateServer(root, "by address", addresses: [IPAddress.Loopback]);
		using X509Certificate2 byName = TlsTestCertificates.CreateServer(root, "by name", dnsNames: ["localhost", "127.0.0.1"]);

		await using TlsTestServer addressServer = new(byAddress);
		await using TlsTestServer nameServer = new(byName);

		TlsInspectionOptions options = new() { RootCertificates = [TlsTestCertificates.PublicPart(root)] };

		TlsInspection matching = await new TlsInspector().InspectAsync(Local(addressServer.Port), options, TestContext.CancellationToken);
		TlsInspection mismatching = await new TlsInspector().InspectAsync(Local(nameServer.Port), options, TestContext.CancellationToken);

		Assert.AreEqual("127.0.0.1", matching.ServerName);
		Assert.AreEqual(TlsCertificateProblems.None, matching.Problems);
		Assert.IsTrue(matching.Accepted);
		Assert.AreEqual(TlsCertificateProblems.NameMismatch, mismatching.Problems, "A DNS name that looks like an address must not match an address.");
		Assert.IsFalse(mismatching.Accepted);
	}

	[TestMethod]
	public async Task An_authority_that_is_not_trusted_is_reported_and_the_handshake_still_completes()
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(root, "app.test.local", dnsNames: ["app.test.local"]);

		await using TlsTestServer server = new(leaf);

		TlsInspection result = await InspectAsync(server, new TlsInspectionOptions { ServerName = "app.test.local" });

		Assert.AreEqual(TlsInspectionOutcome.Completed, result.Outcome);
		Assert.IsFalse(result.Accepted);
		Assert.AreEqual(TlsCertificateProblems.UnknownAuthority, result.Problems);
		Assert.IsGreaterThanOrEqualTo(1, result.Chain.Count);
		Assert.AreEqual(Fingerprint(leaf), result.Chain[0].FingerprintSha256);
	}

	[TestMethod]
	public async Task A_certificate_that_has_expired_is_reported_with_its_negative_remaining_validity()
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(root, "app.test.local", dnsNames: ["app.test.local"], notBefore: DateTimeOffset.UtcNow.AddDays(-30), notAfter: DateTimeOffset.UtcNow.AddDays(-1));

		await using TlsTestServer server = new(leaf);

		TlsInspection result = await InspectAsync(server, Trusting(root));

		Assert.AreEqual(TlsInspectionOutcome.Completed, result.Outcome, result.FailureDetail);
		Assert.AreEqual(TlsCertificateProblems.OutsideValidity, result.Problems);
		Assert.IsFalse(result.Accepted);
		Assert.IsLessThan(TimeSpan.Zero, result.RemainingValidity!.Value);
	}

	[TestMethod]
	public async Task A_certificate_that_is_not_valid_yet_is_reported()
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(root, "app.test.local", dnsNames: ["app.test.local"], notBefore: DateTimeOffset.UtcNow.AddDays(1), notAfter: DateTimeOffset.UtcNow.AddDays(10));

		await using TlsTestServer server = new(leaf);

		TlsInspection result = await InspectAsync(server, Trusting(root));

		Assert.AreEqual(TlsInspectionOutcome.Completed, result.Outcome, result.FailureDetail);
		Assert.AreEqual(TlsCertificateProblems.OutsideValidity, result.Problems);
		Assert.IsFalse(result.Accepted);
		Assert.IsGreaterThan(TimeSpan.Zero, result.RemainingValidity!.Value);
	}

	[TestMethod]
	public async Task A_certificate_made_for_another_purpose_is_not_accepted()
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(root, "app.test.local", dnsNames: ["app.test.local"], serverAuthentication: false);

		await using TlsTestServer server = new(leaf);

		TlsInspection result = await InspectAsync(server, Trusting(root));

		Assert.AreEqual(TlsInspectionOutcome.Completed, result.Outcome, result.FailureDetail);
		Assert.IsFalse(result.Accepted);
		Assert.IsTrue(result.Problems.HasFlag(TlsCertificateProblems.Untrustworthy), $"Problems: {result.Problems}");
		CollectionAssert.AreEqual(new[] { "clientAuth" }, result.Chain[0].ExtendedKeyUsages.ToArray());
	}

	// ---- pins -----------------------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task A_self_signed_certificate_is_accepted_only_when_it_is_pinned()
	{
		using X509Certificate2 own = TlsTestCertificates.CreateSelfSignedServer("self.test.local", ["self.test.local"]);
		using X509Certificate2 other = TlsTestCertificates.CreateSelfSignedServer("other.test.local", ["other.test.local"]);

		await using TlsTestServer server = new(own);

		TlsInspection unpinned = await InspectAsync(server, new TlsInspectionOptions { ServerName = "self.test.local" });
		TlsInspection wrongPin = await InspectAsync(server, new TlsInspectionOptions { ServerName = "self.test.local", PinnedFingerprints = [Fingerprint(other)] });
		TlsInspection pinned = await InspectAsync(server, new TlsInspectionOptions { ServerName = "self.test.local", PinnedFingerprints = [Fingerprint(own)] });

		Assert.IsFalse(unpinned.Accepted);
		Assert.AreEqual(TlsCertificateProblems.UnknownAuthority, unpinned.Problems);
		Assert.IsTrue(unpinned.Chain[0].IsSelfIssued);
		Assert.IsFalse(wrongPin.Accepted);
		Assert.AreEqual(TlsCertificateProblems.UnknownAuthority, wrongPin.Problems);
		Assert.IsTrue(pinned.Accepted);
		Assert.AreEqual(TlsCertificateProblems.None, pinned.Problems);
	}

	[TestMethod]
	public async Task When_only_a_pinned_certificate_is_accepted_the_chain_and_the_names_of_another_are_not_looked_at()
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(root, "app.test.local", dnsNames: ["app.test.local"]);
		using X509Certificate2 other = TlsTestCertificates.CreateSelfSignedServer("other.test.local", ["other.test.local"]);

		await using TlsTestServer server = new(leaf);

		TlsInspectionOptions trusting = Trusting(root);

		TlsInspection notPinned = await InspectAsync(server, trusting with { RequirePinned = true, PinnedFingerprints = [Fingerprint(other)] });
		TlsInspection pinned = await InspectAsync(server, trusting with { RequirePinned = true, PinnedFingerprints = [Fingerprint(leaf)] });

		Assert.IsFalse(notPinned.Accepted);
		Assert.AreEqual(TlsCertificateProblems.NotPinned, notPinned.Problems);
		Assert.IsTrue(pinned.Accepted);
		Assert.AreEqual(TlsCertificateProblems.None, pinned.Problems);
	}

	// ---- what is reported about a certificate ------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	[DataRow(TestKeyKind.EcdsaP256, TestKeyKind.EcdsaP256, "ECDSA", 256, "P-256", "ecdsa-with-SHA256")]
	[DataRow(TestKeyKind.EcdsaP384, TestKeyKind.EcdsaP256, "ECDSA", 384, "P-384", "ecdsa-with-SHA384")]
	[DataRow(TestKeyKind.Rsa2048, TestKeyKind.Rsa2048, "RSA", 2048, null, "sha256WithRSAEncryption")]
	public async Task The_key_and_the_signature_of_a_certificate_are_named(TestKeyKind leafKey, TestKeyKind authorityKey, string algorithm, int bits, string? curve, string signature)
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority(authorityKey);
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(root, "app.test.local", dnsNames: ["app.test.local"], kind: leafKey);

		await using TlsTestServer server = new(leaf);

		TlsInspection result = await InspectAsync(server, Trusting(root));

		Assert.AreEqual(TlsInspectionOutcome.Completed, result.Outcome, result.FailureDetail);

		TlsCertificateInfo info = result.Chain[0];

		Assert.AreEqual(algorithm, info.PublicKeyAlgorithm);
		Assert.AreEqual(bits, info.PublicKeyBits);
		Assert.AreEqual(curve, info.Curve);
		Assert.AreEqual(signature, info.SignatureAlgorithm);
		CollectionAssert.AreEqual(new[] { "serverAuth" }, info.ExtendedKeyUsages.ToArray());
		Assert.Contains("DigitalSignature", info.KeyUsages);
		Assert.IsFalse(info.IsSelfIssued);
	}

	[TestMethod]
	public async Task A_certificate_with_hostile_text_is_described_without_characters_that_could_change_what_is_shown()
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(root, "evil\u202Ename\r\nSecond line \u001b[31mred", dnsNames: ["app.test.local"]);

		await using TlsTestServer server = new(leaf);

		TlsInspection result = await InspectAsync(server, Trusting(root));

		Assert.AreEqual(TlsInspectionOutcome.Completed, result.Outcome, result.FailureDetail);

		string subject = result.Chain[0].Subject;

		Assert.IsFalse(subject.Any(static c => char.IsControl(c) || c is '\u202E' or '\u2028' or '\u2029'), $"Subject: {subject}");
		Assert.Contains("evil", subject);
		Assert.Contains("red", subject);
	}

	[TestMethod]
	public async Task A_certificate_with_many_names_lists_a_bounded_number_and_is_judged_by_all_of_them()
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();

		string[] names = [.. Enumerable.Range(0, 200).Select(static i => $"n{i}.test.local")];

		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(root, "many names", dnsNames: names);

		await using TlsTestServer server = new(leaf);

		TlsInspection result = await InspectAsync(server, Trusting(root, "n199.test.local"));

		Assert.AreEqual(TlsInspectionOutcome.Completed, result.Outcome, result.FailureDetail);
		Assert.AreEqual(64, result.Chain[0].Names.Count);
		Assert.AreEqual(200, result.Chain[0].NameCount);
		Assert.AreEqual("n0.test.local", result.Chain[0].Names[0]);
		Assert.IsTrue(result.Accepted, "A name beyond the listed ones is still a name of the certificate.");
	}

	// ---- the oracle: openssl ------------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	[DataRow(TestKeyKind.EcdsaP256, TestKeyKind.EcdsaP256)]
	[DataRow(TestKeyKind.EcdsaP384, TestKeyKind.EcdsaP256)]
	[DataRow(TestKeyKind.Rsa2048, TestKeyKind.Rsa2048)]
	public async Task A_certificate_is_described_as_openssl_describes_it(TestKeyKind leafKey, TestKeyKind authorityKey)
	{
		string openssl = Integration.Require(static () => ToolLocator.OpenSsl);

		X509Certificate2 root = TlsTestCertificates.SharedAuthority(authorityKey);
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(root, "oracle.test.local", dnsNames: ["oracle.test.local", "*.oracle.test.local"], addresses: [IPAddress.Loopback, IPAddress.IPv6Loopback], kind: leafKey);

		await using TlsTestServer server = new(leaf);

		TlsInspection result = await InspectAsync(server, Trusting(root, "oracle.test.local"));

		Assert.AreEqual(TlsInspectionOutcome.Completed, result.Outcome, result.FailureDetail);

		TlsCertificateInfo info = result.Chain[0];
		OpenSslCertificate expected = await OpenSslCertificate.ReadAsync(openssl, leaf, TestContext.CancellationToken);

		Assert.AreEqual(expected.Serial, info.SerialNumber);
		Assert.AreEqual(expected.Fingerprint, info.FingerprintSha256Hex);
		Assert.AreEqual(expected.NotBefore, info.NotBefore);
		Assert.AreEqual(expected.NotAfter, info.NotAfter);
		Assert.AreEqual(expected.SignatureAlgorithm, info.SignatureAlgorithm);
		Assert.AreEqual(expected.KeyBits, info.PublicKeyBits);
		Assert.AreEqual(expected.Curve, info.Curve);
		Assert.AreEqual(expected.IsAuthority, info.IsCertificateAuthority);
		CollectionAssert.AreEquivalent(expected.Names.ToArray(), info.Names.ToArray());
	}

	// ---- what is sent -------------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task The_inspection_sends_no_data_and_closes_the_connection_when_it_is_done()
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(root, "app.test.local", dnsNames: ["app.test.local"]);

		await using TlsTestServer server = new(leaf);

		TlsInspection result = await InspectAsync(server, Trusting(root));

		Assert.AreEqual(TlsInspectionOutcome.Completed, result.Outcome, result.FailureDetail);
		Assert.IsTrue(await TestWait.UntilAsync(() => server.EndedByClient + server.EndedAbruptly >= 1, TimeSpan.FromSeconds(15), TestContext.CancellationToken), "The connection was not closed.");
		Assert.AreEqual(1, server.Accepted);
		Assert.AreEqual(1, server.Handshakes);
		Assert.AreEqual(0L, server.ApplicationBytes, "The inspection sent application data to the server.");
		Assert.AreEqual(1, server.EndedByClient, "The connection was not closed with the message that closes TLS.");
		Assert.AreEqual(0, server.EndedAbruptly);
	}

	// ---- versions and protocols -----------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task The_version_that_is_asked_for_is_the_one_that_is_used()
	{
		using X509Certificate2 own = TlsTestCertificates.CreateSelfSignedServer("self.test.local", ["self.test.local"]);

		await using TlsTestServer server = new(own);

		TlsInspection tls12 = await InspectAsync(server, new TlsInspectionOptions { Protocols = TlsProtocolSelection.Tls12 });

		Assert.AreEqual(TlsInspectionOutcome.Completed, tls12.Outcome, tls12.FailureDetail);
		Assert.AreEqual(TlsProtocolVersion.Tls12, tls12.Protocol);

		TlsInspection modern = await InspectAsync(server, new TlsInspectionOptions());

		Assert.AreEqual(TlsInspectionOutcome.Completed, modern.Outcome, modern.FailureDetail);
		Assert.AreEqual(await TlsPlatform.SupportsTls13Async() ? TlsProtocolVersion.Tls13 : TlsProtocolVersion.Tls12, modern.Protocol, "The best version that this machine and the server share.");
	}

	[TestMethod]
	public async Task A_server_that_speaks_only_tls_12_is_reached_by_default_and_not_when_tls_13_is_demanded()
	{
		using X509Certificate2 own = TlsTestCertificates.CreateSelfSignedServer("self.test.local", ["self.test.local"]);

		await using TlsTestServer server = new(own, protocols: SslProtocols.Tls12);

		TlsInspection modern = await InspectAsync(server, new TlsInspectionOptions());
		TlsInspection demanded = await InspectAsync(server, new TlsInspectionOptions { Protocols = TlsProtocolSelection.Tls13 });

		Assert.AreEqual(TlsInspectionOutcome.Completed, modern.Outcome, modern.FailureDetail);
		Assert.AreEqual(TlsProtocolVersion.Tls12, modern.Protocol);
		Assert.AreEqual(TlsInspectionOutcome.HandshakeFailed, demanded.Outcome);
		Assert.AreEqual(TlsProtocolVersion.Unknown, demanded.Protocol);
		Assert.IsFalse(string.IsNullOrWhiteSpace(demanded.FailureDetail));
		Assert.IsFalse(demanded.Accepted);
	}

	[TestMethod]
	public async Task A_server_that_speaks_only_tls_13_is_reached_where_the_machine_speaks_it_and_not_when_tls_12_is_demanded()
	{
		using X509Certificate2 own = TlsTestCertificates.CreateSelfSignedServer("self.test.local", ["self.test.local"]);

		await using TlsTestServer server = new(own, protocols: SslProtocols.Tls13);

		TlsInspection modern = await InspectAsync(server, new TlsInspectionOptions());
		TlsInspection demanded = await InspectAsync(server, new TlsInspectionOptions { Protocols = TlsProtocolSelection.Tls12 });

		if (await TlsPlatform.SupportsTls13Async())
		{
			Assert.AreEqual(TlsInspectionOutcome.Completed, modern.Outcome, $"{modern.FailureDetail} | the server saw: {server.LastHandshakeFailure ?? "no failed handshake"}");
			Assert.AreEqual(TlsProtocolVersion.Tls13, modern.Protocol);
		}
		else
		{
			Assert.AreEqual(TlsInspectionOutcome.HandshakeFailed, modern.Outcome, "A machine that cannot speak TLS 1.3 reports that it cannot.");
		}

		Assert.AreEqual(TlsInspectionOutcome.HandshakeFailed, demanded.Outcome);
	}

	[TestMethod]
	public async Task The_protocol_for_the_application_is_the_one_that_the_server_chooses_from_those_that_were_offered()
	{
		using X509Certificate2 own = TlsTestCertificates.CreateSelfSignedServer("self.test.local", ["self.test.local"]);

		await using TlsTestServer server = new(own, applicationProtocols: ["h2", "http/1.1"]);

		TlsInspection both = await InspectAsync(server, new TlsInspectionOptions { ApplicationProtocols = ["h2", "http/1.1"] });
		TlsInspection only = await InspectAsync(server, new TlsInspectionOptions { ApplicationProtocols = ["http/1.1"] });
		TlsInspection none = await InspectAsync(server, new TlsInspectionOptions());

		Assert.AreEqual("h2", both.ApplicationProtocol);
		Assert.AreEqual("http/1.1", only.ApplicationProtocol);
		Assert.IsNull(none.ApplicationProtocol);
	}

	// ---- failures -------------------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task A_server_that_does_not_speak_tls_is_a_failed_handshake_without_a_certificate()
	{
		using X509Certificate2 own = TlsTestCertificates.CreateSelfSignedServer("self.test.local", ["self.test.local"]);

		await using TlsTestServer server = new(own, behavior: TlsServerBehavior.PlainText);

		TlsInspection result = await InspectAsync(server, null);

		Assert.AreEqual(TlsInspectionOutcome.HandshakeFailed, result.Outcome);
		Assert.IsFalse(string.IsNullOrWhiteSpace(result.FailureDetail));
		Assert.IsLessThanOrEqualTo(300, result.FailureDetail!.Length);
		Assert.IsEmpty(result.Chain);
		Assert.IsNull(result.RemainingValidity);
		Assert.IsFalse(result.Accepted);
		Assert.AreEqual(TlsCertificateProblems.NotPresented, result.Problems);
		Assert.AreEqual(TlsProtocolVersion.Unknown, result.Protocol);
		Assert.IsNull(result.CipherSuite);
		Assert.AreEqual(IPAddress.Loopback, result.Address, "The connection itself was made.");
	}

	[TestMethod]
	public async Task A_server_that_hangs_up_is_a_failed_handshake()
	{
		using X509Certificate2 own = TlsTestCertificates.CreateSelfSignedServer("self.test.local", ["self.test.local"]);

		await using TlsTestServer server = new(own, behavior: TlsServerBehavior.CloseAtOnce);

		TlsInspection result = await InspectAsync(server, null);

		Assert.AreEqual(TlsInspectionOutcome.HandshakeFailed, result.Outcome);
		Assert.IsFalse(string.IsNullOrWhiteSpace(result.FailureDetail));
		Assert.IsEmpty(result.Chain);
	}

	[TestMethod]
	public async Task A_server_that_never_answers_is_a_timeout_and_the_connection_is_closed()
	{
		await using LoopbackServer server = new();

		TlsInspection result = await new TlsInspector().InspectAsync(Local(server.Port), new TlsInspectionOptions { HandshakeTimeout = TimeSpan.FromMilliseconds(400) }, TestContext.CancellationToken);

		Assert.AreEqual(TlsInspectionOutcome.TimedOut, result.Outcome);
		Assert.IsGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(300), result.HandshakeElapsed);
		Assert.IsLessThan(TimeSpan.FromSeconds(10), result.HandshakeElapsed, "The handshake was waited for as long as the time of the whole inspection and not as long as its own.");
		Assert.IsTrue(await server.WaitForClosedAsync(1, TimeSpan.FromSeconds(10), TestContext.CancellationToken), "The connection was not closed.");
	}

	[TestMethod]
	public async Task The_time_for_the_whole_inspection_ends_a_handshake_that_has_more_time_of_its_own()
	{
		await using LoopbackServer server = new();
		long started = Stopwatch.GetTimestamp();

		TlsInspection result = await new TlsInspector().InspectAsync(
			Local(server.Port),
			new TlsInspectionOptions { HandshakeTimeout = TimeSpan.FromSeconds(20), TotalTimeout = TimeSpan.FromMilliseconds(500) },
			TestContext.CancellationToken);

		Assert.AreEqual(TlsInspectionOutcome.TimedOut, result.Outcome);
		Assert.IsLessThan(TimeSpan.FromSeconds(10), Stopwatch.GetElapsedTime(started), "The handshake was waited for as long as its own time and not as long as the time of the whole inspection.");
	}

	[TestMethod]
	public async Task The_times_that_are_measured_are_the_connection_the_handshake_and_the_moment_it_was_done()
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(root, "app.test.local", dnsNames: ["app.test.local"]);

		await using TlsTestServer server = new(leaf);

		TimeSpan step = TimeSpan.FromMilliseconds(7);
		SteppedClock clock = new(DateTimeOffset.UtcNow, step);

		TlsInspection result = await new TlsInspector(ScriptedResolver.Answering(First), SocketTcpConnector.Instance, clock).InspectAsync(Local(server.Port), Trusting(root), TestContext.CancellationToken);

		Assert.AreEqual(TlsInspectionOutcome.Completed, result.Outcome);
		Assert.AreEqual(step, result.ConnectElapsed);
		Assert.AreEqual(step, result.Attempts[0].Elapsed);
		Assert.AreEqual(step, result.HandshakeElapsed);
		Assert.AreEqual(clock.GetUtcNow(), result.InspectedAt, "The moment of the inspection is the moment it was done, not the moment it began.");
	}

	[TestMethod]
	public async Task The_text_of_a_failure_is_made_safe_to_show()
	{
		ScriptedConnector connector = new((_, _) => ValueTask.FromResult<Stream>(ScriptedStream.Failing(new IOException("evil \u001B[2J text\u202E ends"))));

		TlsInspection result = await new TlsInspector(ScriptedResolver.Answering(First), connector, TimeProvider.System).InspectAsync(new NetworkTarget("x.example", 443), cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(TlsInspectionOutcome.HandshakeFailed, result.Outcome);
		Assert.IsNotNull(result.FailureDetail);
		Assert.Contains("evil", result.FailureDetail);
		Assert.IsFalse(result.FailureDetail.Any(static c => char.IsControl(c) || c is '\u202E'), result.FailureDetail);
	}

	[TestMethod]
	public async Task A_certificate_is_never_looked_up_in_a_revocation_list_and_nothing_is_asked_of_a_third_party()
	{
		await using LoopbackServer revocation = new(behavior: LoopbackBehavior.CloseAtOnce);
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(root, "app.test.local", dnsNames: ["app.test.local"], revocationListUrls: [$"http://127.0.0.1:{revocation.Port}/revoked.crl"]);

		await using TlsTestServer server = new(leaf);

		TlsInspection result = await InspectAsync(server, Trusting(root));

		Assert.AreEqual(TlsInspectionOutcome.Completed, result.Outcome);
		Assert.IsTrue(result.Accepted);
		Assert.AreEqual(0, revocation.Accepted, "The inspection asked the address of the revocation list about the certificate.");
	}

	[TestMethod]
	public async Task A_missing_intermediate_is_not_fetched_from_the_address_the_certificate_names_and_the_chain_is_reported_as_incomplete()
	{
		await using LoopbackServer issuerAddress = new(behavior: LoopbackBehavior.CloseAtOnce);
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 intermediate = TlsTestCertificates.CreateIntermediate(root, "FilenQ Test Intermediate");
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(
			intermediate,
			"app.test.local",
			dnsNames: ["app.test.local"],
			issuerUrls: [$"http://127.0.0.1:{issuerAddress.Port}/intermediate.cer"]);

		await using TlsTestServer server = new(leaf);

		await WarmUpAsync(server, leaf);

		int madeByTheServer = issuerAddress.Accepted;

		TlsInspection result = await InspectAsync(server, Trusting(root));

		Assert.AreEqual(TlsInspectionOutcome.Completed, result.Outcome);
		Assert.IsFalse(result.Accepted);
		Assert.AreEqual(TlsCertificateProblems.UnknownAuthority, result.Problems, TlsDiagnostics.ChainStatuses(leaf, [TlsTestCertificates.PublicPart(root)]));
		Assert.AreEqual(madeByTheServer, issuerAddress.Accepted, "The inspection fetched the issuer from the address that the certificate of the server named.");
	}

	[TestMethod]
	public async Task A_test_server_that_presented_an_intermediate_leaves_it_in_no_store_of_the_machine_or_the_user_when_it_ends()
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 intermediate = TlsTestCertificates.CreateIntermediate(root, "FilenQ Test Intermediate");
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(intermediate, "app.test.local", dnsNames: ["app.test.local"]);

		await using (TlsTestServer server = new(leaf, [intermediate]))
		{
			await WarmUpAsync(server, leaf);
		}

		Assert.IsFalse(TestCertificateStores.IsInAnyAuthorityStore(intermediate), "The intermediate that the test server presented is still in a certificate store after the server ended.");
	}

	[TestMethod]
	public async Task Only_as_many_addresses_as_were_asked_for_are_tried()
	{
		ScriptedConnector connector = ScriptedConnector.Failing(SocketError.ConnectionRefused);

		TlsInspection result = await new TlsInspector(ScriptedResolver.Answering(First, Second, Third), connector, TimeProvider.System).InspectAsync(
			new NetworkTarget("many.example", 443),
			new TlsInspectionOptions { MaxAddresses = 2 },
			TestContext.CancellationToken);

		Assert.AreEqual(TlsInspectionOutcome.ConnectFailed, result.Outcome);
		CollectionAssert.AreEqual(new[] { First, Second }, result.Attempts.Select(static attempt => attempt.Address).ToArray());
		Assert.AreEqual(2, connector.Endpoints.Count);
	}

	[TestMethod]
	public async Task When_the_time_for_the_whole_inspection_is_used_up_the_addresses_that_are_left_are_not_tried()
	{
		ScriptedConnector connector = ScriptedConnector.Hanging();

		TlsInspection result = await new TlsInspector(ScriptedResolver.Answering(First, Second, Third), connector, TimeProvider.System).InspectAsync(
			new NetworkTarget("many.example", 443),
			new TlsInspectionOptions { ConnectTimeout = TimeSpan.FromSeconds(20), TotalTimeout = TimeSpan.FromMilliseconds(300) },
			TestContext.CancellationToken);

		Assert.AreEqual(TlsInspectionOutcome.ConnectFailed, result.Outcome);
		CollectionAssert.AreEqual(
			new[] { TcpAttemptOutcome.TimedOut, TcpAttemptOutcome.NotTried, TcpAttemptOutcome.NotTried },
			result.Attempts.Select(static attempt => attempt.Outcome).ToArray());
		Assert.AreEqual(1, connector.Endpoints.Count, "An address was tried after the time was up.");
		Assert.IsNotNull(result.Attempts[1].Detail);
	}

	[TestMethod]
	public async Task A_connection_that_takes_longer_than_its_own_time_is_a_timeout_and_the_next_address_is_tried()
	{
		ScriptedConnector connector = ScriptedConnector.Hanging();
		long started = Stopwatch.GetTimestamp();

		TlsInspection result = await new TlsInspector(ScriptedResolver.Answering(First, Second), connector, TimeProvider.System).InspectAsync(
			new NetworkTarget("slow.example", 443),
			new TlsInspectionOptions { ConnectTimeout = TimeSpan.FromMilliseconds(200), TotalTimeout = TimeSpan.FromSeconds(20) },
			TestContext.CancellationToken);

		CollectionAssert.AreEqual(new[] { TcpAttemptOutcome.TimedOut, TcpAttemptOutcome.TimedOut }, result.Attempts.Select(static attempt => attempt.Outcome).ToArray());
		Assert.AreEqual(2, connector.Endpoints.Count);
		Assert.IsLessThan(TimeSpan.FromSeconds(10), Stopwatch.GetElapsedTime(started), "The connection was waited for as long as the time of the whole inspection and not as long as its own.");
	}

	[TestMethod]
	public async Task Canceling_while_a_connection_is_made_ends_the_inspection_with_an_exception_and_tries_no_other_address()
	{
		ScriptedConnector connector = ScriptedConnector.Hanging();
		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);

		Task<TlsInspection> inspection = new TlsInspector(ScriptedResolver.Answering(First, Second), connector, TimeProvider.System).InspectAsync(new NetworkTarget("cancel.example", 443), cancellationToken: cancel.Token);

		Assert.IsTrue(await TestWait.UntilAsync(() => connector.Endpoints.Count > 0, TimeSpan.FromSeconds(10), TestContext.CancellationToken));

		await cancel.CancelAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => inspection);

		Assert.AreEqual(1, connector.Endpoints.Count, "The second address was tried after the cancellation.");
	}

	[TestMethod]
	public async Task Canceling_while_the_only_connection_is_made_ends_the_inspection_with_an_exception()
	{
		ScriptedConnector connector = ScriptedConnector.Hanging();
		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);

		Task<TlsInspection> inspection = new TlsInspector(ScriptedResolver.Answering(First), connector, TimeProvider.System).InspectAsync(new NetworkTarget("cancel.example", 443), cancellationToken: cancel.Token);

		Assert.IsTrue(await TestWait.UntilAsync(() => connector.Endpoints.Count > 0, TimeSpan.FromSeconds(10), TestContext.CancellationToken));

		await cancel.CancelAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => inspection);
	}

	// ---- scripted: what is offered, what is asked and how the connection ends --------------------------------------------------------------------------------------

	[TestMethod]
	public void The_handshake_offers_and_asks_for_nothing_but_the_certificate()
	{
		RemoteCertificateValidationCallback callback = static (_, certificate, _, _) => certificate is not null;

		SslClientAuthenticationOptions options = TlsInspector.CreateAuthentication(
			"name.test",
			new TlsInspectionOptions { Protocols = TlsProtocolSelection.Tls12, ApplicationProtocols = ["h2", "http/1.1"] },
			callback);

		Assert.AreEqual("name.test", options.TargetHost);
		Assert.AreEqual(SslProtocols.Tls12, options.EnabledSslProtocols);
		Assert.AreEqual(X509RevocationMode.NoCheck, options.CertificateRevocationCheckMode, "A list of revoked certificates would be fetched from an address that the server chose.");
		Assert.IsNotNull(options.CertificateChainPolicy);
		Assert.AreEqual(X509RevocationMode.NoCheck, options.CertificateChainPolicy.RevocationMode);
		Assert.IsTrue(options.CertificateChainPolicy.DisableCertificateDownloads, "A missing intermediate would be fetched from an address that the server chose, before the callback is called.");
		CollectionAssert.AreEqual(new[] { "h2", "http/1.1" }, options.ApplicationProtocols!.Select(static protocol => System.Text.Encoding.ASCII.GetString(protocol.Protocol.Span)).ToArray());
		Assert.IsNull(options.ClientCertificates, "No certificate of this computer is offered to a server that was not trusted.");
		Assert.IsFalse(options.AllowTlsResume, "Every inspection is a full handshake: a kept session would show a certificate of an earlier one, and on Windows it makes the first handshake with another server of the same name fail when that server speaks only TLS 1.3.");
		Assert.IsNull(options.LocalCertificateSelectionCallback);
		Assert.AreSame(callback, options.RemoteCertificateValidationCallback);
		Assert.IsNull(TlsInspector.CreateAuthentication("name.test", new TlsInspectionOptions(), callback).ApplicationProtocols, "No protocol was asked for.");
	}

	[TestMethod]
	[DataRow(TlsProtocolSelection.Modern, SslProtocols.Tls12 | SslProtocols.Tls13)]
	[DataRow(TlsProtocolSelection.Tls12, SslProtocols.Tls12)]
	[DataRow(TlsProtocolSelection.Tls13, SslProtocols.Tls13)]
	public void The_versions_that_are_offered_are_the_ones_that_were_chosen_and_none_older_than_1_2(TlsProtocolSelection selection, SslProtocols expected)
	{
		Assert.AreEqual(expected, TlsInspector.OfferedProtocols(selection));
	}

	[TestMethod]
	[DataRow(SslProtocols.Tls12, TlsProtocolVersion.Tls12)]
	[DataRow(SslProtocols.Tls13, TlsProtocolVersion.Tls13)]
	[DataRow(SslProtocols.None, TlsProtocolVersion.Unknown)]
	[DataRow((SslProtocols)768, TlsProtocolVersion.Other)] // TLS 1.1, a version that FilenQ does not offer: the member of the enumeration is marked as obsolete.
	[DataRow(SslProtocols.Tls12 | SslProtocols.Tls13, TlsProtocolVersion.Other)]
	public void The_version_that_was_negotiated_is_reported_as_it_is_and_one_that_was_not_offered_is_not_hidden(SslProtocols negotiated, TlsProtocolVersion expected)
	{
		Assert.AreEqual(expected, TlsInspector.VersionOf(negotiated));
	}

	[TestMethod]
	public void The_protocol_that_a_server_names_through_alpn_is_made_safe_to_show()
	{
		Assert.IsNull(TlsInspector.DescribeApplicationProtocol([]));
		Assert.AreEqual("h2", TlsInspector.DescribeApplicationProtocol("h2"u8));
		Assert.AreEqual("x", TlsInspector.DescribeApplicationProtocol("x"u8));
		Assert.AreEqual("h\u00E9", TlsInspector.DescribeApplicationProtocol("h\u00E9"u8), "The name is read as UTF-8, as the greeting of a server is.");
		Assert.AreEqual("a?b?c", TlsInspector.DescribeApplicationProtocol("a\u001Bb\nc"u8));

		string cut = TlsInspector.DescribeApplicationProtocol(Enumerable.Repeat((byte)'x', 200).ToArray())!;

		Assert.AreEqual(TlsInspector.MaxApplicationProtocolLength, cut.Length);
		Assert.IsTrue(cut.EndsWith('\u2026'));
	}

	[TestMethod]
	public async Task A_server_that_does_not_take_the_closing_message_is_no_failure_and_is_not_waited_for_long()
	{
		foreach (Exception failure in new Exception[] { new IOException("The connection was lost."), new SocketException((int)SocketError.ConnectionReset), new ObjectDisposedException("stream"), new InvalidOperationException("Not open.") })
			await TlsInspector.CloseAsync(() => Task.FromException(failure), TimeSpan.FromSeconds(30), CancellationToken.None);

		long started = Stopwatch.GetTimestamp();

		await TlsInspector.CloseAsync(() => new TaskCompletionSource().Task, TimeSpan.FromMilliseconds(100), CancellationToken.None);

		Assert.IsLessThan(TimeSpan.FromSeconds(20), Stopwatch.GetElapsedTime(started), "The wait for the closing message did not end at its own time.");
	}

	[TestMethod]
	public async Task A_cancellation_is_not_lost_when_the_closing_message_fails_with_it_or_while_it_is_waited_for()
	{
		using CancellationTokenSource failing = new();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => TlsInspector.CloseAsync(
			async () =>
			{
				await failing.CancelAsync();

				throw new IOException("The connection was lost.");
			},
			TimeSpan.FromSeconds(30),
			failing.Token));

		using CancellationTokenSource waiting = new();
		Task closing = TlsInspector.CloseAsync(() => new TaskCompletionSource().Task, TimeSpan.FromSeconds(30), waiting.Token);

		await waiting.CancelAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => closing);
	}

	[TestMethod]
	public async Task The_connection_is_ended_with_the_message_that_closes_tls_and_no_record_of_application_data_is_sent()
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(root, "app.test.local", dnsNames: ["app.test.local"]);

		await using TlsTestServer server = new(leaf);

		TlsInspection result = await InspectAsync(server, Trusting(root) with { Protocols = TlsProtocolSelection.Tls12 });

		Assert.AreEqual(TlsInspectionOutcome.Completed, result.Outcome);
		Assert.IsTrue(await server.WaitForEndedAsync(1, TimeSpan.FromSeconds(10), TestContext.CancellationToken), "The connection was not ended.");

		IReadOnlyList<byte> records = server.RecordTypes;

		Assert.AreEqual((byte)0x16, records[0], "The first record is not the hello.");
		Assert.AreEqual((byte)0x15, records[^1], "The last thing that was sent is not the message that closes TLS (an alert).");
		Assert.DoesNotContain((byte)0x17, records, "A record of application data was sent.");
	}

	[TestMethod]
	public async Task The_validity_of_a_certificate_is_judged_at_the_time_of_the_clock_that_the_inspector_has()
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(root, "app.test.local", dnsNames: ["app.test.local"]);

		await using TlsTestServer server = new(leaf);

		TlsInspection result = await new TlsInspector(ScriptedResolver.Answering(First), SocketTcpConnector.Instance, new SteppedClock(DateTimeOffset.UtcNow.AddDays(200))).InspectAsync(
			Local(server.Port),
			Trusting(root),
			TestContext.CancellationToken);

		Assert.AreEqual(TlsInspectionOutcome.Completed, result.Outcome);
		Assert.IsFalse(result.Accepted);
		Assert.AreEqual(TlsCertificateProblems.OutsideValidity, result.Problems);
	}

	[TestMethod]
	public async Task A_chain_that_is_longer_than_the_limit_is_described_up_to_the_limit()
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		List<X509Certificate2> authorities = [];
		X509Certificate2 issuer = root;

		try
		{
			for (int i = 0; i < 20; i++)
			{
				issuer = TlsTestCertificates.CreateIntermediate(issuer, $"FilenQ Test Intermediate {i}");
				authorities.Add(issuer);
			}

			using X509Certificate2 leaf = TlsTestCertificates.CreateServer(issuer, "app.test.local", dnsNames: ["app.test.local"]);

			await using TlsTestServer server = new(leaf, chain: [.. authorities.AsEnumerable().Reverse()]);

			TlsInspection result = await InspectAsync(server, Trusting(root));

			// The inspector describes the chain that the platform built, up to its own limit. Windows builds no chain of more than 13 certificates (twenty were offered and 13 were built
			// on a Windows runner, 2026-11-30), so there the limit of the platform is reached before that of the inspector.
			int expected = OperatingSystem.IsWindows() ? Math.Min(13, TlsInspector.MaxChainLength) : TlsInspector.MaxChainLength;

			Assert.AreEqual(TlsInspectionOutcome.Completed, result.Outcome);
			Assert.AreEqual(expected, result.Chain.Count);
			Assert.AreEqual(Fingerprint(leaf), result.Chain[0].FingerprintSha256);
			Assert.AreEqual(Fingerprint(authorities[^1]), result.Chain[1].FingerprintSha256);
		}
		finally
		{
			foreach (X509Certificate2 authority in authorities)
				authority.Dispose();
		}
	}

	[TestMethod]
	public void A_certificate_that_cannot_be_read_is_not_accepted_and_the_handshake_is_still_completed()
	{
		foreach (Exception failure in new Exception[] { new CryptographicException("garbage"), new AsnContentException("garbage") })
		{
			TlsInspector.HandshakeRecord record = new();

			bool completes = TlsInspector.Capture(record, (_, _) => throw failure, certificate: null, chain: null);

			Assert.IsTrue(completes, failure.GetType().Name);
			Assert.IsFalse(record.Verdict.Accepted, failure.GetType().Name);
			Assert.AreEqual(TlsCertificateProblems.Untrustworthy, record.Verdict.Problems, failure.GetType().Name);
		}
	}

	[TestMethod]
	public void A_defect_of_the_program_is_not_hidden_as_the_verdict_on_a_certificate()
		=> _ = Assert.Throws<InvalidOperationException>(() => TlsInspector.Capture(new TlsInspector.HandshakeRecord(), static (_, _) => throw new InvalidOperationException("A defect."), certificate: null, chain: null));

	[TestMethod]
	public void Describing_a_certificate_does_not_dispose_what_the_tls_stack_owns()
	{
		using X509Certificate2 certificate = TlsTestCertificates.CreateSelfSignedServer("owned", ["app.test.local"]);

		List<TlsCertificateInfo> described = TlsInspector.Describe(certificate, chain: null);

		Assert.HasCount(1, described);
		Assert.IsNotEmpty(certificate.RawData, "The certificate was disposed although the caller owns it.");
	}

	[TestMethod]
	public async Task A_port_that_nothing_listens_on_is_a_failed_connection()
	{
		TlsInspection result = await new TlsInspector().InspectAsync(Local(LoopbackServer.ClosedPort()), null, TestContext.CancellationToken);

		Assert.AreEqual(TlsInspectionOutcome.ConnectFailed, result.Outcome);
		Assert.AreEqual(1, result.Attempts.Count);
		Assert.AreEqual(TcpAttemptOutcome.Refused, result.Attempts[0].Outcome);
		Assert.IsNull(result.Address);
		Assert.IsEmpty(result.Chain);
		Assert.IsFalse(result.Accepted);
	}

	[TestMethod]
	public async Task A_name_that_cannot_be_resolved_is_a_failed_resolution_and_nothing_is_connected()
	{
		ScriptedResolver resolver = ScriptedResolver.Failing(NameResolution.NotFound);
		ScriptedConnector connector = ScriptedConnector.Failing(SocketError.HostUnreachable);

		TlsInspection result = await new TlsInspector(resolver, connector, TimeProvider.System).InspectAsync(new NetworkTarget("missing.example", 443), null, TestContext.CancellationToken);

		Assert.AreEqual(TlsInspectionOutcome.ResolveFailed, result.Outcome);
		Assert.AreEqual(NameResolution.NotFound, result.Resolution);
		Assert.AreEqual("missing.example", result.ServerName);
		Assert.IsEmpty(connector.Endpoints);
		Assert.IsEmpty(result.Attempts);
	}

	[TestMethod]
	public async Task The_next_address_is_tried_when_the_first_does_not_answer()
	{
		using X509Certificate2 own = TlsTestCertificates.CreateSelfSignedServer("self.test.local", ["self.test.local"]);

		await using TlsTestServer server = new(own);

		ScriptedResolver resolver = ScriptedResolver.Answering(First, Second);
		ScriptedConnector connector = new(async (endpoint, token) =>
		{
			if (endpoint.Address.Equals(First))
				throw new SocketException((int)SocketError.ConnectionRefused);

			Socket socket = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);

			try
			{
				await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback, server.Port), token);
			}
			catch
			{
				socket.Dispose();

				throw;
			}

			return new NetworkStream(socket, ownsSocket: true);
		});

		TlsInspection result = await new TlsInspector(resolver, connector, TimeProvider.System).InspectAsync(new NetworkTarget("self.test.local", 443), null, TestContext.CancellationToken);

		Assert.AreEqual(TlsInspectionOutcome.Completed, result.Outcome, result.FailureDetail);
		Assert.AreEqual(NameResolution.Resolved, result.Resolution);
		Assert.AreEqual(2, result.Attempts.Count);
		Assert.AreEqual(TcpAttemptOutcome.Refused, result.Attempts[0].Outcome);
		Assert.AreEqual(TcpAttemptOutcome.Connected, result.Attempts[1].Outcome);
		Assert.AreEqual(Second, result.Address);
		Assert.AreEqual("self.test.local", result.ServerName);
	}

	[TestMethod]
	public async Task Canceling_stops_the_inspection_and_closes_the_connection()
	{
		await using LoopbackServer server = new();

		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);

		Task<TlsInspection> inspection = new TlsInspector().InspectAsync(Local(server.Port), null, cancel.Token);

		Assert.IsTrue(await TestWait.UntilAsync(() => server.Received > 0, TimeSpan.FromSeconds(15), TestContext.CancellationToken), "The handshake did not start.");

		await cancel.CancelAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await inspection);
		Assert.IsTrue(await server.WaitForClosedAsync(1, TimeSpan.FromSeconds(10), TestContext.CancellationToken), "The connection was not closed.");
	}

	[TestMethod]
	public async Task A_token_that_is_canceled_before_the_start_connects_to_nothing()
	{
		ScriptedResolver resolver = ScriptedResolver.Answering(First);
		ScriptedConnector connector = ScriptedConnector.Failing(SocketError.HostUnreachable);

		using CancellationTokenSource cancel = new();
		await cancel.CancelAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await new TlsInspector(resolver, connector, TimeProvider.System).InspectAsync(new NetworkTarget("self.test.local", 443), null, cancel.Token));

		Assert.IsEmpty(connector.Endpoints);
	}

	// ---- options ------------------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task Options_outside_what_is_allowed_are_refused_before_anything_is_done()
	{
		(string Description, TlsInspectionOptions Options)[] refused =
		[
			("zero resolve timeout", new TlsInspectionOptions { ResolveTimeout = TimeSpan.Zero }),
			("negative connect timeout", new TlsInspectionOptions { ConnectTimeout = TimeSpan.FromSeconds(-1) }),
			("zero handshake timeout", new TlsInspectionOptions { HandshakeTimeout = TimeSpan.Zero }),
			("infinite total timeout", new TlsInspectionOptions { TotalTimeout = Timeout.InfiniteTimeSpan }),
			("six minute timeout", new TlsInspectionOptions { TotalTimeout = TimeSpan.FromMinutes(6) }),
			("resolve timeout a tick over the largest", new TlsInspectionOptions { ResolveTimeout = TcpCheckOptions.MaxTimeout + TimeSpan.FromTicks(1) }),
			("connect timeout a tick over the largest", new TlsInspectionOptions { ConnectTimeout = TcpCheckOptions.MaxTimeout + TimeSpan.FromTicks(1) }),
			("handshake timeout a tick over the largest", new TlsInspectionOptions { HandshakeTimeout = TcpCheckOptions.MaxTimeout + TimeSpan.FromTicks(1) }),
			("total timeout a tick over the largest", new TlsInspectionOptions { TotalTimeout = TcpCheckOptions.MaxTimeout + TimeSpan.FromTicks(1) }),
			("no addresses", new TlsInspectionOptions { MaxAddresses = 0 }),
			("too many addresses", new TlsInspectionOptions { MaxAddresses = TcpCheckOptions.MaxAddressesLimit + 1 }),
			("undefined protocols", new TlsInspectionOptions { Protocols = (TlsProtocolSelection)99 }),
			("no list of protocols", new TlsInspectionOptions { ApplicationProtocols = null! }),
			("empty protocol", new TlsInspectionOptions { ApplicationProtocols = [""] }),
			("protocol with a control character", new TlsInspectionOptions { ApplicationProtocols = ["h\u001F"] }),
			("protocol with the delete character", new TlsInspectionOptions { ApplicationProtocols = ["h\u007F"] }),
			("protocol with a space inside control characters", new TlsInspectionOptions { ApplicationProtocols = ["h2\r\n"] }),
			("non-ASCII protocol", new TlsInspectionOptions { ApplicationProtocols = ["h\u00e9"] }),
			("protocol too long", new TlsInspectionOptions { ApplicationProtocols = [new string('a', 256)] }),
			("too many protocols", new TlsInspectionOptions { ApplicationProtocols = [.. Enumerable.Range(0, TlsInspectionOptions.MaxApplicationProtocols + 1).Select(static i => $"p{i}")] }),
			("pin without the prefix", new TlsInspectionOptions { PinnedFingerprints = [new string('A', 43)] }),
			("pin with padding", new TlsInspectionOptions { PinnedFingerprints = ["SHA256:" + new string('A', 42) + "="] }),
			("server name with a port", new TlsInspectionOptions { ServerName = "host.example:443" }),
			("server name with a space", new TlsInspectionOptions { ServerName = "host example" }),
			("empty server name", new TlsInspectionOptions { ServerName = "" }),
		];

		foreach ((string description, TlsInspectionOptions options) in refused)
		{
			ScriptedResolver resolver = ScriptedResolver.Answering(First);

			_ = await Assert.ThrowsAsync<ArgumentException>(async () => await new TlsInspector(resolver, ScriptedConnector.Failing(SocketError.HostUnreachable), TimeProvider.System).InspectAsync(new NetworkTarget("self.test.local", 443), options, TestContext.CancellationToken), description);

			Assert.AreEqual(0, resolver.Calls, $"{description}: the name was resolved although the options were refused.");
		}
	}

	[TestMethod]
	public async Task The_largest_options_that_are_allowed_are_accepted()
	{
		TlsInspectionOptions options = new()
		{
			ResolveTimeout = TcpCheckOptions.MaxTimeout,
			ConnectTimeout = TcpCheckOptions.MaxTimeout,
			HandshakeTimeout = TcpCheckOptions.MaxTimeout,
			TotalTimeout = TcpCheckOptions.MaxTimeout,
			MaxAddresses = TcpCheckOptions.MaxAddressesLimit,
			ApplicationProtocols = [.. Enumerable.Range(0, TlsInspectionOptions.MaxApplicationProtocols - 2).Select(static i => $"p{i}"), new string('a', 255), " ~"],
		};

		TlsInspection result = await new TlsInspector(ScriptedResolver.Answering(First), ScriptedConnector.Failing(SocketError.HostUnreachable), TimeProvider.System).InspectAsync(
			new NetworkTarget("self.test.local", 443),
			options,
			TestContext.CancellationToken);

		Assert.AreEqual(TlsInspectionOutcome.ConnectFailed, result.Outcome);
	}

	[TestMethod]
	public async Task A_missing_target_is_an_error()
	{
		_ = await Assert.ThrowsAsync<ArgumentNullException>(async () => await new TlsInspector().InspectAsync(null!, null, TestContext.CancellationToken));
	}
}
