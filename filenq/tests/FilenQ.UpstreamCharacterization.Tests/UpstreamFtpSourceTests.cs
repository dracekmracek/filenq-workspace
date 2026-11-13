// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text.RegularExpressions;

namespace FilenQ.UpstreamCharacterization.Tests;

/// <summary>
/// Tripwires on the adopted upstream sources. <see cref="FtpTlsCharacterizationTests"/> proves what the FTP library does for the
/// way upstream constructs it; these tests prove that upstream still constructs it that way. If one fails after an upstream
/// merge or a dependency bump, the FTP security posture may have changed: re-run the analysis, update docs/SECURITY_MODEL.md and
/// docs/KNOWN_LIMITATIONS.md, then adjust the test. They are read-only and need the upstream tree next to the binaries.
/// </summary>
[TestClass]
public sealed class UpstreamFtpSourceTests
{
	private static readonly string[] ClientFactories =
	[
		"src/Files.App/Utils/Storage/StorageItems/FtpStorageFolder.cs",
		"src/Files.App/Utils/Storage/StorageItems/FtpStorageFile.cs",
	];

	// Any of these in upstream code would mean somebody started to configure encryption or certificate handling.
	private static readonly string[] SecurityConfigurationTokens =
	[
		"EncryptionMode",
		"FtpEncryptionMode",
		"ValidateCertificate",
		"ValidateAnyCertificate",
		"SslProtocols",
		"FtpConfig",
		"DataConnectionEncryption",
	];

	[TestMethod]
	public void The_FluentFTP_version_characterized_here_is_the_one_upstream_pins()
	{
		string upstream = UpstreamSource.PinnedPackageVersion("Directory.Packages.props", "FluentFTP");
		string characterized = UpstreamSource.PinnedPackageVersion("filenq/Directory.Packages.props", "FluentFTP");

		Assert.AreEqual(
			upstream,
			characterized,
			"upstream pins a different FluentFTP than the one characterized: update filenq/Directory.Packages.props, re-run these tests and re-check docs/SECURITY_MODEL.md");
	}

	[TestMethod]
	public void Upstream_builds_its_FTP_client_with_host_credentials_and_port_only()
	{
		foreach (string file in ClientFactories)
		{
			string text = UpstreamSource.ReadText(file);
			Match method = Regex.Match(text, @"AsyncFtpClient\s+GetFtpClient\(\)\s*\{(?<body>[^}]*)\}", RegexOptions.Singleline, TimeSpan.FromSeconds(5));

			Assert.IsTrue(method.Success, $"{file}: GetFtpClient() was not found in the expected shape; upstream changed how it creates its FTP client.");
			string body = Regex.Replace(method.Groups["body"].Value, @"\s+", " ", RegexOptions.None, TimeSpan.FromSeconds(5));
			Assert.Contains("return new(host, credentials, port);", body, $"{file}: the client is no longer created with only host, credentials and port.");
		}
	}

	[TestMethod]
	public void Upstream_never_configures_FTP_encryption_or_certificate_handling_anywhere()
	{
		List<string> offenders = [];
		foreach (string path in UpstreamSource.CSharpFiles("src/Files.App"))
		{
			string text = File.ReadAllText(path);
			foreach (string token in SecurityConfigurationTokens)
			{
				if (text.Contains(token, StringComparison.Ordinal))
				{
					offenders.Add($"{UpstreamSource.RelativeToRoot(path)} mentions {token}");
				}
			}
		}

		Assert.IsEmpty(offenders, $"upstream now touches FTP encryption or certificate settings: {string.Join("; ", offenders)}");
	}

	[TestMethod]
	public void The_URL_scheme_only_selects_the_default_port()
	{
		string helpers = UpstreamSource.ReadText("src/Files.App/Utils/Storage/Helpers/FtpHelpers.cs");

		Assert.Contains("(ushort)990", helpers, "ftps:// is expected to default to port 990 and nothing else");
		Assert.Contains("(ushort)21", helpers, "ftp:// and ftpes:// are expected to default to port 21");
		Assert.DoesNotContain("Encryption", helpers, "FtpHelpers is expected not to translate the scheme into an encryption mode");
	}
}
