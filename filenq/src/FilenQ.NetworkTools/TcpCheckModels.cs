// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using System.Net;

namespace FilenQ.NetworkTools;

/// <summary>How the attempt to connect to one address ended.</summary>
public enum TcpAttemptOutcome
{
	/// <summary>The connection was made and closed again.</summary>
	Connected = 0,

	/// <summary>The address answered that nothing listens on the port (or a firewall said so).</summary>
	Refused,

	/// <summary>Nothing answered in the time that was given.</summary>
	TimedOut,

	/// <summary>No route leads to the address from this computer, or the network is down.</summary>
	Unreachable,

	/// <summary>The attempt failed in another way; <see cref="TcpAttempt.Detail"/> says how.</summary>
	Failed,

	/// <summary>The time for the whole check was used up before this address was tried.</summary>
	NotTried,
}

/// <summary>What happened when the first connection that was made was listened to for a greeting.</summary>
public enum TcpBannerOutcome
{
	/// <summary>Nobody asked for a banner, or no connection was made.</summary>
	NotRequested = 0,

	/// <summary>The server sent text before the tool said anything.</summary>
	Received,

	/// <summary>The server sent nothing in the time that was given: it may wait for the client to speak first, as web servers do.</summary>
	NotSent,

	/// <summary>The server closed the connection (or reset it) without sending anything.</summary>
	ClosedByServer,
}

/// <summary>The connection to one address.</summary>
/// <param name="Address">The address that was tried.</param>
/// <param name="Outcome">How it ended.</param>
/// <param name="Elapsed">How long it took to connect or to fail; zero for an address that was not tried.</param>
/// <param name="Detail">Words from the system for a failure that has no outcome of its own (the name of the socket error), or the reason an address was not tried; never text that a server sent.</param>
public sealed record TcpAttempt(IPAddress Address, TcpAttemptOutcome Outcome, TimeSpan Elapsed, string? Detail);

/// <summary>What the server sent when the connection was made.</summary>
/// <param name="Outcome">Whether anything was sent.</param>
/// <param name="Lines">The lines that were sent, made safe to show (<see cref="ToolText"/>): at most <see cref="TcpChecker.MaxBannerLines"/> lines, each at most <see cref="TcpChecker.MaxBannerLineLength"/> characters.</param>
/// <param name="Truncated">True when the server had sent more than the limit that was asked for and the rest was not read.</param>
/// <param name="Address">The address of the connection that was listened to.</param>
public sealed record TcpBanner(TcpBannerOutcome Outcome, IReadOnlyList<string> Lines, bool Truncated, IPAddress? Address);

/// <summary>What a check of a TCP port may do and how long it may take.</summary>
public sealed record TcpCheckOptions
{
	/// <summary>The longest any time limit may be.</summary>
	public static readonly TimeSpan MaxTimeout = TimeSpan.FromMinutes(5);

	/// <summary>The most addresses that are tried for one name.</summary>
	public const int MaxAddressesLimit = 32;

	/// <summary>The most bytes of a banner that may be asked for.</summary>
	public const int MaxBannerBytesLimit = 4096;

	/// <summary>How long the system's resolver may take to answer.</summary>
	public TimeSpan ResolveTimeout { get; init; } = TimeSpan.FromSeconds(5);

	/// <summary>How long one connection may take to be made.</summary>
	public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(5);

	/// <summary>How long the whole check may take: addresses that are left when it is used up are not tried.</summary>
	public TimeSpan TotalTimeout { get; init; } = TimeSpan.FromSeconds(30);

	/// <summary>How many of the addresses of a name are tried; the rest are ignored.</summary>
	public int MaxAddresses { get; init; } = 8;

	/// <summary>Listen for a greeting on the first connection that is made. The tool sends nothing either way.</summary>
	public bool ReadBanner { get; init; }

	/// <summary>How long to wait for the first bytes of a banner.</summary>
	public TimeSpan BannerTimeout { get; init; } = TimeSpan.FromSeconds(2);

	/// <summary>How many bytes of a banner are read.</summary>
	public int MaxBannerBytes { get; init; } = 512;

	internal void Validate()
	{
		CheckTimeout(ResolveTimeout, nameof(ResolveTimeout));
		CheckTimeout(ConnectTimeout, nameof(ConnectTimeout));
		CheckTimeout(TotalTimeout, nameof(TotalTimeout));
		CheckTimeout(BannerTimeout, nameof(BannerTimeout));

		if (MaxAddresses is < 1 or > MaxAddressesLimit)
			throw new ArgumentOutOfRangeException(nameof(MaxAddresses), MaxAddresses, $"The number of addresses must be from 1 to {MaxAddressesLimit.ToString(CultureInfo.InvariantCulture)}.");

		if (MaxBannerBytes is < 1 or > MaxBannerBytesLimit)
			throw new ArgumentOutOfRangeException(nameof(MaxBannerBytes), MaxBannerBytes, $"The size of a banner must be from 1 to {MaxBannerBytesLimit.ToString(CultureInfo.InvariantCulture)} bytes.");
	}

	private static void CheckTimeout(TimeSpan value, string name)
	{
		if (value <= TimeSpan.Zero || value > MaxTimeout)
			throw new ArgumentOutOfRangeException(name, value, "A time limit must be longer than zero and at most five minutes.");
	}
}

/// <summary>What a check of a TCP port found.</summary>
/// <param name="Target">What was checked.</param>
/// <param name="Resolution">What became of the name; <see cref="NameResolution.NotNeeded"/> for an address.</param>
/// <param name="ResolveElapsed">How long the lookup took; zero for an address.</param>
/// <param name="Addresses">The addresses that were to be tried, in the order the system gave them, at most <see cref="TcpCheckOptions.MaxAddresses"/>.</param>
/// <param name="Attempts">One entry for every address, in the same order.</param>
/// <param name="Banner">What the first connection said, or <see cref="TcpBannerOutcome.NotRequested"/>.</param>
public sealed record TcpCheckResult(NetworkTarget Target, NameResolution Resolution, TimeSpan ResolveElapsed, IReadOnlyList<IPAddress> Addresses, IReadOnlyList<TcpAttempt> Attempts, TcpBanner Banner)
{
	/// <summary>True when at least one address accepted a connection.</summary>
	public bool Reachable => Attempts.Any(static attempt => attempt.Outcome is TcpAttemptOutcome.Connected);
}
