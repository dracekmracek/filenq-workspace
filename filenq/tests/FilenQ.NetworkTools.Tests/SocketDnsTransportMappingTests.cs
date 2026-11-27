// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net.Sockets;
using FilenQ.NetworkTools.Dns;

namespace FilenQ.NetworkTools.Tests;

/// <summary>What each error of a socket means for an exchange. A real network cannot be made to produce most of these errors, so the mapping is asked directly.</summary>
[TestClass]
public sealed class SocketDnsTransportMappingTests
{
	[TestMethod]
	[DataRow(SocketError.ConnectionRefused, true, DnsAttemptOutcome.Unreachable)]
	[DataRow(SocketError.ConnectionRefused, false, DnsAttemptOutcome.Unreachable)]
	[DataRow(SocketError.NetworkUnreachable, true, DnsAttemptOutcome.Unreachable)]
	[DataRow(SocketError.NetworkUnreachable, false, DnsAttemptOutcome.Unreachable)]
	[DataRow(SocketError.HostUnreachable, true, DnsAttemptOutcome.Unreachable)]
	[DataRow(SocketError.HostUnreachable, false, DnsAttemptOutcome.Unreachable)]
	[DataRow(SocketError.NetworkDown, true, DnsAttemptOutcome.Unreachable)]
	[DataRow(SocketError.NetworkDown, false, DnsAttemptOutcome.Unreachable)]
	[DataRow(SocketError.HostDown, true, DnsAttemptOutcome.Unreachable)]
	[DataRow(SocketError.HostDown, false, DnsAttemptOutcome.Unreachable)]
	[DataRow(SocketError.ConnectionReset, true, DnsAttemptOutcome.Unreachable)]
	[DataRow(SocketError.ConnectionReset, false, DnsAttemptOutcome.Failed)]
	[DataRow(SocketError.TimedOut, true, DnsAttemptOutcome.TimedOut)]
	[DataRow(SocketError.TimedOut, false, DnsAttemptOutcome.TimedOut)]
	[DataRow(SocketError.AccessDenied, true, DnsAttemptOutcome.Failed)]
	[DataRow(SocketError.AccessDenied, false, DnsAttemptOutcome.Failed)]
	[DataRow(SocketError.ConnectionAborted, false, DnsAttemptOutcome.Failed)]
	[DataRow(SocketError.MessageSize, true, DnsAttemptOutcome.Failed)]
	[DataRow(SocketError.AddressFamilyNotSupported, true, DnsAttemptOutcome.Failed)]
	[DataRow(SocketError.SocketError, false, DnsAttemptOutcome.Failed)]
	public void A_socket_error_ends_the_exchange_with_the_outcome_that_it_means(SocketError error, bool udp, DnsAttemptOutcome expected)
	{
		DnsExchange exchange = SocketDnsTransport.Map(new SocketException((int)error), 3, udp);

		Assert.AreEqual(expected, exchange.Outcome);
		Assert.AreEqual(3, exchange.IgnoredPackets, "The datagrams that were thrown away before the error are still counted.");
		Assert.AreEqual(error.ToString(), exchange.Detail, "The detail is the name of the error and nothing a server sent.");
		Assert.IsNull(exchange.Message);
	}
}
