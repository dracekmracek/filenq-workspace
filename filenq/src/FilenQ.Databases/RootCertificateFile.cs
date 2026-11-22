// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using FilenQ.Sql.PostgreSql;

namespace FilenQ.Databases;

/// <summary>
/// Reads the file with the certificate authority that a database endpoint names, for servers whose certificate is signed by an authority of their own. The file
/// is PEM text with one or more certificates; a private key in it is never read. Only the name of the file appears in a message, never its folder.
/// </summary>
internal static class RootCertificateFile
{
	/// <summary>A file of authorities is a few kilobytes; one that is larger than this is not one.</summary>
	public const int MaxBytes = 1_048_576;

	/// <summary>A bundle of every authority of a company is some dozens at most.</summary>
	public const int MaxCertificates = 32;

	/// <summary>Makes <c>~</c> and environment variables in a path what the person meant.</summary>
	public static string Expand(string path, string userProfile)
	{
		string expanded = path.Trim();

		if (expanded == "~")
			expanded = userProfile;
		else if (expanded.StartsWith("~/", StringComparison.Ordinal) || expanded.StartsWith("~\\", StringComparison.Ordinal))
			expanded = Path.Combine(userProfile, expanded[2..]);

		return Environment.ExpandEnvironmentVariables(expanded);
	}

	/// <exception cref="DatabaseConnectionException">The file cannot be used; <see cref="DatabaseFailureReason.RootCertificateUnusable"/>.</exception>
	public static async Task<PostgreSqlTlsTrust> LoadAsync(string path, CancellationToken cancellationToken)
	{
		string full = Expand(path, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
		string name = Path.GetFileName(full);

		if (!Path.IsPathFullyQualified(full))
			throw Unusable(name, "Give the full path of the file.");

		string text = await ReadTextAsync(full, name, cancellationToken).ConfigureAwait(false);
		X509Certificate2Collection certificates = [];

		try
		{
			certificates.ImportFromPem(text);

			if (certificates.Count == 0)
				throw Unusable(name, "It holds no certificate. A file with a certificate authority is PEM text with lines that read BEGIN CERTIFICATE.");

			if (certificates.Count > MaxCertificates)
				throw Unusable(name, $"It holds more than {MaxCertificates} certificates.");

			// CustomRoots keeps the public data of each; the ones that were parsed here are not needed any longer.
			return PostgreSqlTlsTrust.CustomRoots(certificates.Cast<X509Certificate2>());
		}
		catch (CryptographicException ex)
		{
			throw Unusable(name, "It is not PEM text with certificates.", ex);
		}
		finally
		{
			foreach (X509Certificate2 certificate in certificates)
				certificate.Dispose();
		}
	}

	/// <summary>The text of the file, read as strict UTF-8 and at most <see cref="MaxBytes"/> long.</summary>
	private static async Task<string> ReadTextAsync(string full, string name, CancellationToken cancellationToken)
	{
		try
		{
			// Shared with writers: a program that is saving the file does not make the read fail, and a file that grows while it is read is caught by the bound.
			await using FileStream stream = new(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, useAsync: true);
			byte[] buffer = new byte[MaxBytes + 1];
			int length = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);

			if (length > MaxBytes)
				throw Unusable(name, "It is larger than a file of certificate authorities can be.");

			return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(buffer, 0, length);
		}
		catch (FileNotFoundException ex)
		{
			throw Unusable(name, "The file does not exist.", ex);
		}
		catch (DirectoryNotFoundException ex)
		{
			throw Unusable(name, "The folder of the file does not exist.", ex);
		}
		catch (DecoderFallbackException ex)
		{
			throw Unusable(name, "It is not text.", ex);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or SecurityException)
		{
			throw Unusable(name, "The file cannot be read.", ex);
		}
	}

	private static DatabaseConnectionException Unusable(string name, string why, Exception? inner = null)
		=> new(DatabaseFailureReason.RootCertificateUnusable, $"The file '{name}' with the certificate authority cannot be used. {why}", innerException: inner);
}
