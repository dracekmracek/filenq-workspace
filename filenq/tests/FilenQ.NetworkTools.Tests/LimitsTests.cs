// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.NetworkTools.Tls;

namespace FilenQ.NetworkTools.Tests;

/// <summary>The numbers that docs/ARCHITECTURE.md and docs/SECURITY_MODEL.md state as the limits of the tools: a change of one is a decision, not a side effect.</summary>
[TestClass]
public sealed class LimitsTests
{
	[TestMethod]
	public void The_limits_are_the_ones_that_the_documentation_names()
	{
		CollectionAssert.AreEqual(
			new[] { 8, 200, 32, 4096, 253, 63, 16, 64, 8 },
			new[]
			{
				TcpChecker.MaxBannerLines,
				TcpChecker.MaxBannerLineLength,
				TcpCheckOptions.MaxAddressesLimit,
				TcpCheckOptions.MaxBannerBytesLimit,
				NetworkTarget.MaxHostLength,
				NetworkTarget.MaxLabelLength,
				TlsInspector.MaxChainLength,
				TlsCertificateInfo.MaxListedNames,
				TlsInspectionOptions.MaxApplicationProtocols,
			});
		Assert.AreEqual(TimeSpan.FromMinutes(5), TcpCheckOptions.MaxTimeout);
		Assert.AreEqual(TimeSpan.FromSeconds(2), TlsInspector.ShutdownTimeout);
		Assert.AreEqual(64, TlsInspector.MaxApplicationProtocolLength);
	}
}
