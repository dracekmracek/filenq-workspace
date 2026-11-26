// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Net.Sockets;

namespace FilenQ.NetworkTools;

/// <summary>
/// Finds out whether a TCP port accepts connections, address by address, the way <c>nc -zv</c> does but for every address of a name: a name that has an IPv6 and an IPv4 address
/// is a different problem when only one of them answers. Each connection is closed at once, and nothing is ever sent: the tool may listen for a greeting (<see cref="TcpCheckOptions.ReadBanner"/>)
/// and says nothing in return. Every failure that a person uses the tool to find (a name that does not exist, a refusal, a silence) is in the result, not thrown.
/// </summary>
public sealed class TcpChecker
{
	/// <summary>The most lines of a banner that are kept.</summary>
	public const int MaxBannerLines = 8;

	/// <summary>The longest line of a banner that is kept.</summary>
	public const int MaxBannerLineLength = 200;

	private static readonly TimeSpan QuietTime = TimeSpan.FromMilliseconds(150);

	private readonly IHostResolver _resolver;
	private readonly ITcpConnector _connector;
	private readonly TimeProvider _time;

	public TcpChecker()
		: this(SystemHostResolver.Instance, SocketTcpConnector.Instance, TimeProvider.System)
	{
	}

	internal TcpChecker(IHostResolver resolver, ITcpConnector connector, TimeProvider time)
	{
		_resolver = resolver;
		_connector = connector;
		_time = time;
	}

	/// <summary>Checks the port of <paramref name="target"/>.</summary>
	/// <exception cref="ArgumentOutOfRangeException">A limit in <paramref name="options"/> is outside what is allowed.</exception>
	/// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled; no attempt is left running.</exception>
	public async Task<TcpCheckResult> CheckAsync(NetworkTarget target, TcpCheckOptions? options = null, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(target);

		TcpCheckOptions settings = options ?? new TcpCheckOptions();
		settings.Validate();

		using CancellationTokenSource total = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		total.CancelAfter(settings.TotalTimeout);

		(Resolution resolution, TimeSpan resolveElapsed) = await Addressing.ResolveAsync(_resolver, _time, target, settings.ResolveTimeout, total.Token, cancellationToken).ConfigureAwait(false);

		IReadOnlyList<IPAddress> addresses = [.. resolution.Addresses.Take(settings.MaxAddresses)];
		List<TcpAttempt> attempts = [];
		TcpBanner banner = new(TcpBannerOutcome.NotRequested, [], false, null);

		foreach (IPAddress address in addresses)
		{
			cancellationToken.ThrowIfCancellationRequested();

			if (total.IsCancellationRequested)
			{
				attempts.Add(new TcpAttempt(address, TcpAttemptOutcome.NotTried, TimeSpan.Zero, "The time limit for the whole check was reached."));

				continue;
			}

			bool listen = settings.ReadBanner && banner.Outcome is TcpBannerOutcome.NotRequested;
			(TcpAttempt attempt, TcpBanner? heard) = await AttemptAsync(target, address, settings, listen, total.Token, cancellationToken).ConfigureAwait(false);

			attempts.Add(attempt);

			if (heard is not null)
				banner = heard;
		}

		return new TcpCheckResult(target, resolution.Outcome, resolveElapsed, addresses, attempts, banner);
	}

	private async Task<(TcpAttempt Attempt, TcpBanner? Banner)> AttemptAsync(NetworkTarget target, IPAddress address, TcpCheckOptions settings, bool listen, CancellationToken total, CancellationToken caller)
	{
		using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(total);
		limit.CancelAfter(settings.ConnectTimeout);

		long started = _time.GetTimestamp();

		try
		{
			Stream stream = await _connector.ConnectAsync(new IPEndPoint(address, target.Port), limit.Token).ConfigureAwait(false);

			await using (stream.ConfigureAwait(false))
			{
				TimeSpan elapsed = _time.GetElapsedTime(started);
				TcpBanner? heard = listen ? await ReadBannerAsync(stream, address, settings, total, caller).ConfigureAwait(false) : null;

				return (new TcpAttempt(address, TcpAttemptOutcome.Connected, elapsed, null), heard);
			}
		}
		catch (OperationCanceledException) when (caller.IsCancellationRequested)
		{
			throw;
		}
		catch (OperationCanceledException)
		{
			return (new TcpAttempt(address, TcpAttemptOutcome.TimedOut, _time.GetElapsedTime(started), null), null);
		}
		catch (SocketException ex)
		{
			return (TcpOutcomes.Failure(address, ex, _time.GetElapsedTime(started)), null);
		}
	}

	/// <summary>
	/// Listens on a connection that was just made. A server that speaks first does so at once, so the first bytes are waited for as long as the banner time and what
	/// follows only for a moment: enough for a greeting of several lines that arrives in several packets.
	/// </summary>
	private static async Task<TcpBanner> ReadBannerAsync(Stream stream, IPAddress address, TcpCheckOptions settings, CancellationToken total, CancellationToken caller)
	{
		byte[] buffer = new byte[settings.MaxBannerBytes];
		int length = 0;
		bool closed = false;

		try
		{
			while (length < buffer.Length)
			{
				using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(total);
				limit.CancelAfter(length is 0 ? settings.BannerTimeout : QuietTime);

				int read;

				try
				{
					read = await stream.ReadAsync(buffer.AsMemory(length), limit.Token).ConfigureAwait(false);
				}
				catch (OperationCanceledException) when (!caller.IsCancellationRequested)
				{
					break;
				}

				if (read is 0)
				{
					closed = true;

					break;
				}

				length += read;
			}
		}
		catch (Exception ex) when (ex is IOException or SocketException)
		{
			closed = true;
		}

		caller.ThrowIfCancellationRequested();

		if (length is 0)
			return new TcpBanner(closed ? TcpBannerOutcome.ClosedByServer : TcpBannerOutcome.NotSent, [], false, address);

		return new TcpBanner(TcpBannerOutcome.Received, ToolText.SanitizeLines(buffer.AsSpan(0, length), MaxBannerLines, MaxBannerLineLength), length == buffer.Length, address);
	}
}
