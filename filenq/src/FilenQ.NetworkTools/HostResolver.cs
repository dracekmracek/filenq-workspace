// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Net.Sockets;

namespace FilenQ.NetworkTools;

/// <summary>What became of turning the name of a target into addresses.</summary>
public enum NameResolution
{
	/// <summary>The target was an address, so nothing was asked.</summary>
	NotNeeded = 0,

	/// <summary>The name has at least one address.</summary>
	Resolved,

	/// <summary>The name does not exist.</summary>
	NotFound,

	/// <summary>The name exists but has no IPv4 or IPv6 address.</summary>
	NoAddresses,

	/// <summary>The resolver could not be reached or could not answer now; trying again later may work.</summary>
	TemporaryFailure,

	/// <summary>The resolver did not answer in the time that was given.</summary>
	TimedOut,

	/// <summary>The lookup failed in another way.</summary>
	Failed,
}

internal readonly record struct Resolution(NameResolution Outcome, IReadOnlyList<IPAddress> Addresses, string? Detail)
{
	public static Resolution Of(NameResolution outcome, string? detail = null)
		=> new(outcome, [], detail);
}

/// <summary>Turns a name into addresses. It is a seam so that a test can give a name several addresses, or none, without a network.</summary>
internal interface IHostResolver
{
	/// <summary>Looks the name up. It reports the failures that a person uses a tool to find (a name that does not exist, a resolver that does not answer) in the result and throws only when canceled.</summary>
	ValueTask<Resolution> ResolveAsync(string host, CancellationToken cancellationToken);
}

/// <summary>The resolver of the operating system: its search list, its hosts file and its cache, which is what every other program on this computer gets.</summary>
internal sealed class SystemHostResolver : IHostResolver
{
	private readonly Func<string, CancellationToken, ValueTask<IPAddress[]>> _lookup;

	private SystemHostResolver()
		: this(static async (host, token) => await System.Net.Dns.GetHostAddressesAsync(host, token).ConfigureAwait(false))
	{
	}

	/// <summary>Only for a test, which gives the answers of the operating system (and its failures) without a network.</summary>
	internal SystemHostResolver(Func<string, CancellationToken, ValueTask<IPAddress[]>> lookup)
	{
		_lookup = lookup;
	}

	public static SystemHostResolver Instance { get; } = new();

	public async ValueTask<Resolution> ResolveAsync(string host, CancellationToken cancellationToken)
	{
		try
		{
			IPAddress[] found = await _lookup(host, cancellationToken).ConfigureAwait(false);
			IPAddress[] addresses = [.. found.Distinct()];

			return addresses.Length is 0 ? Resolution.Of(NameResolution.NoAddresses) : new Resolution(NameResolution.Resolved, addresses, null);
		}
		catch (SocketException ex)
		{
			NameResolution outcome = ex.SocketErrorCode switch
			{
				SocketError.HostNotFound => NameResolution.NotFound,
				SocketError.NoData => NameResolution.NoAddresses,
				SocketError.TryAgain => NameResolution.TemporaryFailure,
				_ => NameResolution.Failed,
			};

			return Resolution.Of(outcome, ex.SocketErrorCode.ToString());
		}
	}
}
