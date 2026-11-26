// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Net.Sockets;

namespace FilenQ.NetworkTools.Tests;

/// <summary>What the resolver of the system makes of the answers (and the failures) of the operating system, which a test gives it without a network.</summary>
[TestClass]
public sealed class SystemHostResolverTests
{
	private static readonly IPAddress A = IPAddress.Parse("192.0.2.1");
	private static readonly IPAddress B = IPAddress.Parse("2001:db8::2");

	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	public async Task The_addresses_are_given_in_the_order_of_the_system_and_each_only_once()
	{
		SystemHostResolver resolver = new((_, _) => ValueTask.FromResult<IPAddress[]>([A, B, A, B, A]));

		Resolution resolution = await resolver.ResolveAsync("host.example", TestContext.CancellationToken);

		Assert.AreEqual(NameResolution.Resolved, resolution.Outcome);
		CollectionAssert.AreEqual(new[] { A, B }, resolution.Addresses.ToArray());
		Assert.IsNull(resolution.Detail);
	}

	[TestMethod]
	public async Task A_name_that_has_no_address_is_a_result_of_its_own()
	{
		Resolution resolution = await new SystemHostResolver((_, _) => ValueTask.FromResult<IPAddress[]>([])).ResolveAsync("host.example", TestContext.CancellationToken);

		Assert.AreEqual(NameResolution.NoAddresses, resolution.Outcome);
		Assert.IsEmpty(resolution.Addresses);
	}

	[TestMethod]
	[DataRow(SocketError.HostNotFound, NameResolution.NotFound)]
	[DataRow(SocketError.NoData, NameResolution.NoAddresses)]
	[DataRow(SocketError.TryAgain, NameResolution.TemporaryFailure)]
	[DataRow(SocketError.NoRecovery, NameResolution.Failed)]
	[DataRow(SocketError.AccessDenied, NameResolution.Failed)]
	[DataRow(SocketError.SocketError, NameResolution.Failed)]
	public async Task A_failure_of_the_lookup_is_a_result_that_names_the_error_of_the_system(SocketError error, NameResolution expected)
	{
		SystemHostResolver resolver = new((_, _) => throw new SocketException((int)error));

		Resolution resolution = await resolver.ResolveAsync("host.example", TestContext.CancellationToken);

		Assert.AreEqual(expected, resolution.Outcome);
		Assert.IsEmpty(resolution.Addresses);
		Assert.AreEqual(error.ToString(), resolution.Detail);
	}

	[TestMethod]
	public async Task The_name_and_the_token_reach_the_lookup_and_a_cancellation_is_not_a_result()
	{
		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		string? asked = null;
		CancellationToken given = default;

		SystemHostResolver resolver = new(async (host, token) =>
		{
			asked = host;
			given = token;
			await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);

			return [];
		});

		ValueTask<Resolution> pending = resolver.ResolveAsync("host.example", cancel.Token);

		await cancel.CancelAsync();
		await Assert.ThrowsAsync<TaskCanceledException>(async () => await pending);

		Assert.AreEqual("host.example", asked);
		Assert.AreEqual(cancel.Token, given);
	}
}
