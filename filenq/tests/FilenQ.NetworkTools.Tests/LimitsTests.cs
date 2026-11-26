// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.NetworkTools.Http;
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
		CollectionAssert.AreEqual(
			new[] { 20, 1 << 20, 64, 100, 1024, 128, 300, 512, 8192, 64, 32 * 1024, 128, 8192, 1 << 20, 8192, 64 * 1024, 8, 64 * 1024 },
			new[]
			{
				HttpProbeOptions.MaxRedirectsLimit,
				HttpProbeOptions.MaxResponseBodyLimit,
				HttpProbe.MaxHexBytes,
				HttpProbe.MaxResponseHeaders,
				HttpProbe.MaxHeaderValueLength,
				HttpProbe.MaxReasonLength,
				HttpProbe.MaxDetailLength,
				HttpProbe.MaxTargetLength,
				HttpUrl.MaxLength,
				HttpFields.MaxRequestHeaders,
				HttpFields.MaxRequestHeaderBytes,
				HttpFields.MaxNameLength,
				HttpFields.MaxValueLength,
				HttpProbeRequest.MaxBodyBytes,
				HttpWire.MaxLineBytes,
				HttpWire.MaxHeadBytes,
				HttpWire.MaxInterimAnswers,
				HttpWire.MaxTrailerBytes,
			});
		Assert.AreEqual("http/1.1", HttpProbe.ApplicationProtocol);
		Assert.AreEqual("FilenQ-Probe/1", HttpWire.DefaultUserAgent);
		Assert.AreEqual(TimeSpan.FromMinutes(5), TcpCheckOptions.MaxTimeout);
		Assert.AreEqual(TimeSpan.FromSeconds(2), TlsInspector.ShutdownTimeout);
		Assert.AreEqual(64, TlsInspector.MaxApplicationProtocolLength);
	}
}
