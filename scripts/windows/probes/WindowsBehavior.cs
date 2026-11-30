// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.
//
// A probe, not a test: it prints how the operating system it runs on behaves in the places where the FilenQ tests disagreed between Linux and
// Windows (the first run of the Windows job of filenq-ci.yml, 2026-11-30). It decides nothing and touches only a temporary folder and loopback.
// Run by .github/workflows/windows-probe.yml in a temporary folder, so that the build settings of the repository do not apply:  dotnet run WindowsBehavior.cs

#:property AllowUnsafeBlocks=true

using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Win32.SafeHandles;

Console.WriteLine($"OS: {Environment.OSVersion}  runtime: {Environment.Version}  64-bit process: {Environment.Is64BitProcess}");

string[] wanted = args.Length == 0 ? ["replace", "chain", "chain2", "tls13", "reset", "unixsocket", "resume", "aia", "store"] : args;

foreach (string section in wanted)
{
	Console.WriteLine();
	Console.WriteLine($"##### {section}");

	try
	{
		switch (section)
		{
			case "replace":
				Probes.Replace();
				break;
			case "chain":
				Probes.Chains();
				break;
			case "chain2":
				Probes.TestShapedChains();
				break;
			case "unixsocket":
				await Probes.UnixSocketAsync();
				break;
			case "tls13":
				await Probes.Tls13Async();
				break;
			case "reset":
				await Probes.ResetAsync();
				break;
			case "resume":
				await Probes.ResumeAsync();
				break;
			case "aia":
				await Probes.AiaAsync();
				break;
			case "store":
				await Probes.StoreAsync();
				break;
			default:
				Console.WriteLine("unknown section");
				break;
		}
	}
	catch (Exception ex)
	{
		Console.WriteLine($"SECTION FAILED: {Probes.Describe(ex)}");
	}
}

internal static class Probes
{
	public static string Describe(Exception ex)
	{
		StringBuilder text = new();

		for (Exception? current = ex; current is not null; current = current.InnerException)
		{
			if (text.Length > 0)
				text.Append(" <- ");

			text.Append(CultureInvariant($"{current.GetType().FullName} 0x{current.HResult:X8} \"{current.Message}\""));
		}

		return text.ToString();
	}

	private static string CultureInvariant(FormattableString text)
		=> FormattableString.Invariant(text);

	// ---- replace: what a rename over a file does while readers have it open ----

	public static void Replace()
	{
		string directory = Path.Combine(Path.GetTempPath(), "filenq-probe-" + Guid.NewGuid().ToString("N"));

		Directory.CreateDirectory(directory);

		try
		{
			foreach (string mode in OperatingSystem.IsWindows()
				? new[] { "File.Move(overwrite: true)", "File.Replace(ignoreMetadataErrors: true)", "SetFileInformationByHandle(FileRenameInfoEx, POSIX)" }
				: new[] { "File.Move(overwrite: true)", "File.Replace(ignoreMetadataErrors: true)" })
			{
				foreach (int readerCount in new[] { 0, 3 })
				{
					Console.WriteLine(Replace(directory, mode, readerCount));
				}
			}
		}
		finally
		{
			Directory.Delete(directory, recursive: true);
		}
	}

	private static string Replace(string directory, string mode, int readerCount)
	{
		string target = Path.Combine(directory, "target.json");
		string temporary = Path.Combine(directory, "target.json.tmp");

		File.WriteAllText(target, new string('x', 60_000));

		using CancellationTokenSource stop = new();
		int reads = 0;
		ConcurrentDictionary<string, int> readerErrors = new();

		Task[] readers = [.. Enumerable.Range(0, readerCount).Select(_ => Task.Run(
			() =>
			{
				byte[] buffer = new byte[100_000];

				while (!stop.IsCancellationRequested)
				{
					try
					{
						using FileStream stream = new(target, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.SequentialScan);

						_ = stream.Read(buffer, 0, buffer.Length);
						_ = Interlocked.Increment(ref reads);
					}
					catch (Exception ex)
					{
						_ = readerErrors.AddOrUpdate($"{ex.GetType().Name} 0x{ex.HResult:X8}", 1, static (_, count) => count + 1);
					}
				}
			}))];

		int replaced = 0;
		Dictionary<string, int> writerErrors = [];

		for (int i = 0; i < 100; i++)
		{
			File.WriteAllText(temporary, new string('y', 60_000 + i));

			try
			{
				if (mode.StartsWith("File.Move", StringComparison.Ordinal))
				{
					File.Move(temporary, target, overwrite: true);
				}
				else if (mode.StartsWith("File.Replace", StringComparison.Ordinal))
				{
					File.Replace(temporary, target, destinationBackupFileName: null, ignoreMetadataErrors: true);
				}
				else if (OperatingSystem.IsWindows())
				{
					int error = PosixRename.Rename(temporary, target);

					if (error != 0)
						throw new IOException($"POSIX rename failed with Win32 error {error}", error | unchecked((int)0x80070000));
				}

				replaced++;
			}
			catch (Exception ex)
			{
				string key = $"{ex.GetType().Name} 0x{ex.HResult:X8}";

				writerErrors[key] = writerErrors.GetValueOrDefault(key) + 1;
			}
		}

		stop.Cancel();
		Task.WaitAll(readers);

		string errors = writerErrors.Count == 0 ? "none" : string.Join(", ", writerErrors.Select(static pair => $"{pair.Key} x{pair.Value}"));
		string readErrors = readerErrors.IsEmpty ? "none" : string.Join(", ", readerErrors.Select(static pair => $"{pair.Key} x{pair.Value}"));

		return $"{mode,-42} readers={readerCount}: replaced {replaced}/100 (failures: {errors}); reads={reads} (reader failures: {readErrors})";
	}

	// ---- chain: how the platform judges a chain whose intermediate is missing, and how long a chain it builds ----

	public static void Chains()
	{
		DateTimeOffset now = DateTimeOffset.UtcNow;

		using X509Certificate2 root = CreateAuthority("Probe Root", null, now);
		using X509Certificate2 intermediate = CreateAuthority("Probe Intermediate", root, now);
		using X509Certificate2 leaf = CreateLeaf("Probe Leaf", intermediate, now);

		foreach (bool withPolicy in new[] { true, false })
		{
			foreach (bool presented in new[] { false, true })
			{
				using X509Chain chain = new();
				X509ChainPolicy policy = chain.ChainPolicy;

				policy.TrustMode = X509ChainTrustMode.CustomRootTrust;
				policy.CustomTrustStore.Add(X509CertificateLoader.LoadCertificate(root.RawData));
				policy.RevocationMode = X509RevocationMode.NoCheck;
				policy.DisableCertificateDownloads = true;
				policy.VerificationFlags = X509VerificationFlags.NoFlag;

				if (withPolicy)
					policy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1", "Server Authentication"));

				if (presented)
					policy.ExtraStore.Add(X509CertificateLoader.LoadCertificate(intermediate.RawData));

				bool built = chain.Build(leaf);
				string statuses = string.Join(", ", chain.ChainStatus.Select(static status => status.Status.ToString()));

				Console.WriteLine($"server-auth policy={withPolicy,-5} intermediate presented={presented,-5}: Build={built,-5} elements={chain.ChainElements.Count} statuses=[{statuses}]");
			}
		}

		// A long chain: the inspector describes up to 16 elements, and the test wants 16 of 20.
		List<X509Certificate2> authorities = [root];
		X509Certificate2 parent = root;

		for (int level = 1; level <= 18; level++)
		{
			parent = CreateAuthority($"Probe CA {level}", parent, now);
			authorities.Add(parent);
		}

		using X509Certificate2 deepLeaf = CreateLeaf("Probe Deep Leaf", parent, now);
		using X509Chain longChain = new();

		longChain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
		longChain.ChainPolicy.CustomTrustStore.Add(X509CertificateLoader.LoadCertificate(root.RawData));
		longChain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
		longChain.ChainPolicy.DisableCertificateDownloads = true;

		foreach (X509Certificate2 authority in authorities.Skip(1))
			longChain.ChainPolicy.ExtraStore.Add(X509CertificateLoader.LoadCertificate(authority.RawData));

		bool deepBuilt = longChain.Build(deepLeaf);

		Console.WriteLine($"chain of 20 certificates: Build={deepBuilt} elements={longChain.ChainElements.Count} statuses=[{string.Join(", ", longChain.ChainStatus.Select(static status => status.Status.ToString()))}]");

		foreach (X509Certificate2 authority in authorities.Skip(1))
			authority.Dispose();
	}

	// ---- chain2: the same, with certificates made the way the tests of the validator make them (ECDSA, no key identifiers unless asked, a leaf imported again from a PFX) ----

	public static void TestShapedChains()
	{
		DateTimeOffset now = DateTimeOffset.UtcNow;

		foreach (bool keyIdentifiers in new[] { false, true })
		{
			using X509Certificate2 root = EcAuthority("Shaped Root", null, now, keyIdentifiers);
			using X509Certificate2 intermediate = EcAuthority("Shaped Intermediate", root, now, keyIdentifiers);
			using X509Certificate2 signedLeaf = EcLeaf(intermediate, now);
			using X509Certificate2 leaf = X509CertificateLoader.LoadPkcs12(signedLeaf.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.Exportable);

			foreach (bool presented in new[] { false, true })
			{
				foreach (bool downloads in new[] { true, false })
				{
					using X509Chain chain = new();
					X509ChainPolicy policy = chain.ChainPolicy;

					policy.RevocationMode = X509RevocationMode.NoCheck;
					policy.DisableCertificateDownloads = downloads;
					policy.VerificationFlags = X509VerificationFlags.NoFlag;
					policy.VerificationTime = DateTime.UtcNow;
					policy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1", "Server Authentication"));
					policy.TrustMode = X509ChainTrustMode.CustomRootTrust;
					policy.CustomTrustStore.Add(X509CertificateLoader.LoadCertificate(root.RawData));

					if (presented)
						policy.ExtraStore.Add(X509CertificateLoader.LoadCertificate(intermediate.RawData));

					bool built = chain.Build(leaf);
					string statuses = string.Join("; ", chain.ChainStatus.Select(static status => $"{status.Status}: {status.StatusInformation.Trim()}"));

					Console.WriteLine($"key identifiers={keyIdentifiers,-5} intermediate presented={presented,-5} downloads disabled={downloads,-5}: Build={built,-5} elements={chain.ChainElements.Count} [{statuses}]");
				}
			}
		}
	}

	private static X509Certificate2 EcAuthority(string name, X509Certificate2? issuer, DateTimeOffset now, bool keyIdentifier)
	{
		using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
		CertificateRequest request = new($"CN={name}", key, HashAlgorithmName.SHA256);

		request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
		request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));

		if (keyIdentifier)
			request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));

		if (issuer is null)
			return request.CreateSelfSigned(now.AddDays(-30), now.AddDays(300));

		using X509Certificate2 signed = request.Create(issuer, now.AddDays(-10), now.AddDays(200), RandomNumberGenerator.GetBytes(8).Select(static b => (byte)(b & 0x7F)).Prepend((byte)1).ToArray());

		return signed.CopyWithPrivateKey(key);
	}

	private static X509Certificate2 EcLeaf(X509Certificate2 issuer, DateTimeOffset now, string? issuerUrl = null)
	{
		using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
		CertificateRequest request = new("CN=ignored", key, HashAlgorithmName.SHA256);

		request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
		request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
		request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));

		SubjectAlternativeNameBuilder names = new();

		names.AddDnsName("host.test.local");
		request.CertificateExtensions.Add(names.Build());

		if (issuerUrl is not null)
			request.CertificateExtensions.Add(new X509AuthorityInformationAccessExtension(ocspUris: null, caIssuersUris: [issuerUrl], critical: false));

		using X509Certificate2 signed = request.Create(issuer, now.AddDays(-1), now.AddDays(90), RandomNumberGenerator.GetBytes(8).Select(static b => (byte)(b & 0x7F)).Prepend((byte)1).ToArray());

		return signed.CopyWithPrivateKey(key);
	}

	private static X509Certificate2 CreateAuthority(string name, X509Certificate2? issuer, DateTimeOffset now)
	{
		using RSA key = RSA.Create(2048);
		CertificateRequest request = new($"CN={name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

		request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
		request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
		request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));

		if (issuer is null)
			return request.CreateSelfSigned(now.AddHours(-1), now.AddDays(30));

		using X509Certificate2 signed = request.Create(issuer, now.AddMinutes(-30), now.AddDays(29), RandomNumberGenerator.GetBytes(8).Select(static b => (byte)(b & 0x7F)).Prepend((byte)1).ToArray());

		return signed.CopyWithPrivateKey(key);
	}

	private static X509Certificate2 CreateLeaf(string name, X509Certificate2 issuer, DateTimeOffset now)
	{
		using RSA key = RSA.Create(2048);
		CertificateRequest request = new($"CN={name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

		request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
		request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
		request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));

		SubjectAlternativeNameBuilder names = new();

		names.AddDnsName("localhost");
		request.CertificateExtensions.Add(names.Build());

		using X509Certificate2 signed = request.Create(issuer, now.AddMinutes(-20), now.AddDays(28), RandomNumberGenerator.GetBytes(8).Select(static b => (byte)(b & 0x7F)).Prepend((byte)1).ToArray());

		return signed.CopyWithPrivateKey(key);
	}

	// ---- tls13: whether a TLS 1.3 server with a certificate made the way the tests make it is reached ----

	public static async Task Tls13Async()
	{
		DateTimeOffset now = DateTimeOffset.UtcNow;

		using X509Certificate2 root = CreateAuthority("Probe Root", null, now);

		foreach (string kind in new[] { "RSA, as the tests make it (private key kept in memory)", "RSA, exported and loaded again as a PFX", "ECDSA nistP256, exported and loaded again as a PFX" })
		{
			using X509Certificate2 made = kind.StartsWith("ECDSA", StringComparison.Ordinal) ? CreateEcdsaLeaf(root, now) : CreateLeaf("localhost", root, now);
			using X509Certificate2 server = kind.Contains("PFX", StringComparison.Ordinal)
				? X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx, "probe"), "probe", X509KeyStorageFlags.Exportable)
				: made;

			foreach (SslProtocols protocol in new[] { SslProtocols.Tls13, SslProtocols.Tls12 })
			{
				Console.WriteLine($"{kind,-60} {protocol}: {await HandshakeAsync(server, protocol, shapedLikeTheInspector: false, useContext: false)}");
			}
		}

		// The way the tests of the inspector do it: a certificate that nobody signed but itself, a server with a certificate context (offline), and a client with the options of the inspector.
		using X509Certificate2 selfSignedMade = CreateEcdsaSelfSigned(now);
		using X509Certificate2 selfSigned = X509CertificateLoader.LoadPkcs12(selfSignedMade.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.Exportable);

		foreach (bool shaped in new[] { false, true })
		{
			foreach (bool context in new[] { false, true })
			{
				Console.WriteLine($"self-signed ECDSA, inspector options={shaped,-5} certificate context={context,-5} Tls13: {await HandshakeAsync(selfSigned, SslProtocols.Tls13, shaped, context)}");
			}
		}

		// What the inspector offers by default is both versions, to a server that speaks only 1.3.
		foreach (string target in new[] { "self.test.local", "127.0.0.1" })
		{
			Console.WriteLine($"self-signed ECDSA, client offers 1.2 and 1.3, server 1.3 only, target host {target,-15}: {await HandshakeAsync(selfSigned, SslProtocols.Tls13, shapedLikeTheInspector: true, useContext: true, clientProtocols: SslProtocols.Tls12 | SslProtocols.Tls13, targetHost: target)}");
		}

		using X509Certificate2 selfSignedRsaMade = CreateRsaSelfSigned(now);
		using X509Certificate2 selfSignedRsa = X509CertificateLoader.LoadPkcs12(selfSignedRsaMade.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.Exportable);

		Console.WriteLine($"self-signed RSA, inspector options=True  certificate context=True  Tls13: {await HandshakeAsync(selfSignedRsa, SslProtocols.Tls13, shapedLikeTheInspector: true, useContext: true)}");
	}

	private static X509Certificate2 CreateEcdsaSelfSigned(DateTimeOffset now)
	{
		using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

		return SelfSignedServerRequest(new CertificateRequest("CN=self.test.local", key, HashAlgorithmName.SHA256)).CreateSelfSigned(now.AddDays(-1), now.AddDays(90));
	}

	private static X509Certificate2 CreateRsaSelfSigned(DateTimeOffset now)
	{
		using RSA key = RSA.Create(2048);

		return SelfSignedServerRequest(new CertificateRequest("CN=self.test.local", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)).CreateSelfSigned(now.AddDays(-1), now.AddDays(90));
	}

	private static CertificateRequest SelfSignedServerRequest(CertificateRequest request)
	{
		request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
		request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
		request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));

		SubjectAlternativeNameBuilder names = new();

		names.AddDnsName("self.test.local");
		request.CertificateExtensions.Add(names.Build());

		return request;
	}

	private static X509Certificate2 CreateEcdsaLeaf(X509Certificate2 issuer, DateTimeOffset now)
	{
		using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
		CertificateRequest request = new("CN=localhost", key, HashAlgorithmName.SHA256);

		request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
		request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
		request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));

		SubjectAlternativeNameBuilder names = new();

		names.AddDnsName("localhost");
		request.CertificateExtensions.Add(names.Build());

		// The issuer is an RSA authority and the key of this certificate is not: the signature is made by the issuer's key through a generator.
		using RSA issuerKey = issuer.GetRSAPrivateKey()!;
		X509SignatureGenerator generator = X509SignatureGenerator.CreateForRSA(issuerKey, RSASignaturePadding.Pkcs1);

		using X509Certificate2 signed = request.Create(issuer.SubjectName, generator, now.AddMinutes(-20), now.AddDays(28), RandomNumberGenerator.GetBytes(8).Select(static b => (byte)(b & 0x7F)).Prepend((byte)1).ToArray());

		return signed.CopyWithPrivateKey(key);
	}

	private static async Task<string> HandshakeAsync(X509Certificate2 serverCertificate, SslProtocols protocol, bool shapedLikeTheInspector, bool useContext, SslProtocols? clientProtocols = null, string? targetHost = null, bool allowTlsResume = true)
	{
		using TcpListener listener = new(IPAddress.Loopback, 0);

		listener.Start();

		Task<string> serving = Task.Run(async () =>
		{
			try
			{
				using TcpClient accepted = await listener.AcceptTcpClientAsync();
				using SslStream ssl = new(accepted.GetStream(), false);
				SslServerAuthenticationOptions options = new() { EnabledSslProtocols = protocol, ClientCertificateRequired = false };

				if (useContext)
					options.ServerCertificateContext = SslStreamCertificateContext.Create(serverCertificate, null, offline: true);
				else
					options.ServerCertificate = serverCertificate;

				await ssl.AuthenticateAsServerAsync(options);

				return "server ok";
			}
			catch (Exception ex)
			{
				return "server failed: " + Describe(ex);
			}
		});

		string client;

		try
		{
			using TcpClient connection = new();

			await connection.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);

			using SslStream ssl = new(connection.GetStream(), false);

			using CancellationTokenSource limit = new(TimeSpan.FromSeconds(15));

			SslClientAuthenticationOptions options = new() { TargetHost = "localhost", EnabledSslProtocols = clientProtocols ?? protocol, RemoteCertificateValidationCallback = static (_, _, _, _) => true, AllowTlsResume = allowTlsResume };

			if (shapedLikeTheInspector)
			{
				options.TargetHost = targetHost ?? "self.test.local";
				options.CertificateRevocationCheckMode = X509RevocationMode.NoCheck;
				options.CertificateChainPolicy = new X509ChainPolicy { RevocationMode = X509RevocationMode.NoCheck, DisableCertificateDownloads = true };
			}

			await ssl.AuthenticateAsClientAsync(options, limit.Token);

			client = $"client ok ({ssl.SslProtocol}, {ssl.NegotiatedCipherSuite})";
		}
		catch (Exception ex)
		{
			client = "client failed: " + Describe(ex);
		}

		string server = await Task.WhenAny(serving, Task.Delay(TimeSpan.FromSeconds(10))) == serving ? await serving : "server did not finish";

		return $"{client}; {server}";
	}

	// ---- resume: whether a TLS session that the client keeps stands in the way of a later handshake with another server of the same name ----

	public static async Task ResumeAsync()
	{
		DateTimeOffset now = DateTimeOffset.UtcNow;
		SslProtocols both = SslProtocols.Tls12 | SslProtocols.Tls13;

		using X509Certificate2 olderMade = CreateEcdsaSelfSigned(now);
		using X509Certificate2 newerMade = CreateEcdsaSelfSigned(now);
		using X509Certificate2 older = X509CertificateLoader.LoadPkcs12(olderMade.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.Exportable);
		using X509Certificate2 newer = X509CertificateLoader.LoadPkcs12(newerMade.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.Exportable);

		foreach (bool resume in new[] { true, false })
		{
			string host = resume ? "resume-on.test.local" : "resume-off.test.local";
			string label = $"AllowTlsResume={resume,-5}";

			Console.WriteLine($"{label} 1) server 1.2 only, client offers both:   {await HandshakeAsync(older, SslProtocols.Tls12, shapedLikeTheInspector: true, useContext: true, clientProtocols: both, targetHost: host, allowTlsResume: resume)}");
			Console.WriteLine($"{label} 2) the same server again:                {await HandshakeAsync(older, SslProtocols.Tls12, shapedLikeTheInspector: true, useContext: true, clientProtocols: both, targetHost: host, allowTlsResume: resume)}");
			Console.WriteLine($"{label} 3) other server, 1.3 only, same name:     {await HandshakeAsync(newer, SslProtocols.Tls13, shapedLikeTheInspector: true, useContext: true, clientProtocols: both, targetHost: host, allowTlsResume: resume)}");
			Console.WriteLine($"{label} 4) the same 1.3 server again:            {await HandshakeAsync(newer, SslProtocols.Tls13, shapedLikeTheInspector: true, useContext: true, clientProtocols: both, targetHost: host, allowTlsResume: resume)}");
		}
	}

	// ---- aia: who asks the address that a certificate names for its issuer (Authority Information Access), and when ----

	public static async Task AiaAsync()
	{
		DateTimeOffset now = DateTimeOffset.UtcNow;

		await using AddressCounter address = new();

		using X509Certificate2 root = EcAuthority("Aia Root", null, now, keyIdentifier: true);
		using X509Certificate2 intermediate = EcAuthority("Aia Intermediate " + Guid.NewGuid().ToString("N")[..8], root, now, keyIdentifier: true);

		// Every try has a certificate of its own with an address of its own: a platform may remember what it fetched or failed to fetch under an address.
		X509Certificate2 NewLeaf(string tag)
		{
			using X509Certificate2 signed = EcLeaf(intermediate, now, $"http://127.0.0.1:{address.Port}/intermediate-{tag}.cer");

			return X509CertificateLoader.LoadPkcs12(signed.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.Exportable);
		}

		foreach (bool customRoot in new[] { true, false })
		{
			foreach (bool disabled in new[] { true, false })
			{
				using X509Certificate2 leaf = NewLeaf($"chain-{customRoot}-{disabled}");
				int before = await address.CountAsync();
				using X509Chain chain = new();
				X509ChainPolicy policy = chain.ChainPolicy;

				policy.RevocationMode = X509RevocationMode.NoCheck;
				policy.DisableCertificateDownloads = disabled;

				if (customRoot)
				{
					policy.TrustMode = X509ChainTrustMode.CustomRootTrust;
					policy.CustomTrustStore.Add(X509CertificateLoader.LoadCertificate(root.RawData));
				}

				bool built = chain.Build(leaf);

				Console.WriteLine($"X509Chain, intermediate not presented, custom root={customRoot,-5} downloads disabled={disabled,-5}: Build={built,-5} elements={chain.ChainElements.Count}; the address was asked {await address.CountAsync() - before} time(s)");
			}
		}

		using (X509Certificate2 leaf = NewLeaf("context"))
		{
			int before = await address.CountAsync();

			_ = SslStreamCertificateContext.Create(leaf, null, offline: true);
			Console.WriteLine($"SslStreamCertificateContext.Create(offline: true): the address was asked {await address.CountAsync() - before} time(s)");
		}

		// The server alone: a real ClientHello that a client wrote is replayed by a bare socket that then goes away, so that no client ever looks at the certificate.
		byte[] hello = await RecordClientHelloAsync();

		foreach (bool serverContext in new[] { true, false })
		{
			using X509Certificate2 leaf = NewLeaf($"server-only-{serverContext}");
			int before = await address.CountAsync();
			string result = await ServerOnlyAsync(leaf, serverContext, hello);

			Console.WriteLine($"server alone, context offline={serverContext,-5}: {result}; the address was asked {await address.CountAsync() - before} time(s)");
		}

		// The server either gets a certificate context that is made offline, or the certificate alone (and makes its own context); the client either gives the chain policy of the inspector or not.
		foreach (bool serverContext in new[] { true, false })
		{
			foreach (bool clientPolicy in new[] { true, false })
			{
				using X509Certificate2 leaf = NewLeaf($"handshake-{serverContext}-{clientPolicy}");
				int before = await address.CountAsync();
				string result = await AiaHandshakeAsync(leaf, serverContext, clientPolicy);

				Console.WriteLine($"handshake, server context offline={serverContext,-5} client gives a policy without downloads={clientPolicy,-5}: {result}; the address was asked {await address.CountAsync() - before} time(s)");
			}
		}
	}

	private static async Task<byte[]> RecordClientHelloAsync()
	{
		RecordingStream recording = new();

		try
		{
			using SslStream ssl = new(recording, false);

			await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "self.test.local", RemoteCertificateValidationCallback = static (_, _, _, _) => true });
		}
		catch (Exception ex) when (ex is AuthenticationException or IOException)
		{
			// The stream refuses the first write on purpose: the bytes of the ClientHello are what was wanted.
		}

		return recording.Written;
	}

	private static async Task<string> ServerOnlyAsync(X509Certificate2 leaf, bool serverContext, byte[] hello)
	{
		using TcpListener listener = new(IPAddress.Loopback, 0);

		listener.Start();

		Task<string> serving = Task.Run(async () =>
		{
			try
			{
				using TcpClient accepted = await listener.AcceptTcpClientAsync();
				using SslStream ssl = new(accepted.GetStream(), false);
				SslServerAuthenticationOptions options = new() { ClientCertificateRequired = false };

				if (serverContext)
					options.ServerCertificateContext = SslStreamCertificateContext.Create(leaf, null, offline: true);
				else
					options.ServerCertificate = leaf;

				using CancellationTokenSource limit = new(TimeSpan.FromSeconds(10));

				await ssl.AuthenticateAsServerAsync(options, limit.Token);

				return "server ok";
			}
			catch (Exception ex)
			{
				return "server ended: " + Describe(ex);
			}
		});

		using (TcpClient raw = new())
		{
			await raw.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);

			NetworkStream stream = raw.GetStream();

			await stream.WriteAsync(hello);

			byte[] buffer = new byte[16384];
			using CancellationTokenSource wait = new(TimeSpan.FromSeconds(5));
			int received = 0;

			try
			{
				received = await stream.ReadAsync(buffer, wait.Token);
			}
			catch (OperationCanceledException)
			{
			}

			Console.Write($"[the server answered with {received} byte(s)] ");
		}

		return await Task.WhenAny(serving, Task.Delay(TimeSpan.FromSeconds(12))) == serving ? await serving : "server did not finish";
	}

	private static async Task<string> AiaHandshakeAsync(X509Certificate2 leaf, bool serverContext, bool clientPolicy)
	{
		using TcpListener listener = new(IPAddress.Loopback, 0);

		listener.Start();

		Task<string> serving = Task.Run(async () =>
		{
			try
			{
				using TcpClient accepted = await listener.AcceptTcpClientAsync();
				using SslStream ssl = new(accepted.GetStream(), false);
				SslServerAuthenticationOptions options = new() { ClientCertificateRequired = false };

				if (serverContext)
					options.ServerCertificateContext = SslStreamCertificateContext.Create(leaf, null, offline: true);
				else
					options.ServerCertificate = leaf;

				await ssl.AuthenticateAsServerAsync(options);

				return "server ok";
			}
			catch (Exception ex)
			{
				return "server failed: " + Describe(ex);
			}
		});

		string seen = "the callback was not called";
		string client;

		try
		{
			using TcpClient connection = new();

			await connection.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);

			using SslStream ssl = new(connection.GetStream(), false);
			using CancellationTokenSource limit = new(TimeSpan.FromSeconds(15));

			SslClientAuthenticationOptions options = new()
			{
				TargetHost = "self.test.local",
				CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
				RemoteCertificateValidationCallback = (_, _, chain, errors) =>
				{
					seen = $"callback saw errors={errors}, {chain?.ChainElements.Count} chain element(s), policy without downloads={chain?.ChainPolicy.DisableCertificateDownloads}";

					return true;
				},
			};

			if (clientPolicy)
				options.CertificateChainPolicy = new X509ChainPolicy { RevocationMode = X509RevocationMode.NoCheck, DisableCertificateDownloads = true };

			await ssl.AuthenticateAsClientAsync(options, limit.Token);

			client = $"client ok ({ssl.SslProtocol})";
		}
		catch (Exception ex)
		{
			client = "client failed: " + Describe(ex);
		}

		string server = await Task.WhenAny(serving, Task.Delay(TimeSpan.FromSeconds(10))) == serving ? await serving : "server did not finish";

		return $"{client}; {server}; {seen}";
	}

	// ---- store: whether the TLS server of Windows leaves the intermediates that it was given in a certificate store of the user, where a later chain finds them ----

	public static async Task StoreAsync()
	{
		DateTimeOffset now = DateTimeOffset.UtcNow;

		using X509Certificate2 root = EcAuthority("Store Root", null, now, keyIdentifier: true);
		using X509Certificate2 intermediate = EcAuthority("Store Intermediate " + Guid.NewGuid().ToString("N")[..8], root, now, keyIdentifier: true);
		using X509Certificate2 signedLeaf = EcLeaf(intermediate, now);
		using X509Certificate2 leaf = X509CertificateLoader.LoadPkcs12(signedLeaf.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.Exportable);

		string Holders()
		{
			List<string> holders = [];

			foreach (StoreLocation location in new[] { StoreLocation.CurrentUser, StoreLocation.LocalMachine })
			{
				foreach (StoreName name in new[] { StoreName.CertificateAuthority, StoreName.TrustedPeople })
				{
					try
					{
						using X509Store store = new(name, location);

						store.Open(OpenFlags.ReadOnly);

						if (store.Certificates.Find(X509FindType.FindByThumbprint, intermediate.Thumbprint, validOnly: false).Count > 0)
							holders.Add($"{location}\\{name}");
					}
					catch (CryptographicException)
					{
						// A platform that has no such store (macOS has no LocalMachine\CA) holds nothing in it.
					}
				}
			}

			return holders.Count == 0 ? "no store" : string.Join(", ", holders);
		}

		string ChainOfTheLeaf()
		{
			using X509Chain chain = new();
			X509ChainPolicy policy = chain.ChainPolicy;

			policy.RevocationMode = X509RevocationMode.NoCheck;
			policy.DisableCertificateDownloads = true;
			policy.TrustMode = X509ChainTrustMode.CustomRootTrust;
			policy.CustomTrustStore.Add(X509CertificateLoader.LoadCertificate(root.RawData));

			bool built = chain.Build(leaf);

			return $"Build={built}, {chain.ChainElements.Count} element(s), statuses [{string.Join("; ", chain.ChainStatus.Select(static status => status.Status.ToString()))}]";
		}

		Console.WriteLine($"before anything: the intermediate is in: {Holders()}; chain of the leaf with the intermediate not presented: {ChainOfTheLeaf()}");

		SslStreamCertificateContext context = SslStreamCertificateContext.Create(leaf, [intermediate], offline: true);

		Console.WriteLine($"after SslStreamCertificateContext.Create(leaf, [intermediate], offline: true): the intermediate is in: {Holders()}; chain: {ChainOfTheLeaf()}");

		using TcpListener listener = new(IPAddress.Loopback, 0);

		listener.Start();

		Task<string> serving = Task.Run(async () =>
		{
			try
			{
				using TcpClient accepted = await listener.AcceptTcpClientAsync();
				using SslStream ssl = new(accepted.GetStream(), false);

				await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificateContext = context, ClientCertificateRequired = false });

				return "server ok";
			}
			catch (Exception ex)
			{
				return "server failed: " + Describe(ex);
			}
		});

		string client;

		try
		{
			using TcpClient connection = new();

			await connection.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);

			using SslStream ssl = new(connection.GetStream(), false);

			await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
			{
				TargetHost = "host.test.local",
				RemoteCertificateValidationCallback = (_, _, chain, _) =>
				{
					Console.WriteLine($"the client was sent {chain?.ChainElements.Count} chain element(s) in the chain it was handed");

					return true;
				},
			});

			client = $"client ok ({ssl.SslProtocol})";
		}
		catch (Exception ex)
		{
			client = "client failed: " + Describe(ex);
		}

		Console.WriteLine($"a handshake with that context: {client}; {await serving}");
		Console.WriteLine($"after the handshake: the intermediate is in: {Holders()}; chain of the leaf with the intermediate not presented: {ChainOfTheLeaf()}");

		// What the machine is left with is removed again, through each view of the store, and what each removal said is printed.
		foreach (StoreLocation location in new[] { StoreLocation.CurrentUser, StoreLocation.LocalMachine })
		{
			try
			{
				using X509Store store = new(StoreName.CertificateAuthority, location);

				store.Open(OpenFlags.ReadWrite | OpenFlags.OpenExistingOnly);

				foreach (X509Certificate2 found in store.Certificates.Find(X509FindType.FindByThumbprint, intermediate.Thumbprint, validOnly: false))
				{
					try
					{
						store.Remove(found);
						Console.WriteLine($"removed the intermediate through the {location} view of the CA store");
					}
					catch (CryptographicException ex)
					{
						Console.WriteLine($"could not remove it through the {location} view: {Describe(ex)}");
					}
				}
			}
			catch (CryptographicException ex)
			{
				Console.WriteLine($"could not open the {location} view for writing: {Describe(ex)}");
			}

			Console.WriteLine($"after the attempt through {location}: the intermediate is in: {Holders()}");
		}

		Console.WriteLine($"at the end: chain of the leaf with the intermediate not presented: {ChainOfTheLeaf()}");
	}

	// ---- unixsocket: how a connect to a Unix domain socket fails when the file is not there, so that "no agent" can be told from "agent that does not answer" ----

	public static async Task UnixSocketAsync()
	{
		// A short name: the path of a socket may not be longer than about a hundred characters, and the temporary folder of a Mac is long.
		string directory = Path.Combine(Path.GetTempPath(), "filenq-p-" + Guid.NewGuid().ToString("N")[..8]);

		Directory.CreateDirectory(directory);

		try
		{
			string regularFile = Path.Combine(directory, "regular-file");

			await File.WriteAllTextAsync(regularFile, "not a socket");

			foreach ((string label, string path) in new[]
			{
				("the folder exists, the file does not", Path.Combine(directory, "missing.sock")),
				("the folder does not exist", Path.Combine(directory, "no-such-folder", "agent.sock")),
				("a regular file, not a socket", regularFile),
				("a folder", directory),
			})
			{
				using Socket socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
				using CancellationTokenSource limit = new(TimeSpan.FromSeconds(10));

				string outcome;

				try
				{
					await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), limit.Token);

					outcome = "connected?!";
				}
				catch (Exception ex)
				{
					outcome = ex is SocketException socketException
						? $"SocketException {socketException.SocketErrorCode} native={socketException.NativeErrorCode} 0x{socketException.HResult:X8}"
						: Describe(ex);
				}

				Console.WriteLine($"{label,-40} File.Exists={File.Exists(path),-5} Directory.Exists={Directory.Exists(path),-5} -> {outcome}");
			}

			// A real socket, to see that File.Exists says "yes" for it too on this system.
			string live = Path.Combine(directory, "live.sock");

			using Socket server = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);

			server.Bind(new UnixDomainSocketEndPoint(live));
			server.Listen(1);

			Console.WriteLine($"{"a listening socket",-40} File.Exists={File.Exists(live),-5} Directory.Exists={Directory.Exists(live),-5} Path.Exists={Path.Exists(live)}");
		}
		finally
		{
			Directory.Delete(directory, recursive: true);
		}
	}

	// ---- reset: what a client sees when a server closes the connection in the ways the test servers do ----

	public static async Task ResetAsync()
	{
		foreach (string variant in new[]
		{
			"TcpClient disposed after LingerState(true, 0) (the test server's way)",
			"Socket.Close(0) after LingerState(true, 0)",
			"NetworkStream disposed after LingerState(true, 0)",
			"TcpClient disposed without linger (an orderly close)",
		})
		{
			Console.WriteLine($"{variant,-72} -> {await ObserveAsync(variant)}");
		}
	}

	private static async Task<string> ObserveAsync(string variant)
	{
		using TcpListener listener = new(IPAddress.Loopback, 0);

		listener.Start();

		using Socket client = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);

		await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);

		TcpClient accepted = await listener.AcceptTcpClientAsync();

		switch (variant)
		{
			case var _ when variant.StartsWith("TcpClient disposed after", StringComparison.Ordinal):
				accepted.Client.LingerState = new LingerOption(true, 0);
				accepted.Dispose();
				break;
			case var _ when variant.StartsWith("Socket.Close(0)", StringComparison.Ordinal):
				accepted.Client.LingerState = new LingerOption(true, 0);
				accepted.Client.Close(0);
				accepted.Dispose();
				break;
			case var _ when variant.StartsWith("NetworkStream disposed", StringComparison.Ordinal):
				accepted.Client.LingerState = new LingerOption(true, 0);
				await accepted.GetStream().DisposeAsync();
				accepted.Dispose();
				break;
			default:
				accepted.Dispose();
				break;
		}

		byte[] buffer = new byte[16];
		using CancellationTokenSource limit = new(TimeSpan.FromSeconds(5));

		try
		{
			int read = await client.ReceiveAsync(buffer, SocketFlags.None, limit.Token);

			return $"read returned {read} byte(s)";
		}
		catch (SocketException ex)
		{
			return $"SocketException {ex.SocketErrorCode} ({ex.NativeErrorCode})";
		}
		catch (OperationCanceledException)
		{
			return "NOTHING for 5 s: the client was not told";
		}
	}
}

/// <summary>A rename over a file that others have open, with the semantics that Unix has: the name moves, and the readers of the old file read on. Windows 10 version 1607 and later, on NTFS.</summary>
internal static unsafe partial class PosixRename
{
	private const uint Delete = 0x00010000;
	private const uint Synchronize = 0x00100000;
	private const uint ShareAll = 0x7;
	private const uint OpenExisting = 3;
	private const uint BackupSemantics = 0x02000000;
	private const uint OpenReparsePoint = 0x00200000;
	private const int FileRenameInfoEx = 22;
	private const uint ReplaceIfExists = 0x1;
	private const uint PosixSemantics = 0x2;

	[LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
	[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
	private static partial SafeFileHandle CreateFile(string fileName, uint desiredAccess, uint shareMode, nint securityAttributes, uint creationDisposition, uint flagsAndAttributes, nint templateFile);

	[LibraryImport("kernel32.dll", SetLastError = true)]
	[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static partial bool SetFileInformationByHandle(SafeFileHandle file, int informationClass, byte* information, uint bufferSize);

	/// <returns>0 when the file was moved, otherwise the Win32 error.</returns>
	public static int Rename(string source, string destination)
	{
		using SafeFileHandle handle = CreateFile(@"\\?\" + Path.GetFullPath(source), Delete | Synchronize, ShareAll, 0, OpenExisting, BackupSemantics | OpenReparsePoint, 0);

		if (handle.IsInvalid)
			return Marshal.GetLastPInvokeError();

		string target = @"\\?\" + Path.GetFullPath(destination);

		// FILE_RENAME_INFO: a DWORD of flags, the handle of a root folder, the length of the name in bytes, the name.
		int nameOffset = sizeof(nint) == 8 ? 20 : 12;
		int lengthOffset = nameOffset - 4;
		byte[] buffer = new byte[nameOffset + (target.Length * 2) + 2];

		fixed (byte* information = buffer)
		{
			*(uint*)information = ReplaceIfExists | PosixSemantics;
			*(int*)(information + lengthOffset) = target.Length * 2;
			target.AsSpan().CopyTo(new Span<char>(information + nameOffset, target.Length));

			return SetFileInformationByHandle(handle, FileRenameInfoEx, information, (uint)buffer.Length) ? 0 : Marshal.GetLastPInvokeError();
		}
	}
}

internal sealed class AddressCounter : IAsyncDisposable
{
	private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
	private readonly Task _loop;
	private int _count;

	public AddressCounter()
	{
		_listener.Start();
		_loop = Task.Run(async () =>
		{
			try
			{
				while (true)
				{
					using TcpClient accepted = await _listener.AcceptTcpClientAsync();

					_ = Interlocked.Increment(ref _count);
				}
			}
			catch (Exception ex) when (ex is SocketException or ObjectDisposedException or InvalidOperationException)
			{
			}
		});
	}

	public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

	/// <summary>The connections that were made so far, after a short wait for those that are on their way.</summary>
	public async Task<int> CountAsync()
	{
		await Task.Delay(300);

		return Volatile.Read(ref _count);
	}

	public async ValueTask DisposeAsync()
	{
		_listener.Stop();
		await _loop;
	}
}

/// <summary>Keeps what is written first and refuses it, so that a client stops after its ClientHello.</summary>
internal sealed class RecordingStream : Stream
{
	private byte[]? _written;

	public byte[] Written => _written ?? [];

	public override bool CanRead => true;

	public override bool CanSeek => false;

	public override bool CanWrite => true;

	public override long Length => throw new NotSupportedException();

	public override long Position
	{
		get => throw new NotSupportedException();
		set => throw new NotSupportedException();
	}

	public override void Flush()
	{
	}

	public override int Read(byte[] buffer, int offset, int count)
		=> throw new IOException("nothing to read");

	public override long Seek(long offset, SeekOrigin origin)
		=> throw new NotSupportedException();

	public override void SetLength(long value)
		=> throw new NotSupportedException();

	public override void Write(byte[] buffer, int offset, int count)
	{
		_written ??= buffer.AsSpan(offset, count).ToArray();

		throw new IOException("refused on purpose");
	}

	public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
	{
		_written ??= buffer.ToArray();

		throw new IOException("refused on purpose");
	}

	public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
		=> throw new IOException("nothing to read");
}
