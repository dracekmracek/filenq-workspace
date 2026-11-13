// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text.Json;
using FilenQ.Profiles.Secrets;

namespace FilenQ.Profiles.Tests;

[TestClass]
public sealed class SecretRefTests
{
	private const string ProfileHex = "00000001000000000000000000000000";
	private const string EndpointHex = "00000002000000000000000000000000";

	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	public void The_key_names_owner_endpoint_and_purpose_and_nothing_else()
	{
		Assert.AreEqual($"filenq/{ProfileHex}/{EndpointHex}/password", new SecretRef(Samples.Id(1), Samples.Id(2), SecretPurpose.Password).Key);
		Assert.AreEqual($"filenq/{ProfileHex}/{EndpointHex}/key-passphrase", new SecretRef(Samples.Id(1), Samples.Id(2), SecretPurpose.KeyPassphrase).Key);
		Assert.AreEqual($"filenq/{ProfileHex}/{EndpointHex}/password", new SecretRef(Samples.Id(1), Samples.Id(2), SecretPurpose.Password).ToString());
	}

	[TestMethod]
	[DataRow(SecretPurpose.Password)]
	[DataRow(SecretPurpose.KeyPassphrase)]
	public void A_key_parses_back_to_the_same_reference(SecretPurpose purpose)
	{
		SecretRef original = new(Samples.Id(7), Samples.Id(9), purpose);

		Assert.IsTrue(SecretRef.TryParse(original.Key, out SecretRef parsed));
		Assert.AreEqual(original, parsed);
	}

	[TestMethod]
	[DataRow(null)]
	[DataRow("")]
	[DataRow("filenq/")]
	[DataRow("other/00000001000000000000000000000000/00000002000000000000000000000000/password")]
	[DataRow("filenq/00000001000000000000000000000000/00000002000000000000000000000000")]
	[DataRow("filenq/00000001000000000000000000000000/00000002000000000000000000000000/password/extra")]
	[DataRow("filenq/00000001000000000000000000000000/00000002000000000000000000000000/token")]
	[DataRow("filenq/00000001000000000000000000000000/00000002000000000000000000000000/Password")]
	[DataRow("filenq/0000000100000000000000000000000/00000002000000000000000000000000/password")]
	[DataRow("filenq/0000000A000000000000000000000000/00000002000000000000000000000000/password")]
	[DataRow("filenq/00000001-0000-0000-0000-000000000000/00000002000000000000000000000000/password")]
	[DataRow("filenq/00000000000000000000000000000000/00000002000000000000000000000000/password")]
	[DataRow("filenq/00000001000000000000000000000000/00000000000000000000000000000000/password")]
	[DataRow(" filenq/00000001000000000000000000000000/00000002000000000000000000000000/password")]
	public void Text_that_is_not_exactly_a_canonical_key_is_refused(string? text)
	{
		Assert.IsFalse(SecretRef.TryParse(text, out SecretRef reference));
		Assert.AreEqual(default, reference);
	}

	[TestMethod]
	public void A_reference_is_written_to_json_as_its_key_and_read_back()
	{
		SecretRef original = new(Samples.Id(1), Samples.Id(2), SecretPurpose.KeyPassphrase);

		string json = JsonSerializer.Serialize(original);

		Assert.AreEqual($"\"filenq/{ProfileHex}/{EndpointHex}/key-passphrase\"", json);
		Assert.AreEqual(original, JsonSerializer.Deserialize<SecretRef>(json));
	}

	[TestMethod]
	[DataRow("\"not a key\"")]
	[DataRow("\"\"")]
	[DataRow("null")]
	[DataRow("12")]
	[DataRow("{}")]
	public void Json_that_is_not_a_key_is_refused(string json)
	{
		Assert.ThrowsExactly<JsonException>(() => JsonSerializer.Deserialize<SecretRef>(json));
	}

	[TestMethod]
	public void An_empty_reference_cannot_be_written()
	{
		Assert.IsTrue(default(SecretRef).IsEmpty);
		Assert.ThrowsExactly<JsonException>(() => JsonSerializer.Serialize(default(SecretRef)));
	}

	[TestMethod]
	public async Task The_in_memory_store_sets_gets_overwrites_and_deletes()
	{
		InMemorySecretStore store = new();
		SecretRef first = new(Samples.Id(1), Samples.Id(2), SecretPurpose.Password);
		SecretRef second = new(Samples.Id(1), Samples.Id(2), SecretPurpose.KeyPassphrase);

		Assert.IsNull(await store.GetAsync(first, TestContext.CancellationToken));

		await store.SetAsync(first, "one", TestContext.CancellationToken);
		await store.SetAsync(second, "two", TestContext.CancellationToken);
		Assert.AreEqual("one", await store.GetAsync(first, TestContext.CancellationToken));
		Assert.AreEqual("two", await store.GetAsync(second, TestContext.CancellationToken));

		await store.SetAsync(first, "changed", TestContext.CancellationToken);
		Assert.AreEqual("changed", await store.GetAsync(first, TestContext.CancellationToken));
		Assert.AreEqual(2, store.Count);

		Assert.IsTrue(await store.DeleteAsync(first, TestContext.CancellationToken));
		Assert.IsFalse(await store.DeleteAsync(first, TestContext.CancellationToken), "deleting what is not there reports false and is not an error");
		Assert.IsNull(await store.GetAsync(first, TestContext.CancellationToken));
		Assert.AreEqual("two", await store.GetAsync(second, TestContext.CancellationToken), "another purpose of the same endpoint is another secret");
	}

	[TestMethod]
	public async Task The_in_memory_store_refuses_empty_references_and_canceled_calls()
	{
		InMemorySecretStore store = new();

		await Assert.ThrowsAsync<ArgumentException>(async () => await store.SetAsync(default, "x", TestContext.CancellationToken));
		await Assert.ThrowsAsync<ArgumentException>(async () => await store.GetAsync(default, TestContext.CancellationToken));

		using CancellationTokenSource canceled = new();
		await canceled.CancelAsync();
		await Assert.ThrowsAsync<OperationCanceledException>(async () => await store.SetAsync(new SecretRef(Samples.Id(1), Samples.Id(2), SecretPurpose.Password), "x", canceled.Token));
		Assert.AreEqual(0, store.Count);
	}
}
