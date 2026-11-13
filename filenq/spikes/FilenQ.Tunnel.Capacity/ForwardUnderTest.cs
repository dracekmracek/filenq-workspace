// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using FilenQ.TestSupport;

/// <summary>The SSH libraries whose local forward this tool can measure.</summary>
internal enum ForwardLibrary
{
	/// <summary>SSH.NET, used through <c>FilenQ.Connections.SshTunnel</c>, which is what FilenQ would ship today.</summary>
	SshNet,

	/// <summary>Tmds.Ssh, the candidate of <c>docs/KNOWN_LIMITATIONS.md</c>, E8, used directly.</summary>
	Tmds,
}

/// <summary>
/// One local forward from a loopback port to the destination, through a throwaway sshd, started with the library that is
/// being measured. The measurement itself only opens plain TCP connections to <see cref="LocalEndPoint"/>, so every library is
/// measured the same way.
/// </summary>
internal abstract class ForwardUnderTest : IAsyncDisposable
{
	/// <summary>Library name and version, and how it was used.</summary>
	public abstract string Description { get; }

	public abstract IPEndPoint LocalEndPoint { get; }

	/// <summary>The library's own view of the forward, for the line at the end of a run.</summary>
	public abstract string State { get; }

	public static Task<ForwardUnderTest> StartAsync(ForwardLibrary library, SshdFixture sshd, int destinationPort, CancellationToken cancellationToken)
		=> library switch
		{
			ForwardLibrary.SshNet => SshNetForward.StartAsync(sshd, destinationPort, cancellationToken),
			ForwardLibrary.Tmds => TmdsForward.StartAsync(sshd, destinationPort, cancellationToken),
			_ => throw new ArgumentOutOfRangeException(nameof(library), library, "Unknown library."),
		};

	public abstract ValueTask DisposeAsync();
}
