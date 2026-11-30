// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace FilenQ.NetworkTools.Tests;

/// <summary>
/// The TLS server of Windows leaves the intermediates that it was given in the certificate store <c>CertificateAuthority</c> (observed on a hosted runner: the store of the local machine, which
/// the current user sees too), where every later chain finds them. A test server takes them out again when it ends. Only the certificates that a test made are removed, and a store that is
/// missing or that the user may not change is no concern of a test.
/// </summary>
internal static class TestCertificateStores
{
	/// <summary>Removes the certificates from the <c>CertificateAuthority</c> store of the machine and of the user, wherever they are. Does nothing off Windows.</summary>
	public static void RemoveIntermediates(IEnumerable<X509Certificate2>? certificates)
	{
		if (certificates is null || !OperatingSystem.IsWindows())
			return;

		X509Certificate2[] made = [.. certificates];

		foreach (StoreLocation location in new[] { StoreLocation.LocalMachine, StoreLocation.CurrentUser })
		{
			try
			{
				using X509Store store = new(StoreName.CertificateAuthority, location);

				store.Open(OpenFlags.ReadWrite | OpenFlags.OpenExistingOnly);

				foreach (X509Certificate2 certificate in made)
				{
					foreach (X509Certificate2 found in store.Certificates.Find(X509FindType.FindByThumbprint, certificate.Thumbprint, validOnly: false))
					{
						try
						{
							store.Remove(found);
						}
						catch (CryptographicException)
						{
							// The view of this location shows a certificate that lives in the other one; the other pass removes it.
						}
						finally
						{
							found.Dispose();
						}
					}
				}
			}
			catch (CryptographicException)
			{
				// The store is not there, or this user may not write to it.
			}
		}
	}

	/// <summary>Whether a store of the machine or of the user holds a certificate with this thumbprint.</summary>
	public static bool IsInAnyAuthorityStore(X509Certificate2 certificate)
	{
		foreach (StoreLocation location in new[] { StoreLocation.LocalMachine, StoreLocation.CurrentUser })
		{
			try
			{
				using X509Store store = new(StoreName.CertificateAuthority, location);

				store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);

				X509Certificate2Collection found = store.Certificates.Find(X509FindType.FindByThumbprint, certificate.Thumbprint, validOnly: false);
				bool any = found.Count > 0;

				foreach (X509Certificate2 each in found)
					each.Dispose();

				if (any)
					return true;
			}
			catch (CryptographicException)
			{
				// A platform without such a store holds nothing in it.
			}
		}

		return false;
	}
}
