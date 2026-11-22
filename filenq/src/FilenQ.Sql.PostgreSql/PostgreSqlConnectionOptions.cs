// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using Microsoft.Extensions.Logging;

namespace FilenQ.Sql.PostgreSql;

/// <summary>
/// How to reach one PostgreSQL database. TLS with full certificate and name verification is not an option here, it is
/// the only mode. The password is supplied on demand and never becomes part of a connection string.
/// </summary>
public sealed class PostgreSqlConnectionOptions
{
	/// <summary>
	/// The database server's logical name. The server certificate must be valid for this name (TLS verification and SNI
	/// use it), even when TCP is routed elsewhere with <see cref="ConnectEndpoint"/>.
	/// </summary>
	public required string Host { get; init; }

	/// <summary>The server's port, used when <see cref="ConnectEndpoint"/> is not set.</summary>
	public int Port { get; init; } = 5432;

	/// <summary>
	/// Where TCP connections actually go when that differs from <see cref="Host"/>, typically the local end of an SSH
	/// tunnel. TLS is still verified against <see cref="Host"/>, so the tunnel never weakens server verification.
	/// </summary>
	public IPEndPoint? ConnectEndpoint { get; init; }

	/// <summary>
	/// The name or address to dial when it differs from <see cref="Host"/>: a server that is reached by its address, or by a name that its certificate does not list.
	/// The driver resolves a name and tries each address it has, as it does for <see cref="Host"/>. TLS is still verified against <see cref="Host"/>, never against
	/// this. It cannot be given together with <see cref="ConnectEndpoint"/>, which already says where to dial.
	/// </summary>
	public string? ConnectHost { get; init; }

	public required string Database { get; init; }

	public required string UserName { get; init; }

	/// <summary>
	/// Returns the password when the driver needs one. Keep it out of settings files and logs; fetch it from the
	/// operating system's secret store. It is called for each new physical connection.
	/// </summary>
	public required Func<CancellationToken, ValueTask<string>> PasswordProvider { get; init; }

	/// <summary>Which authorities may vouch for the server. Defaults to the operating system's roots.</summary>
	public PostgreSqlTlsTrust TlsTrust { get; init; } = PostgreSqlTlsTrust.SystemStore;

	/// <summary>
	/// Sessions are read-only by default: the server is asked to treat every transaction as read-only. This is a guard
	/// against accidents, not a security boundary, because SQL can switch it off. Enforce real limits with the database
	/// role's privileges. Setting this to <see langword="true"/> also stops the startup option from being sent, which
	/// helps behind connection poolers that reject it.
	/// </summary>
	public bool AllowWrites { get; init; }

	public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(15);

	/// <summary>The value of <see cref="MaxConnections"/> when none is set.</summary>
	public const int DefaultMaxConnections = 4;

	/// <summary>Upper bound on simultaneous physical connections for this session.</summary>
	public int MaxConnections { get; init; } = DefaultMaxConnections;

	/// <summary>
	/// Whether the session keeps one connection of its own for as long as it lives, instead of taking one from the pool for each request and giving it back. What a person
	/// does in a SQL window lives in one server session: a transaction that spans several requests, a <c>SET</c>, a temporary table. A pooled request forgets all of it,
	/// because the next request may run on another connection, and a connection that is given back is reset. Requests of a dedicated session run one at a time, in the
	/// order they come. The cost is a connection that is held while the session is idle, and a session that cannot repair itself: when the connection is lost, so is
	/// the transaction, and <see cref="PostgreSqlSession.IsBroken"/> says so instead of the session quietly connecting again and running the next request outside it.
	/// </summary>
	public bool DedicatedConnection { get; init; }

	public string ApplicationName { get; init; } = "FilenQ";

	public ILogger? Logger { get; init; }

	internal void Validate()
	{
		RequireText(Host, nameof(Host), maxLength: 253);
		RequireText(Database, nameof(Database), maxLength: 255);
		RequireText(UserName, nameof(UserName), maxLength: 255);
		RequireText(ApplicationName, nameof(ApplicationName), maxLength: 63);

		if (Host.Any(char.IsWhiteSpace))
			throw new ArgumentException("The host name must not contain whitespace.", nameof(Host));

		if (ConnectHost is not null)
		{
			RequireText(ConnectHost, nameof(ConnectHost), maxLength: 253);

			if (ConnectHost.Any(char.IsWhiteSpace))
				throw new ArgumentException("The host name must not contain whitespace.", nameof(ConnectHost));

			if (ConnectEndpoint is not null)
				throw new ArgumentException("Where to dial is given twice: by an address and port, and by a host name.", nameof(ConnectHost));
		}

		ArgumentOutOfRangeException.ThrowIfLessThan(Port, 1);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(Port, 65535);
		ArgumentOutOfRangeException.ThrowIfLessThan(MaxConnections, 1);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(MaxConnections, 64);

		if (ConnectTimeout < TimeSpan.FromSeconds(1) || ConnectTimeout > TimeSpan.FromMinutes(5))
			throw new ArgumentOutOfRangeException(nameof(ConnectTimeout), ConnectTimeout, "The connect timeout must be between 1 second and 5 minutes.");

		ArgumentNullException.ThrowIfNull(PasswordProvider);
		ArgumentNullException.ThrowIfNull(TlsTrust);
	}

	/// <summary>Identifies the target without any secret.</summary>
	public override string ToString()
		=> $"{UserName}@{Host}:{Port}/{Database}";

	private static void RequireText(string? value, string name, int maxLength)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(value, name);

		if (value.Length > maxLength)
			throw new ArgumentException($"The value must not be longer than {maxLength} characters.", name);

		if (value.Any(char.IsControl))
			throw new ArgumentException("The value must not contain control characters.", name);
	}
}
