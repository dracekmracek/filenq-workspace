// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.ComponentModel;
using System.Formats.Asn1;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace FilenQ.NetworkTools.Tls;

/// <summary>
/// Looks at what a TLS server presents: the version and cipher suite it negotiates, the protocol it chooses through ALPN, and the chain of certificates it sends, with the verdict that
/// FilenQ's own rules (<see cref="TlsCertificateValidator"/>) give it. It is what a person uses to find out why a connection is refused, or what to pin.
/// </summary>
/// <remarks>
/// <para>
/// An inspection <b>decides nothing and sends nothing</b>. The handshake is completed whatever the certificate is (otherwise there would be nothing to look at: a browser's "view certificate"
/// and <c>openssl s_client</c> do the same), and then the connection is closed with the message that TLS defines for it. No application data is ever sent, no client certificate is offered, and nothing
/// that was learned here makes a later connection trust the server: a certificate is trusted only by the rules of <see cref="TlsCertificateValidator"/>, in the connection that carries the data.
/// </para>
/// <para>Every failure that a person uses the tool to find is in the result and not thrown; only a canceled token and a wrong argument are exceptions.</para>
/// </remarks>
public sealed class TlsInspector
{
	/// <summary>How long a server that does not take the message that closes the connection is waited for.</summary>
	internal static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(2);

	/// <summary>The longest protocol that the server may name through ALPN that is shown.</summary>
	internal const int MaxApplicationProtocolLength = 64;

	private readonly IHostResolver _resolver;
	private readonly ITcpConnector _connector;
	private readonly TimeProvider _time;

	public TlsInspector()
		: this(SystemHostResolver.Instance, SocketTcpConnector.Instance, TimeProvider.System)
	{
	}

	internal TlsInspector(IHostResolver resolver, ITcpConnector connector, TimeProvider time)
	{
		_resolver = resolver;
		_connector = connector;
		_time = time;
	}

	/// <summary>The most certificates of a chain that are described: a chain of a server is made by the server, and a long one is not a thing to show.</summary>
	public const int MaxChainLength = 16;

	/// <summary>Inspects the server at <paramref name="target"/>.</summary>
	/// <exception cref="ArgumentException">An option is outside what is allowed.</exception>
	/// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled; nothing is left running.</exception>
	public async Task<TlsInspection> InspectAsync(NetworkTarget target, TlsInspectionOptions? options = null, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(target);

		TlsInspectionOptions settings = options ?? new TlsInspectionOptions();
		settings.Validate();

		string serverName = settings.EffectiveServerName(target);

		using CancellationTokenSource total = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		total.CancelAfter(settings.TotalTimeout);

		(Resolution resolution, _) = await Addressing.ResolveAsync(_resolver, _time, target, settings.ResolveTimeout, total.Token, cancellationToken).ConfigureAwait(false);

		TlsInspection result = new(target, serverName, TlsInspectionOutcome.ResolveFailed) { Resolution = resolution.Outcome, InspectedAt = _time.GetUtcNow() };

		if (resolution.Outcome is not (NameResolution.Resolved or NameResolution.NotNeeded))
			return result;

		(Stream? stream, IPAddress? address, IReadOnlyList<TcpAttempt> attempts, TimeSpan connectElapsed) = await ConnectAsync(target, resolution.Addresses, settings, total, cancellationToken).ConfigureAwait(false);

		result = result with { Attempts = attempts, Address = address, ConnectElapsed = connectElapsed };

		if (stream is null)
			return result with { Outcome = TlsInspectionOutcome.ConnectFailed };

		await using (stream.ConfigureAwait(false))
			return await HandshakeAsync(result, stream, serverName, settings, total.Token, cancellationToken).ConfigureAwait(false);
	}

	private async Task<(Stream? Stream, IPAddress? Address, IReadOnlyList<TcpAttempt> Attempts, TimeSpan Elapsed)> ConnectAsync(
		NetworkTarget target,
		IReadOnlyList<IPAddress> addresses,
		TlsInspectionOptions settings,
		CancellationTokenSource total,
		CancellationToken caller)
	{
		List<TcpAttempt> attempts = [];

		foreach (IPAddress address in addresses.Take(settings.MaxAddresses))
		{
			caller.ThrowIfCancellationRequested();

			if (total.IsCancellationRequested)
			{
				attempts.Add(new TcpAttempt(address, TcpAttemptOutcome.NotTried, TimeSpan.Zero, "The time limit for the whole inspection was reached."));

				continue;
			}

			using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(total.Token);
			limit.CancelAfter(settings.ConnectTimeout);

			long started = _time.GetTimestamp();

			try
			{
				Stream stream = await _connector.ConnectAsync(new IPEndPoint(address, target.Port), limit.Token).ConfigureAwait(false);
				TimeSpan elapsed = _time.GetElapsedTime(started);

				attempts.Add(new TcpAttempt(address, TcpAttemptOutcome.Connected, elapsed, null));

				return (stream, address, attempts, elapsed);
			}
			catch (OperationCanceledException) when (caller.IsCancellationRequested)
			{
				throw;
			}
			catch (OperationCanceledException)
			{
				attempts.Add(new TcpAttempt(address, TcpAttemptOutcome.TimedOut, _time.GetElapsedTime(started), null));
			}
			catch (SocketException ex)
			{
				attempts.Add(TcpOutcomes.Failure(address, ex, _time.GetElapsedTime(started)));
			}
		}

		return (null, null, attempts, TimeSpan.Zero);
	}

	private async Task<TlsInspection> HandshakeAsync(TlsInspection result, Stream stream, string serverName, TlsInspectionOptions settings, CancellationToken total, CancellationToken caller)
	{
		HandshakeRecord record = new();
		TlsCertificateValidator validator = new(serverName, settings.RootCertificates, settings.PinnedFingerprints, _time, settings.RequirePinned);

		await using SslStream tls = new(stream, leaveInnerStreamOpen: true);

		// An inspection looks at whatever the server presents and so completes the handshake whatever the certificate is; the verdict of the rules of FilenQ is recorded
		// next to it, and no data is ever sent on this connection, so nothing is entrusted to a server that has not been trusted.
		SslClientAuthenticationOptions authentication = CreateAuthentication(serverName, settings, (_, certificate, chain, _) => Capture(record, validator.Evaluate, certificate, chain));

		using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(total);
		limit.CancelAfter(settings.HandshakeTimeout);

		long started = _time.GetTimestamp();

		try
		{
			await tls.AuthenticateAsClientAsync(authentication, limit.Token).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (caller.IsCancellationRequested)
		{
			throw;
		}
		catch (OperationCanceledException)
		{
			return WithRecord(result, record) with { Outcome = TlsInspectionOutcome.TimedOut, HandshakeElapsed = _time.GetElapsedTime(started) };
		}
		catch (Exception ex) when (ex is AuthenticationException or IOException)
		{
			return WithRecord(result, record) with
			{
				Outcome = TlsInspectionOutcome.HandshakeFailed,
				HandshakeElapsed = _time.GetElapsedTime(started),
				FailureDetail = ToolText.Sanitize(DescribeFailure(ex), 300),
			};
		}

		TlsInspection completed = WithRecord(result, record) with
		{
			Outcome = TlsInspectionOutcome.Completed,
			HandshakeElapsed = _time.GetElapsedTime(started),
			InspectedAt = _time.GetUtcNow(),
			Protocol = VersionOf(tls.SslProtocol),
			CipherSuite = tls.NegotiatedCipherSuite.ToString(),
			ApplicationProtocol = DescribeApplicationProtocol(tls.NegotiatedApplicationProtocol.Protocol.Span),
		};

		await CloseAsync(tls, caller).ConfigureAwait(false);

		return completed;
	}

	/// <summary>
	/// What a person is told about a handshake that failed. The stream says "Authentication failed, see inner exception." and keeps the reason (the alert of the server, the algorithm that
	/// the two sides do not share) in the exception inside, which is the part that someone who administers a server can use.
	/// </summary>
	internal static string DescribeFailure(Exception failure)
	{
		Exception innermost = failure;

		while (innermost.InnerException is { } next)
			innermost = next;

		if (ReferenceEquals(innermost, failure) || string.IsNullOrWhiteSpace(innermost.Message))
			return failure.Message;

		// The number of a failure of the security package of Windows (0x80090302, "The function requested is not supported") is what documentation and search engines know it by.
		return innermost is Win32Exception native
			? $"{failure.Message} {native.Message} (0x{(uint)native.NativeErrorCode:X8})"
			: $"{failure.Message} {innermost.Message}";
	}

	/// <summary>
	/// The options of the handshake: the name that is sent and checked, the versions and protocols that are offered, and nothing else. No client certificate is offered, no earlier
	/// session is resumed (an inspection is always a full handshake), and nothing is fetched from an address that the server chose (a list of revoked certificates, a missing
	/// intermediate). The callback gets whatever the server presents.
	/// </summary>
	internal static SslClientAuthenticationOptions CreateAuthentication(string serverName, TlsInspectionOptions settings, RemoteCertificateValidationCallback validation)
		=> new()
		{
			TargetHost = serverName,
			EnabledSslProtocols = OfferedProtocols(settings.Protocols),
			ApplicationProtocols = settings.ApplicationProtocols.Count > 0 ? [.. settings.ApplicationProtocols.Select(static protocol => new SslApplicationProtocol(protocol))] : null,
			CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
			CertificateChainPolicy = new X509ChainPolicy { RevocationMode = X509RevocationMode.NoCheck, DisableCertificateDownloads = true },
			AllowTlsResume = false,
			RemoteCertificateValidationCallback = validation,
		};

	/// <summary>The versions of TLS that an inspection offers: never one older than 1.2.</summary>
	internal static SslProtocols OfferedProtocols(TlsProtocolSelection selection)
		=> selection switch
		{
			TlsProtocolSelection.Tls12 => SslProtocols.Tls12,
			TlsProtocolSelection.Tls13 => SslProtocols.Tls13,
			_ => SslProtocols.Tls12 | SslProtocols.Tls13,
		};

	/// <summary>The version that the platform says it negotiated; a version that FilenQ did not offer is reported as <see cref="TlsProtocolVersion.Other"/> and not hidden.</summary>
	internal static TlsProtocolVersion VersionOf(SslProtocols negotiated)
		=> negotiated switch
		{
			SslProtocols.Tls12 => TlsProtocolVersion.Tls12,
			SslProtocols.Tls13 => TlsProtocolVersion.Tls13,
			SslProtocols.None => TlsProtocolVersion.Unknown,
			_ => TlsProtocolVersion.Other,
		};

	/// <summary>The protocol that the server chose through ALPN, as text that is safe to show, or <see langword="null"/> when none was chosen. A server may name one that was not offered.</summary>
	internal static string? DescribeApplicationProtocol(ReadOnlySpan<byte> protocol)
		=> protocol.IsEmpty ? null : ToolText.Sanitize(System.Text.Encoding.UTF8.GetString(protocol), MaxApplicationProtocolLength);

	/// <summary>Sends the message that closes a TLS connection (and nothing else). A server that does not take it is not waited for: the inspection is done either way.</summary>
	private static Task CloseAsync(SslStream tls, CancellationToken caller)
		=> CloseAsync(tls.ShutdownAsync, ShutdownTimeout, caller);

	/// <summary>
	/// Waits for <paramref name="shutdown"/> at most <paramref name="timeout"/>. How the closing ends does not matter to a finished inspection, but a cancellation that comes with
	/// its failure is not lost: the caller asked for the end of everything.
	/// </summary>
	internal static async Task CloseAsync(Func<Task> shutdown, TimeSpan timeout, CancellationToken caller)
	{
		try
		{
			await shutdown().WaitAsync(timeout, caller).ConfigureAwait(false);
		}
		catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or InvalidOperationException or TimeoutException)
		{
			caller.ThrowIfCancellationRequested();
		}
	}

	private static TlsInspection WithRecord(TlsInspection result, HandshakeRecord record)
		=> result with { Chain = record.Chain, Problems = record.Verdict.Problems, Accepted = record.Verdict.Accepted };

	/// <summary>The callback of the handshake: it records the verdict and the description and lets the handshake complete. What cannot be read counts against the certificate.</summary>
	internal static bool Capture(HandshakeRecord record, Func<X509Certificate?, X509Chain?, TlsCertificateVerdict> evaluate, X509Certificate? certificate, X509Chain? chain)
	{
		try
		{
			record.Verdict = evaluate(certificate, chain);
			record.Chain = Describe(certificate, chain);
		}
		catch (Exception ex) when (ex is CryptographicException or AsnContentException)
		{
			// A certificate that cannot be read is a certificate that cannot be trusted; what could be read before the failure is kept.
			record.Verdict = new TlsCertificateVerdict(false, TlsCertificateProblems.Untrustworthy, null);
		}

		return true;
	}

	internal static List<TlsCertificateInfo> Describe(X509Certificate? certificate, X509Chain? chain)
	{
		List<TlsCertificateInfo> infos = [];

		if (certificate is null)
			return infos;

		X509Certificate2 leaf = certificate as X509Certificate2 ?? X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());

		try
		{
			infos.Add(TlsCertificateInfo.From(leaf));

			if (chain is not null)
			{
				foreach (X509ChainElement element in chain.ChainElements.Skip(1).Take(MaxChainLength - 1))
					infos.Add(TlsCertificateInfo.From(element.Certificate));
			}
		}
		finally
		{
			if (!ReferenceEquals(leaf, certificate))
				leaf.Dispose();
		}

		return infos;
	}

	/// <summary>What the callback of the handshake saw; it runs on the thread of the handshake, so it only writes here and the result is built after the handshake.</summary>
	internal sealed class HandshakeRecord
	{
		public IReadOnlyList<TlsCertificateInfo> Chain { get; set; } = [];

		public TlsCertificateVerdict Verdict { get; set; } = new(false, TlsCertificateProblems.NotPresented, null);
	}
}
