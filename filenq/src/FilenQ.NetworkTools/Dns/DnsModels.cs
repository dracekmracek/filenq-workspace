// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace FilenQ.NetworkTools.Dns;

/// <summary>What a question asks: the records of one type that a name holds. The class is always <c>IN</c>, the Internet.</summary>
public sealed record DnsQuestion
{
	/// <summary>The class of every question: 1 is <c>IN</c>.</summary>
	public const ushort InternetClass = 1;

	/// <exception cref="ArgumentException"><paramref name="type"/> is a type that cannot be asked for (<see cref="DnsRecordTypes.CanBeAsked"/>).</exception>
	public DnsQuestion(DnsName name, DnsRecordType type)
	{
		ArgumentNullException.ThrowIfNull(name);

		if (!DnsRecordTypes.CanBeAsked(type, out string? reason))
			throw new ArgumentException(reason, nameof(type));

		Name = name;
		Type = type;
	}

	/// <summary>The name that is asked about.</summary>
	public DnsName Name { get; }

	/// <summary>The type of the records that are asked for.</summary>
	public DnsRecordType Type { get; }

	/// <summary>The question that finds the name that an address points to: the <c>PTR</c> records of its reverse name (<see cref="DnsName.ForAddress"/>).</summary>
	public static DnsQuestion Reverse(IPAddress address)
		=> new(DnsName.ForAddress(address), DnsRecordType.PTR);

	/// <summary>The question as a person writes it: the name, then the type.</summary>
	public override string ToString()
		=> $"{Name} {DnsRecordTypes.Name(Type)}";
}

/// <summary>How a query goes over the network.</summary>
public enum DnsTransportMode
{
	/// <summary>UDP first, as every resolver does; when the server says that the answer did not fit (the TC bit), the same question is asked again over TCP.</summary>
	UdpThenTcp = 0,

	/// <summary>Only UDP: an answer that is cut short is returned as it is, with <see cref="DnsOutcome.Truncated"/>.</summary>
	UdpOnly,

	/// <summary>Only TCP.</summary>
	TcpOnly,
}

/// <summary>The kind of connection that one exchange used.</summary>
public enum DnsTransportKind
{
	/// <summary>A datagram each way.</summary>
	Udp = 0,

	/// <summary>A stream, in which every message follows its length.</summary>
	Tcp,
}

/// <summary>How a query ended.</summary>
public enum DnsOutcome
{
	/// <summary>A server answered, with any response code (a name that does not exist is an answer); see <see cref="DnsQueryResult.Response"/>.</summary>
	Answered = 0,

	/// <summary>A server answered over UDP, said that the answer did not fit, and the same question could not be asked again over TCP (or the mode did not allow it); the response is what came over UDP.</summary>
	Truncated,

	/// <summary>No server answered in time.</summary>
	TimedOut,

	/// <summary>No server could be reached: the network is down, there is no route, or nothing listens on the port of the server.</summary>
	Unreachable,

	/// <summary>A server answered with a message that cannot be read, or not with an answer to the question (<see cref="DnsAttempt.Detail"/> says what is wrong with it).</summary>
	Malformed,

	/// <summary>No server was given and the system has none.</summary>
	NoServers,

	/// <summary>The query failed in another way.</summary>
	Failed,
}

/// <summary>How one exchange with a server ended.</summary>
public enum DnsAttemptOutcome
{
	/// <summary>A message came that answers the question.</summary>
	Answered = 0,

	/// <summary>Nothing came in the time that was given.</summary>
	TimedOut,

	/// <summary>The server's port is closed (an answer of the network said so) or the network could not take the message there.</summary>
	Unreachable,

	/// <summary>A message came that cannot be read, or that is not an answer to the question.</summary>
	Malformed,

	/// <summary>The exchange failed in another way.</summary>
	Failed,
}

/// <summary>One exchange with one server.</summary>
/// <param name="Server">The server.</param>
/// <param name="Transport">The kind of connection.</param>
/// <param name="Edns">True when the question carried the EDNS record.</param>
/// <param name="Outcome">How it ended.</param>
/// <param name="Elapsed">How long it took.</param>
/// <param name="IgnoredPackets">How many datagrams came that did not answer the question (another ID, another question, not a response) and were thrown away; always zero over TCP.</param>
/// <param name="Detail">Words from the system for a failure (the name of the socket error), or what is wrong with a message that was refused; never text that a server sent.</param>
public sealed record DnsAttempt(IPEndPoint Server, DnsTransportKind Transport, bool Edns, DnsAttemptOutcome Outcome, TimeSpan Elapsed, int IgnoredPackets, string? Detail);

/// <summary>The flags of the header of a message that a person may care about.</summary>
[Flags]
public enum DnsHeaderBits : ushort
{
	/// <summary>None is set.</summary>
	None = 0,

	/// <summary>The message is a response, not a question.</summary>
	Response = 0x8000,

	/// <summary>The server is an authority for the zone of the name (AA).</summary>
	Authoritative = 0x0400,

	/// <summary>The answer did not fit in the datagram and was cut short (TC).</summary>
	Truncated = 0x0200,

	/// <summary>The question asked the server to look the name up for it (RD); a server copies the bit.</summary>
	RecursionDesired = 0x0100,

	/// <summary>The server is willing to look names up for others (RA).</summary>
	RecursionAvailable = 0x0080,

	/// <summary>The server says that it checked the signatures of the answer (AD). This tool does not check them and takes the server's word for nothing.</summary>
	AuthenticData = 0x0020,

	/// <summary>The question asked the server not to check signatures (CD).</summary>
	CheckingDisabled = 0x0010,
}

/// <summary>The response code of an answer: the four bits of the header and, when the answer has an EDNS record, the eight bits of that record before them.</summary>
public enum DnsResponseCode : ushort
{
	/// <summary>No error (NOERROR).</summary>
	NoError = 0,

	/// <summary>The server could not read the question (FORMERR).</summary>
	FormatError = 1,

	/// <summary>The server failed (SERVFAIL).</summary>
	ServerFailure = 2,

	/// <summary>The name does not exist (NXDOMAIN).</summary>
	NameError = 3,

	/// <summary>The server does not support this kind of question (NOTIMP).</summary>
	NotImplemented = 4,

	/// <summary>The server refuses to answer (REFUSED).</summary>
	Refused = 5,

	/// <summary>A name exists that should not (YXDOMAIN).</summary>
	NameExists = 6,

	/// <summary>A set of records exists that should not (YXRRSET).</summary>
	RecordSetExists = 7,

	/// <summary>A set of records that should exist does not (NXRRSET).</summary>
	RecordSetMissing = 8,

	/// <summary>The server is not an authority for the zone (NOTAUTH).</summary>
	NotAuthoritative = 9,

	/// <summary>The name is not in the zone (NOTZONE).</summary>
	NotInZone = 10,

	/// <summary>The server does not support the version of EDNS that the question had (BADVERS).</summary>
	BadVersion = 16,

	/// <summary>The cookie of the question was not accepted (BADCOOKIE).</summary>
	BadCookie = 23,
}

/// <summary>The names of the response codes.</summary>
public static class DnsResponseCodes
{
	/// <summary>The code as <c>dig</c> writes it in its <c>status</c>: <c>NOERROR</c>, <c>NXDOMAIN</c> and so on, and <c>RCODE</c> and the number for a code that has no name here.</summary>
	public static string Name(DnsResponseCode code)
		=> code switch
		{
			DnsResponseCode.NoError => "NOERROR",
			DnsResponseCode.FormatError => "FORMERR",
			DnsResponseCode.ServerFailure => "SERVFAIL",
			DnsResponseCode.NameError => "NXDOMAIN",
			DnsResponseCode.NotImplemented => "NOTIMP",
			DnsResponseCode.Refused => "REFUSED",
			DnsResponseCode.NameExists => "YXDOMAIN",
			DnsResponseCode.RecordSetExists => "YXRRSET",
			DnsResponseCode.RecordSetMissing => "NXRRSET",
			DnsResponseCode.NotAuthoritative => "NOTAUTH",
			DnsResponseCode.NotInZone => "NOTZONE",
			DnsResponseCode.BadVersion => "BADVERS",
			DnsResponseCode.BadCookie => "BADCOOKIE",
			_ => "RCODE" + ((ushort)code).ToString(CultureInfo.InvariantCulture),
		};
}

/// <summary>The question as a server echoed it in its answer.</summary>
/// <param name="Name">The name, in the form of <see cref="DnsRecord.Name"/>.</param>
/// <param name="Type">The type.</param>
/// <param name="Class">The class.</param>
public sealed record DnsQuestionSection(string Name, DnsRecordType Type, ushort Class);

/// <summary>What the EDNS record of an answer says (RFC 6891).</summary>
/// <param name="UdpPayloadSize">The size of the datagrams that the server can take.</param>
/// <param name="Version">The version of EDNS that the server speaks; 0 is the only one there is.</param>
/// <param name="DnssecOk">The DO bit: the server can take part in DNSSEC.</param>
/// <param name="OptionCodes">The codes of the options that the record carries, in order; their contents are not kept.</param>
public sealed record DnsEdns(ushort UdpPayloadSize, byte Version, bool DnssecOk, IReadOnlyList<ushort> OptionCodes);

/// <summary>What a server answered.</summary>
/// <param name="Id">The ID of the message, which is the one of the question.</param>
/// <param name="Opcode">The opcode; 0 for an answer to a question.</param>
/// <param name="Flags">The flags of the header.</param>
/// <param name="Code">The response code, with the bits that the EDNS record adds.</param>
/// <param name="Question">The question as the server echoed it; <see langword="null"/> when the server echoed none (a server may leave it out of an error).</param>
/// <param name="Answers">The records of the answer section.</param>
/// <param name="Authority">The records of the authority section: the name servers of the zone, or the start of authority that a negative answer carries.</param>
/// <param name="Additional">The records of the additional section, without the EDNS record.</param>
/// <param name="Edns">The EDNS record; <see langword="null"/> when the answer has none.</param>
/// <param name="Size">The size of the message in bytes.</param>
public sealed record DnsResponse(
	ushort Id,
	byte Opcode,
	DnsHeaderBits Flags,
	DnsResponseCode Code,
	DnsQuestionSection? Question,
	IReadOnlyList<DnsRecord> Answers,
	IReadOnlyList<DnsRecord> Authority,
	IReadOnlyList<DnsRecord> Additional,
	DnsEdns? Edns,
	int Size)
{
	/// <summary>True when the answer did not fit and was cut short.</summary>
	public bool IsTruncated => Flags.HasFlag(DnsHeaderBits.Truncated);

	/// <summary>True when the server says that it is an authority for the zone of the name.</summary>
	public bool IsAuthoritative => Flags.HasFlag(DnsHeaderBits.Authoritative);
}

/// <summary>What a query found.</summary>
/// <param name="Question">What was asked.</param>
/// <param name="Outcome">How the query ended.</param>
/// <param name="Response">What a server answered; <see langword="null"/> when none did.</param>
/// <param name="Server">The server that answered; <see langword="null"/> when none did.</param>
/// <param name="Transport">The kind of connection that the answer came over; <see langword="null"/> when none did.</param>
/// <param name="Attempts">Every exchange that was made, in order.</param>
/// <param name="Elapsed">How long the whole query took.</param>
public sealed record DnsQueryResult(
	DnsQuestion Question,
	DnsOutcome Outcome,
	DnsResponse? Response,
	IPEndPoint? Server,
	DnsTransportKind? Transport,
	IReadOnlyList<DnsAttempt> Attempts,
	TimeSpan Elapsed);

/// <summary>What a query may do and how long it may take.</summary>
public sealed record DnsQueryOptions
{
	/// <summary>The longest any time limit may be.</summary>
	public static readonly TimeSpan MaxTimeout = TimeSpan.FromMinutes(5);

	/// <summary>The port of a name server.</summary>
	public const int DefaultPort = 53;

	/// <summary>The most servers of the system that are asked.</summary>
	public const int MaxServersLimit = 8;

	/// <summary>The most times that a question is sent to one server over UDP.</summary>
	public const int MaxAttemptsLimit = 5;

	/// <summary>The smallest size of datagram that a question may say it can take.</summary>
	public const int MinUdpPayloadSize = 512;

	/// <summary>The largest size of datagram that a question may say it can take.</summary>
	public const int MaxUdpPayloadSize = 4096;

	/// <summary>The server to ask. When it is <see langword="null"/> the servers of the system are asked, one after the other, until one answers.</summary>
	public IPEndPoint? Server { get; init; }

	/// <summary>How the question is sent.</summary>
	public DnsTransportMode Mode { get; init; } = DnsTransportMode.UdpThenTcp;

	/// <summary>Ask the server to look the name up for the tool (RD). An authority answers for its own zones either way.</summary>
	public bool RecursionDesired { get; init; } = true;

	/// <summary>Ask the server not to check signatures (CD).</summary>
	public bool CheckingDisabled { get; init; }

	/// <summary>Send the EDNS record, which lets the server answer in more than 512 bytes. A server that does not know EDNS and answers that it cannot read the question is asked again without it.</summary>
	public bool UseEdns { get; init; } = true;

	/// <summary>Set the DO bit, which asks a server to send the records of DNSSEC (the signatures are shown as bytes; they are not checked). It needs <see cref="UseEdns"/>.</summary>
	public bool DnssecOk { get; init; }

	/// <summary>The size of datagram that the question says it can take, from <see cref="MinUdpPayloadSize"/> to <see cref="MaxUdpPayloadSize"/>. 1232 is the size that the operators of resolvers agreed on to avoid fragments.</summary>
	public int UdpPayloadSize { get; init; } = 1232;

	/// <summary>How long one exchange over UDP waits for an answer.</summary>
	public TimeSpan AttemptTimeout { get; init; } = TimeSpan.FromSeconds(3);

	/// <summary>How many times the question is sent to one server over UDP when nothing comes back.</summary>
	public int Attempts { get; init; } = 2;

	/// <summary>How long an exchange over TCP may take: the connection and the answer.</summary>
	public TimeSpan TcpTimeout { get; init; } = TimeSpan.FromSeconds(5);

	/// <summary>How long the whole query may take; what is not done when it is used up is not done.</summary>
	public TimeSpan TotalTimeout { get; init; } = TimeSpan.FromSeconds(20);

	/// <summary>How many of the servers of the system are asked.</summary>
	public int MaxServers { get; init; } = 3;

	internal void Validate()
	{
		if (Server is { } server)
			CheckServer(server);

		CheckTimeout(AttemptTimeout, nameof(AttemptTimeout));
		CheckTimeout(TcpTimeout, nameof(TcpTimeout));
		CheckTimeout(TotalTimeout, nameof(TotalTimeout));

		if (Attempts is < 1 or > MaxAttemptsLimit)
			throw new ArgumentOutOfRangeException(nameof(Attempts), Attempts, $"The number of attempts must be from 1 to {MaxAttemptsLimit.ToString(CultureInfo.InvariantCulture)}.");

		if (MaxServers is < 1 or > MaxServersLimit)
			throw new ArgumentOutOfRangeException(nameof(MaxServers), MaxServers, $"The number of servers must be from 1 to {MaxServersLimit.ToString(CultureInfo.InvariantCulture)}.");

		if (UdpPayloadSize is < MinUdpPayloadSize or > MaxUdpPayloadSize)
			throw new ArgumentOutOfRangeException(nameof(UdpPayloadSize), UdpPayloadSize, $"The size of a datagram must be from {MinUdpPayloadSize.ToString(CultureInfo.InvariantCulture)} to {MaxUdpPayloadSize.ToString(CultureInfo.InvariantCulture)} bytes.");

		if (DnssecOk && !UseEdns)
			throw new ArgumentException("The DO bit travels in the EDNS record, so it needs UseEdns.", nameof(DnssecOk));

		if (!Enum.IsDefined(Mode))
			throw new ArgumentOutOfRangeException(nameof(Mode), Mode, "The mode is not one of the modes of transport.");
	}

	/// <summary>The servers that a query may be sent to: an address of one host. The addresses that no host has (unspecified, broadcast) and those of a group (multicast) are refused, and so is port 0.</summary>
	internal static void CheckServer(IPEndPoint server)
	{
		if (!IsAcceptableServer(server, out string? problem))
			throw new ArgumentException(problem, nameof(server));
	}

	/// <summary>The rule of <see cref="CheckServer"/> as a question, with the sentence that says what is wrong.</summary>
	internal static bool IsAcceptableServer(IPEndPoint server, [NotNullWhen(false)] out string? problem)
	{
		IPAddress address = server.Address;

		problem = null;

		if (server.Port is 0)
		{
			problem = "The port of the server must be a number from 1 to 65535.";

			return false;
		}

		bool unspecified = address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any);
		bool broadcast = address.Equals(IPAddress.Broadcast);
		bool multicast = address.AddressFamily is AddressFamily.InterNetwork ? address.GetAddressBytes()[0] is >= 224 and <= 239 : address.IsIPv6Multicast;

		if (unspecified || broadcast || multicast)
		{
			problem = "The address of the server must be the address of one host: not the unspecified address, not the broadcast address and not a multicast address.";

			return false;
		}

		return true;
	}

	private static void CheckTimeout(TimeSpan value, string name)
	{
		if (value <= TimeSpan.Zero || value > MaxTimeout)
			throw new ArgumentOutOfRangeException(name, value, "A time limit must be longer than zero and at most five minutes.");
	}
}
