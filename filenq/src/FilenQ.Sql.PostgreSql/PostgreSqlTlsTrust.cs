// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Security.Cryptography.X509Certificates;

namespace FilenQ.Sql.PostgreSql;

/// <summary>
/// Which certificate authorities may vouch for a server. Every connection verifies the server certificate chain and
/// name; this chooses the trust anchors only. There is deliberately no "trust any certificate" option.
/// </summary>
/// <remarks>
/// <see cref="SystemStore"/> leaves anchor selection to Npgsql, which (for compatibility with libpq) lets the
/// <c>PGSSLROOTCERT</c> environment variable or a <c>~/.postgresql/root.crt</c> file replace the operating system's
/// roots. <see cref="CustomRoots"/> avoids that: when explicit roots are given, nothing from the environment is consulted.
/// </remarks>
public sealed class PostgreSqlTlsTrust
{
	private PostgreSqlTlsTrust(X509Certificate2Collection? roots)
	{
		Roots = roots;
	}

	/// <summary>The roots trusted by the operating system.</summary>
	public static PostgreSqlTlsTrust SystemStore { get; } = new(roots: null);

	internal X509Certificate2Collection? Roots { get; }

	/// <summary>
	/// Trusts exactly the given authorities. Only the public certificate data is kept, so a certificate that was loaded
	/// together with its private key does not retain the key here.
	/// </summary>
	public static PostgreSqlTlsTrust CustomRoots(IEnumerable<X509Certificate2> roots)
	{
		ArgumentNullException.ThrowIfNull(roots);

		X509Certificate2Collection copy = new();
		foreach (X509Certificate2 root in roots)
			copy.Add(X509CertificateLoader.LoadCertificate(root.RawData));

		if (copy.Count is 0)
			throw new ArgumentException("At least one root certificate is required.", nameof(roots));

		return new PostgreSqlTlsTrust(copy);
	}
}
