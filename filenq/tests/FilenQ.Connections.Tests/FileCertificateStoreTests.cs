// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.Certificates;
using FilenQ.Connections.HostKeys;
using FilenQ.TestSupport;

namespace FilenQ.Connections.Tests;

/// <summary>
/// What a file adds to the rules of <see cref="ICertificateStore"/> (which <see cref="FileCertificateStoreContractTests"/> checks): what is trusted survives a restart, a change never
/// leaves half a file, several writers do not lose each other's certificates, and a file that cannot be read is an error and never an empty list.
/// </summary>
[TestClass]
public sealed class FileCertificateStoreTests
{
	private static readonly HostEndpoint Host = new("ftp.example.test", 21);

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	// ---- What a file adds: it survives, and it is the format that is written ----

	[TestMethod]
	public void A_relative_path_is_made_full_when_the_store_is_made()
	{
		FileCertificateStore store = new(Path.Combine("some", "trusted.json"));

		Assert.IsTrue(Path.IsPathFullyQualified(store.FilePath));
		Assert.AreEqual(Path.GetFullPath(Path.Combine("some", "trusted.json")), store.FilePath);
	}

	[TestMethod]
	public void The_path_must_name_a_file()
	{
		_ = Assert.Throws<ArgumentNullException>(() => new FileCertificateStore(null!));
		_ = Assert.Throws<ArgumentException>(() => new FileCertificateStore("  "));
		_ = Assert.Throws<ArgumentException>(() => new FileCertificateStore(string.Empty));
		_ = Assert.Throws<ArgumentException>(() => new FileCertificateStore(Path.Combine("some", "folder") + Path.DirectorySeparatorChar));
	}

	[TestMethod]
	public async Task A_server_that_is_not_known_is_found_without_creating_a_file()
	{
		using TempDirectory directory = new("certificates");
		FileCertificateStore store = new(directory.Combine("trusted.json"));

		Assert.IsNull(await store.FindAsync(Host, Token));
		Assert.IsEmpty(await store.ListAsync(Token));
		Assert.IsEmpty(Directory.GetFileSystemEntries(directory.Path), "reading must not create anything");
	}

	[TestMethod]
	public async Task Trusted_certificates_survive_a_new_store_and_keep_their_times_in_utc()
	{
		using TempDirectory directory = new("certificates");
		HostEndpoint other = new("[2001:db8::1]", 2121);
		DateTimeOffset added = new DateTimeOffset(2026, 11, 20, 23, 30, 0, TimeSpan.FromHours(2)).AddTicks(1234567);
		DateTimeOffset notAfter = new(2027, 5, 1, 8, 0, 0, TimeSpan.FromHours(-7));
		TrustedCertificate certificate = new(other, TestCertificateData.Fingerprint(7), "CN=P\u0159\u00EDklad, O=\u4F8B", notAfter, added);

		await new FileCertificateStore(directory.Combine("trusted.json")).AddAsync(certificate, Token);

		string json = await File.ReadAllTextAsync(directory.Combine("trusted.json"), Token);
		Assert.Contains("21:30:00.1234567+00:00", json, StringComparison.Ordinal, "the file holds UTC, whatever offset the caller had");
		Assert.Contains("2027-05-01T15:00:00+00:00", json, StringComparison.Ordinal);
		Assert.DoesNotContain("+02:00", json, StringComparison.Ordinal);
		Assert.DoesNotContain("-07:00", json, StringComparison.Ordinal);

		TrustedCertificate? found = await new FileCertificateStore(directory.Combine("trusted.json")).FindAsync(other, Token);

		Assert.AreEqual(certificate, found);
		Assert.AreEqual("CN=P\u0159\u00EDklad, O=\u4F8B", found!.Subject);
		Assert.AreEqual(added.UtcTicks, found.AddedAtUtc.UtcTicks, "to the tick");
		Assert.AreEqual(notAfter.UtcTicks, found.NotAfterUtc.UtcTicks);
		Assert.AreEqual(TimeSpan.Zero, found.AddedAtUtc.Offset, "stored in UTC");
	}

	[TestMethod]
	public async Task The_file_is_json_of_version_one_that_a_person_can_read()
	{
		using TempDirectory directory = new("certificates");
		FileCertificateStore store = new(directory.Combine("trusted.json"));

		// A plus and a slash, which a person compares with what the server shows and which must not be written as escapes.
		string fingerprint = "SHA256:ab+/" + new string('Q', 39);

		await store.AddAsync(
			new TrustedCertificate(new HostEndpoint("FTP.Example.com", 2121), fingerprint, "CN=ftp.example.com, O=\"Example, Inc.\"", new DateTimeOffset(2027, 1, 2, 3, 4, 5, TimeSpan.Zero), new DateTimeOffset(2026, 11, 20, 10, 11, 12, TimeSpan.Zero)),
			Token);

		string json = await File.ReadAllTextAsync(store.FilePath, Token);

		Assert.AreEqual(
			$$"""
			{
			  "version": 1,
			  "certificates": [
			    {
			      "host": "ftp.example.com",
			      "port": 2121,
			      "fingerprint": "{{fingerprint}}",
			      "subject": "CN=ftp.example.com, O=\"Example, Inc.\"",
			      "notAfterUtc": "2027-01-02T03:04:05+00:00",
			      "addedUtc": "2026-11-20T10:11:12+00:00"
			    }
			  ]
			}
			""".ReplaceLineEndings("\n"),
			json.ReplaceLineEndings("\n"));
	}

	[TestMethod]
	public async Task A_file_in_the_documented_format_is_read_whoever_wrote_it()
	{
		using TempDirectory directory = new("certificates");
		string path = directory.Combine("trusted.json");
		await File.WriteAllTextAsync(
			path,
			$$"""
			{"version":1,"certificates":[
			  {"host":"B.Example.","port":21,"fingerprint":"{{TestCertificateData.Fingerprint(2)}}","subject":"","notAfterUtc":"2027-01-02T03:04:05.5+01:00","addedUtc":"2026-01-02T03:04:05.5+01:00"}
			]}
			""",
			Token);
		FileCertificateStore store = new(path);

		IReadOnlyList<TrustedCertificate> listed = await store.ListAsync(Token);

		Assert.HasCount(1, listed);
		Assert.AreEqual(new HostEndpoint("b.example", 21), listed[0].Host, "the name is read as it is always written");
		Assert.AreEqual(TestCertificateData.Fingerprint(2), listed[0].FingerprintSha256);
		Assert.AreEqual(string.Empty, listed[0].Subject);
		Assert.AreEqual(new DateTimeOffset(2026, 1, 2, 2, 4, 5, 500, TimeSpan.Zero), listed[0].AddedAtUtc);
		Assert.AreEqual(new DateTimeOffset(2027, 1, 2, 2, 4, 5, 500, TimeSpan.Zero), listed[0].NotAfterUtc);
		Assert.AreEqual(TimeSpan.Zero, listed[0].AddedAtUtc.Offset, "a time written with another offset is read as UTC");
	}

	[TestMethod]
	public async Task The_list_is_in_order_of_host_and_port_whatever_order_the_file_has()
	{
		using TempDirectory directory = new("certificates");
		string path = directory.Combine("trusted.json");
		string Entry(string host, int port, int seed)
			=> $$"""{"host":"{{host}}","port":{{port}},"fingerprint":"{{TestCertificateData.Fingerprint(seed)}}","subject":"","notAfterUtc":"2027-01-02T03:04:05+00:00","addedUtc":"2026-01-02T03:04:05+00:00"}""";

		await File.WriteAllTextAsync(path, $$"""{"version":1,"certificates":[{{Entry("b.example", 21, 1)}},{{Entry("a.example", 2121, 2)}},{{Entry("a.example", 21, 3)}}]}""", Token);

		CollectionAssert.AreEqual(
			new[] { "a.example:21", "a.example:2121", "b.example:21" },
			(await new FileCertificateStore(path).ListAsync(Token)).Select(certificate => $"{certificate.Host.Host}:{certificate.Host.Port}").ToArray());
	}

	[TestMethod]
	public async Task The_first_change_creates_the_folders_the_file_and_its_lock_and_nothing_else()
	{
		using TempDirectory directory = new("certificates");
		string path = Path.Combine(directory.Path, "a", "b", "trusted.json");

		await new FileCertificateStore(path).AddAsync(TestCertificateData.Trusted(Host), Token);

		CollectionAssert.AreEquivalent(
			new[] { "trusted.json", "trusted.json.lock" },
			Directory.GetFileSystemEntries(Path.GetDirectoryName(path)!).Select(Path.GetFileName).ToArray(),
			"no temporary file and no backup of nothing");
	}

	[TestMethod]
	public async Task The_list_before_the_last_change_is_kept_as_a_backup()
	{
		using TempDirectory directory = new("certificates");
		FileCertificateStore store = new(directory.Combine("trusted.json"));
		await store.AddAsync(TestCertificateData.Trusted(Host, 1), Token);
		byte[] afterFirst = await File.ReadAllBytesAsync(store.FilePath, Token);

		await store.AddAsync(TestCertificateData.Trusted(new HostEndpoint("other.example", 21), 2), Token);
		byte[] afterSecond = await File.ReadAllBytesAsync(store.FilePath, Token);

		CollectionAssert.AreEqual(afterFirst, await File.ReadAllBytesAsync(store.FilePath + ".bak", Token));
		CollectionAssert.AreNotEqual(afterFirst, afterSecond);
		Assert.HasCount(1, await new FileCertificateStore(store.FilePath + ".bak").ListAsync(Token), "the backup is a file that reads like the original");

		await store.AddAsync(TestCertificateData.Trusted(new HostEndpoint("third.example", 21), 3), Token);

		CollectionAssert.AreEqual(afterSecond, await File.ReadAllBytesAsync(store.FilePath + ".bak", Token), "a backup that is there is replaced by the list before the next change");
	}

	[TestMethod]
	public async Task A_change_that_changes_nothing_does_not_touch_the_file()
	{
		using TempDirectory directory = new("certificates");
		FileCertificateStore store = new(directory.Combine("trusted.json"));
		await store.AddAsync(TestCertificateData.Trusted(Host, 1), Token);
		byte[] before = await File.ReadAllBytesAsync(store.FilePath, Token);
		DateTime modified = File.GetLastWriteTimeUtc(store.FilePath);
		await Task.Delay(50, Token);

		await store.AddAsync(TestCertificateData.Trusted(Host, 1), Token);
		Assert.IsFalse(await store.RemoveHostAsync(new HostEndpoint("unknown.example", 21), Token));

		CollectionAssert.AreEqual(before, await File.ReadAllBytesAsync(store.FilePath, Token));
		Assert.AreEqual(modified, File.GetLastWriteTimeUtc(store.FilePath));
		Assert.IsFalse(File.Exists(store.FilePath + ".bak"), "no change, no backup");
	}

	[TestMethod]
	public async Task A_conflict_does_not_touch_the_file()
	{
		using TempDirectory directory = new("certificates");
		FileCertificateStore store = new(directory.Combine("trusted.json"));
		await store.AddAsync(TestCertificateData.Trusted(Host, 1), Token);
		byte[] before = await File.ReadAllBytesAsync(store.FilePath, Token);

		_ = await Assert.ThrowsAsync<CertificateConflictException>(async () => await store.AddAsync(TestCertificateData.Trusted(Host, 2), Token));

		CollectionAssert.AreEqual(before, await File.ReadAllBytesAsync(store.FilePath, Token));
		Assert.IsFalse(File.Exists(store.FilePath + ".bak"));
	}

	[TestMethod]
	public async Task Reading_never_writes()
	{
		using TempDirectory directory = new("certificates");
		FileCertificateStore store = new(directory.Combine("trusted.json"));
		await store.AddAsync(TestCertificateData.Trusted(Host, 1), Token);
		byte[] before = await File.ReadAllBytesAsync(store.FilePath, Token);
		DateTime modified = File.GetLastWriteTimeUtc(store.FilePath);
		await Task.Delay(50, Token);

		_ = await store.FindAsync(Host, Token);
		_ = await store.ListAsync(Token);

		CollectionAssert.AreEqual(before, await File.ReadAllBytesAsync(store.FilePath, Token));
		Assert.AreEqual(modified, File.GetLastWriteTimeUtc(store.FilePath));
	}

	[TestMethod]
	public async Task Two_stores_on_one_file_see_each_others_changes_at_once()
	{
		using TempDirectory directory = new("certificates");
		FileCertificateStore first = new(directory.Combine("trusted.json"));
		FileCertificateStore second = new(directory.Combine("trusted.json"));

		await first.AddAsync(TestCertificateData.Trusted(Host, 1), Token);
		Assert.IsNotNull(await second.FindAsync(Host, Token));

		Assert.IsTrue(await second.RemoveHostAsync(Host, Token));
		Assert.IsNull(await first.FindAsync(Host, Token));

		await second.AddAsync(TestCertificateData.Trusted(Host, 2), Token);
		_ = await Assert.ThrowsAsync<CertificateConflictException>(async () => await first.AddAsync(TestCertificateData.Trusted(Host, 3), Token));
	}

	[TestMethod]
	public async Task The_file_is_the_same_whatever_order_the_certificates_came_in()
	{
		using TempDirectory directory = new("certificates");
		TrustedCertificate[] certificates =
		[
			TestCertificateData.Trusted(new HostEndpoint("b.example", 21), 1),
			TestCertificateData.Trusted(new HostEndpoint("a.example", 2121), 2),
			TestCertificateData.Trusted(new HostEndpoint("a.example", 21), 3),
		];
		FileCertificateStore forward = new(directory.Combine("forward.json"));
		FileCertificateStore backward = new(directory.Combine("backward.json"));

		foreach (TrustedCertificate certificate in certificates)
			await forward.AddAsync(certificate, Token);

		foreach (TrustedCertificate certificate in certificates.Reverse())
			await backward.AddAsync(certificate, Token);

		Assert.AreEqual(await File.ReadAllTextAsync(forward.FilePath, Token), await File.ReadAllTextAsync(backward.FilePath, Token));
	}

	[TestMethod]
	public async Task Many_changes_leave_no_temporary_files()
	{
		using TempDirectory directory = new("certificates");
		FileCertificateStore store = new(directory.Combine("trusted.json"));

		for (int i = 0; i < 40; i++)
			await store.AddAsync(TestCertificateData.Trusted(new HostEndpoint($"h{i}.example", 21), i), Token);

		CollectionAssert.AreEquivalent(
			new[] { "trusted.json", "trusted.json.bak", "trusted.json.lock" },
			Directory.GetFileSystemEntries(directory.Path).Select(Path.GetFileName).ToArray());
	}

	// ---- A failed change leaves the file as it was ----

	[TestMethod]
	public async Task A_crash_before_the_replacement_leaves_the_file_as_it_was_and_no_temporary_file_behind()
	{
		using TempDirectory directory = new("certificates");
		FileCertificateStore store = new(directory.Combine("trusted.json"));
		await store.AddAsync(TestCertificateData.Trusted(Host, 1), Token);
		byte[] before = await File.ReadAllBytesAsync(store.FilePath, Token);
		HostEndpoint other = new("other.example", 21);
		store.BeforeReplace = () => throw new IOException("the power went out");

		IOException failure = await Assert.ThrowsAsync<IOException>(async () => await store.AddAsync(TestCertificateData.Trusted(other, 2), Token));

		Assert.AreEqual("the power went out", failure.Message);
		CollectionAssert.AreEqual(before, await File.ReadAllBytesAsync(store.FilePath, Token));
		CollectionAssert.AreEquivalent(
			new[] { "trusted.json", "trusted.json.lock" },
			Directory.GetFileSystemEntries(directory.Path).Select(Path.GetFileName).ToArray());
		Assert.IsNull(await store.FindAsync(other, Token));

		store.BeforeReplace = null;
		await store.AddAsync(TestCertificateData.Trusted(other, 2), Token);
		Assert.IsNotNull(await store.FindAsync(other, Token), "and the next change works");
	}

	[TestMethod]
	public async Task A_failed_first_change_leaves_no_file_at_all()
	{
		using TempDirectory directory = new("certificates");
		FileCertificateStore store = new(directory.Combine("trusted.json")) { BeforeReplace = () => throw new IOException("the disk is full") };

		_ = await Assert.ThrowsAsync<IOException>(async () => await store.AddAsync(TestCertificateData.Trusted(Host, 1), Token));

		Assert.IsFalse(File.Exists(store.FilePath));
		Assert.IsNull(await store.FindAsync(Host, Token));
	}

	[TestMethod]
	public async Task A_place_that_is_a_folder_is_an_error_and_not_an_empty_list()
	{
		using TempDirectory directory = new("certificates");
		string path = directory.Combine("trusted.json");
		_ = Directory.CreateDirectory(path);
		FileCertificateStore store = new(path);

		_ = await Assert.ThrowsAsync<UnauthorizedAccessException>(async () => await store.FindAsync(Host, Token));
		_ = await Assert.ThrowsAsync<UnauthorizedAccessException>(async () => await store.AddAsync(TestCertificateData.Trusted(Host, 1), Token));

		Assert.IsEmpty(Directory.GetFileSystemEntries(path));
	}

	// ---- A file that cannot be read is an error, never an empty list ----

	[TestMethod]
	[DataRow("not json at all")]
	[DataRow("")]
	[DataRow("   \n")]
	[DataRow("[]")]
	[DataRow("null")]
	[DataRow("{}")]
	[DataRow("{\"version\": 1}")]
	[DataRow("{\"version\": 1, \"certificates\": {}}")]
	[DataRow("{\"version\": 1, \"certificates\": null}")]
	[DataRow("{\"version\": 1, \"certificates\": [], \"extra\": true}")]
	[DataRow("{\"version\": 1, \"certificates\": [], \"\\ud800\": true}")]
	[DataRow("{\"\\udc00\": 1, \"version\": 1, \"certificates\": []}")]
	[DataRow("{\"version\": 1, \"certificates\": [{\"\\ud83d\": 1}]}")]
	[DataRow("{\"version\": 1, \"certificates\": [{\"host\": \"\\ud800\", \"port\": 21}]}")]
	[DataRow("{\"version\": 1, \"certificates\": [],}")]
	[DataRow("{\"version\": 1, /* comment */ \"certificates\": []}")]
	[DataRow("{\"version\": 0, \"certificates\": []}")]
	[DataRow("{\"version\": -3, \"certificates\": []}")]
	[DataRow("{\"version\": \"1\", \"certificates\": []}")]
	[DataRow("{\"version\": 1.5, \"certificates\": []}")]
	[DataRow("{\"version\": 1, \"hosts\": []}")]
	[DataRow("{\"version\": 1, \"certificates\": [{\"host\": \"a.example\", \"port\": 21}]}")]
	[DataRow("{\"version\": 1, \"certificates\": [{\"host\": null, \"port\": 21, \"fingerprint\": \"SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\", \"subject\": \"\", \"notAfterUtc\": \"2027-01-01T00:00:00+00:00\", \"addedUtc\": \"2026-01-01T00:00:00+00:00\"}]}")]
	[DataRow("{\"version\": 1, \"certificates\": [{\"host\": \"\", \"port\": 21, \"fingerprint\": \"SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\", \"subject\": \"\", \"notAfterUtc\": \"2027-01-01T00:00:00+00:00\", \"addedUtc\": \"2026-01-01T00:00:00+00:00\"}]}")]
	[DataRow("{\"version\": 1, \"certificates\": [{\"host\": \"a.example\", \"port\": 0, \"fingerprint\": \"SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\", \"subject\": \"\", \"notAfterUtc\": \"2027-01-01T00:00:00+00:00\", \"addedUtc\": \"2026-01-01T00:00:00+00:00\"}]}")]
	[DataRow("{\"version\": 1, \"certificates\": [{\"host\": \"a.example\", \"port\": 65536, \"fingerprint\": \"SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\", \"subject\": \"\", \"notAfterUtc\": \"2027-01-01T00:00:00+00:00\", \"addedUtc\": \"2026-01-01T00:00:00+00:00\"}]}")]
	[DataRow("{\"version\": 1, \"certificates\": [{\"host\": \"a.example\", \"port\": \"21\", \"fingerprint\": \"SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\", \"subject\": \"\", \"notAfterUtc\": \"2027-01-01T00:00:00+00:00\", \"addedUtc\": \"2026-01-01T00:00:00+00:00\"}]}")]
	[DataRow("{\"version\": 1, \"certificates\": [{\"host\": \"a.example\", \"port\": 21, \"fingerprint\": null, \"subject\": \"\", \"notAfterUtc\": \"2027-01-01T00:00:00+00:00\", \"addedUtc\": \"2026-01-01T00:00:00+00:00\"}]}")]
	[DataRow("{\"version\": 1, \"certificates\": [{\"host\": \"a.example\", \"port\": 21, \"fingerprint\": \"SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\", \"subject\": null, \"notAfterUtc\": \"2027-01-01T00:00:00+00:00\", \"addedUtc\": \"2026-01-01T00:00:00+00:00\"}]}")]
	[DataRow("{\"version\": 1, \"certificates\": [{\"host\": \"a.example\", \"port\": 21, \"fingerprint\": \"SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\", \"subject\": \"\", \"addedUtc\": \"2026-01-01T00:00:00+00:00\"}]}")]
	[DataRow("{\"version\": 1, \"certificates\": [{\"host\": \"a.example\", \"port\": 21, \"fingerprint\": \"SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\", \"subject\": \"\", \"notAfterUtc\": \"2027-01-01T00:00:00+00:00\"}]}")]
	[DataRow("{\"version\": 1, \"certificates\": [{\"host\": \"a.example\", \"port\": 21, \"fingerprint\": \"SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\", \"subject\": \"\", \"notAfterUtc\": \"2027-01-01T00:00:00+00:00\", \"addedUtc\": \"2026-01-01T00:00:00+00:00\", \"trusted\": true}]}")]
	public async Task A_file_that_is_not_a_list_of_certificates_is_an_error_for_every_call_and_stays_as_it_is(string content)
	{
		using TempDirectory directory = new("certificates");
		string path = directory.Combine("trusted.json");
		await File.WriteAllTextAsync(path, content, Token);

		await AssertUnusableAsync(path, content);
	}

	[TestMethod]
	public async Task A_file_with_a_damaged_certificate_is_an_error_for_every_call_and_stays_as_it_is()
	{
		using TempDirectory directory = new("certificates");
		FileCertificateStore source = new(directory.Combine("source.json"));
		string fingerprint = TestCertificateData.Fingerprint(5);
		await source.AddAsync(new TrustedCertificate(Host, fingerprint, "CN=ftp.example.test", TestCertificateData.NotAfter, TestCertificateData.Added), Token);
		string good = await File.ReadAllTextAsync(source.FilePath, Token);

		(string Name, string Content)[] damaged =
		[
			("truncated", good[..(good.Length / 2)]),
			("a fingerprint that is not one", good.Replace(fingerprint, "SHA256:short", StringComparison.Ordinal)),
			("a fingerprint of another kind", good.Replace(fingerprint, "SHA1" + fingerprint["SHA256".Length..], StringComparison.Ordinal)),
			("a fingerprint with padding", good.Replace(fingerprint, fingerprint[..^1] + "=", StringComparison.Ordinal)),
			("a missing subject", good.Replace("\"subject\"", "\"subjects\"", StringComparison.Ordinal)),
			("a subject with a line break", good.Replace("CN=ftp.example.test", "CN=ftp\\nexample.test", StringComparison.Ordinal)),
			("a subject with a character that reverses the text", good.Replace("CN=ftp.example.test", "CN=ftp\\u202Eexample.test", StringComparison.Ordinal)),
			("a subject that is too long", good.Replace("CN=ftp.example.test", new string('a', TrustedCertificate.MaxSubjectLength + 1), StringComparison.Ordinal)),
			("a time that is not a time", good.Replace("+00:00", "+00:00x", StringComparison.Ordinal)),
		];

		foreach ((string name, string content) in damaged)
		{
			Assert.AreNotEqual(good, content, $"the damage '{name}' must change something");

			string path = directory.Combine("damaged.json");
			await File.WriteAllTextAsync(path, content, Token);

			await AssertUnusableAsync(path, content, name);
		}
	}

	[TestMethod]
	public async Task A_server_listed_twice_is_an_error_even_when_the_names_differ_only_in_the_way_they_are_written()
	{
		using TempDirectory directory = new("certificates");
		string Entry(string host, int seed)
			=> $$"""{"host":"{{host}}","port":21,"fingerprint":"{{TestCertificateData.Fingerprint(seed)}}","subject":"","notAfterUtc":"2027-01-01T00:00:00+00:00","addedUtc":"2026-01-01T00:00:00+00:00"}""";

		string[] contents =
		[
			$$"""{"version":1,"certificates":[{{Entry("a.example", 1)}},{{Entry("a.example", 2)}}]}""",
			$$"""{"version":1,"certificates":[{{Entry("a.example", 1)}},{{Entry("A.Example.", 1)}}]}""",
			$$"""{"version":1,"certificates":[{{Entry("a.example", 1)}},{{Entry("[a.example]", 2)}}]}""",
		];

		for (int i = 0; i < contents.Length; i++)
		{
			string path = directory.Combine($"duplicates-{i}.json");
			await File.WriteAllTextAsync(path, contents[i], Token);

			await AssertUnusableAsync(path, contents[i], $"case {i}");
		}
	}

	[TestMethod]
	public async Task A_file_may_list_many_servers_but_not_more_than_a_person_could_have_trusted()
	{
		using TempDirectory directory = new("certificates");
		string path = directory.Combine("trusted.json");
		string Entries(int count)
			=> string.Join(',', Enumerable.Range(0, count).Select(i => $$"""{"host":"h{{i}}.example","port":21,"fingerprint":"SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA","subject":"","notAfterUtc":"2027-01-01T00:00:00+00:00","addedUtc":"2026-01-01T00:00:00+00:00"}"""));

		await File.WriteAllTextAsync(path, $$"""{"version":1,"certificates":[{{Entries(50_000)}}]}""", Token);
		Assert.HasCount(50_000, await new FileCertificateStore(path).ListAsync(Token));

		string many = $$"""{"version":1,"certificates":[{{Entries(50_001)}}]}""";
		await File.WriteAllTextAsync(path, many, Token);

		await AssertUnusableAsync(path, many);
	}

	[TestMethod]
	public async Task A_file_of_more_than_sixteen_mebibytes_is_not_read()
	{
		using TempDirectory directory = new("certificates");
		string path = directory.Combine("trusted.json");
		await using (FileStream stream = new(path, FileMode.Create, FileAccess.Write))
			stream.SetLength((16 * 1024 * 1024) + 1);

		FileCertificateStore store = new(path);

		CertificateStoreCorruptException corrupt = await Assert.ThrowsAsync<CertificateStoreCorruptException>(async () => await store.FindAsync(Host, Token));
		Assert.Contains("larger than 16 MiB", corrupt.Message, StringComparison.Ordinal);
		Assert.AreEqual((16L * 1024 * 1024) + 1, new FileInfo(path).Length);

		await using (FileStream stream = new(path, FileMode.Open, FileAccess.Write))
			stream.SetLength(16 * 1024 * 1024);

		corrupt = await Assert.ThrowsAsync<CertificateStoreCorruptException>(async () => await store.FindAsync(Host, Token));
		Assert.DoesNotContain("larger than", corrupt.Message, StringComparison.Ordinal, "16 MiB itself is read (and is no JSON)");
	}

	[TestMethod]
	public async Task A_file_of_a_newer_version_is_refused_and_left_alone()
	{
		using TempDirectory directory = new("certificates");
		string path = directory.Combine("trusted.json");
		string content = "{\"version\": 2, \"servers\": {\"a.example\": [\"anything the next version writes\"]}}";
		await File.WriteAllTextAsync(path, content, Token);
		FileCertificateStore store = new(path);

		CertificateStoreTooNewException tooNew = await Assert.ThrowsAsync<CertificateStoreTooNewException>(async () => await store.FindAsync(Host, Token));

		Assert.AreEqual(2, tooNew.Version);
		Assert.AreEqual(FileCertificateStore.FormatVersion, tooNew.SupportedVersion);
		Assert.AreEqual(path, tooNew.FilePath);

		_ = await Assert.ThrowsAsync<CertificateStoreTooNewException>(async () => await store.AddAsync(TestCertificateData.Trusted(Host, 1), Token));
		_ = await Assert.ThrowsAsync<CertificateStoreTooNewException>(async () => await store.RemoveHostAsync(Host, Token));
		_ = await Assert.ThrowsAsync<CertificateStoreTooNewException>(async () => await store.ListAsync(Token));

		Assert.AreEqual(content, await File.ReadAllTextAsync(path, Token));
		Assert.IsFalse(File.Exists(path + ".bak"));
	}

	[TestMethod]
	public async Task What_is_wrong_with_the_file_is_said_without_the_names_in_it()
	{
		using TempDirectory directory = new("certificates");
		FileCertificateStore source = new(directory.Combine("source.json"));
		HostEndpoint secret = new("secret-database.internal.example", 21);
		await source.AddAsync(new TrustedCertificate(secret, TestCertificateData.Fingerprint(1), "CN=secret-subject", TestCertificateData.NotAfter, TestCertificateData.Added), Token);
		string good = await File.ReadAllTextAsync(source.FilePath, Token);
		string path = directory.Combine("trusted.json");
		await File.WriteAllTextAsync(path, good.Replace(TestCertificateData.Fingerprint(1), "SHA256:short", StringComparison.Ordinal), Token);
		CapturingLogger logger = new();

		CertificateStoreCorruptException corrupt = await Assert.ThrowsAsync<CertificateStoreCorruptException>(async () => await new FileCertificateStore(path, logger).FindAsync(secret, Token));

		Assert.Contains("fingerprint", corrupt.Message, StringComparison.Ordinal);
		Assert.AreEqual(path, corrupt.FilePath);
		Assert.DoesNotContain("secret-database", corrupt.Message, StringComparison.Ordinal);
		Assert.DoesNotContain("secret-subject", corrupt.Message, StringComparison.Ordinal);
		Assert.IsFalse(logger.Messages.Any(message => message.Contains("secret-", StringComparison.Ordinal) || message.Contains(path, StringComparison.Ordinal)), "the log names neither hosts nor subjects nor the file");
		Assert.IsNotEmpty(logger.Messages);
	}

	[TestMethod]
	public async Task A_change_is_logged_with_a_count_and_no_name()
	{
		using TempDirectory directory = new("certificates");
		CapturingLogger logger = new();
		FileCertificateStore store = new(directory.Combine("trusted.json"), logger);

		await store.AddAsync(new TrustedCertificate(new HostEndpoint("secret-host.example", 21), TestCertificateData.Fingerprint(1), "CN=secret-subject", TestCertificateData.NotAfter, TestCertificateData.Added), Token);

		Assert.HasCount(1, logger.Messages);
		Assert.Contains("1 certificates", logger.Messages[0], StringComparison.Ordinal);
		Assert.DoesNotContain("secret", logger.Messages[0], StringComparison.Ordinal);
		Assert.DoesNotContain(TestCertificateData.Fingerprint(1), logger.Messages[0], StringComparison.Ordinal);
	}

	// ---- Several writers ----

	[TestMethod]
	public async Task A_change_waits_for_the_lock_and_goes_through_when_it_is_let_go()
	{
		using TempDirectory directory = new("certificates");
		FileCertificateStore store = new(directory.Combine("trusted.json")) { LockTimeout = TimeSpan.FromSeconds(30) };
		await store.AddAsync(TestCertificateData.Trusted(Host, 1), Token);

		FileStream held = HoldLock(store);
		Task pending;

		try
		{
			pending = store.AddAsync(TestCertificateData.Trusted(new HostEndpoint("other.example", 21), 2), Token).AsTask();
			await Task.Delay(400, Token);

			Assert.IsFalse(pending.IsCompleted, "the other holder has the lock");
			Assert.HasCount(1, await store.ListAsync(Token), "and nothing was written meanwhile");
		}
		finally
		{
			await held.DisposeAsync();
		}

		await pending.WaitAsync(TimeSpan.FromSeconds(20), Token);
		Assert.HasCount(2, await store.ListAsync(Token));
	}

	[TestMethod]
	public async Task A_change_gives_up_when_the_lock_is_held_too_long_and_changes_nothing()
	{
		using TempDirectory directory = new("certificates");
		FileCertificateStore store = new(directory.Combine("trusted.json")) { LockTimeout = TimeSpan.FromMilliseconds(250) };
		await store.AddAsync(TestCertificateData.Trusted(Host, 1), Token);
		byte[] before = await File.ReadAllBytesAsync(store.FilePath, Token);

		await using (FileStream held = HoldLock(store))
		{
			long started = System.Diagnostics.Stopwatch.GetTimestamp();

			CertificateStoreLockedException locked = await Assert.ThrowsAsync<CertificateStoreLockedException>(
				async () => await store.AddAsync(TestCertificateData.Trusted(new HostEndpoint("other.example", 21), 2), Token));

			Assert.AreEqual(store.FilePath, locked.FilePath);
			Assert.IsInstanceOfType<IOException>(locked.InnerException);
			Assert.IsGreaterThanOrEqualTo(200, (int)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds, "it waited");
			_ = await Assert.ThrowsAsync<CertificateStoreLockedException>(async () => await store.RemoveHostAsync(Host, Token));
		}

		CollectionAssert.AreEqual(before, await File.ReadAllBytesAsync(store.FilePath, Token));
		Assert.IsTrue(await store.RemoveHostAsync(Host, Token));
		Assert.IsEmpty(await store.ListAsync(Token), "and it works again when the lock is let go");
	}

	[TestMethod]
	public async Task A_change_that_waits_for_the_lock_can_be_canceled()
	{
		using TempDirectory directory = new("certificates");
		FileCertificateStore store = new(directory.Combine("trusted.json")) { LockTimeout = TimeSpan.FromSeconds(60) };
		await store.AddAsync(TestCertificateData.Trusted(Host, 1), Token);

		await using FileStream held = HoldLock(store);
		using CancellationTokenSource cancel = new();
		Task pending = store.AddAsync(TestCertificateData.Trusted(new HostEndpoint("other.example", 21), 2), cancel.Token).AsTask();
		await Task.Delay(200, Token);
		await cancel.CancelAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await pending.WaitAsync(TimeSpan.FromSeconds(20), Token));
	}

	[TestMethod]
	public async Task Reading_does_not_wait_for_the_lock()
	{
		using TempDirectory directory = new("certificates");
		FileCertificateStore store = new(directory.Combine("trusted.json")) { LockTimeout = TimeSpan.FromSeconds(60) };
		await store.AddAsync(TestCertificateData.Trusted(Host, 1), Token);

		await using FileStream held = HoldLock(store);

		Assert.IsNotNull(await store.FindAsync(Host, Token).AsTask().WaitAsync(TimeSpan.FromSeconds(10), Token));
		Assert.HasCount(1, await store.ListAsync(Token).AsTask().WaitAsync(TimeSpan.FromSeconds(10), Token));
	}

	[TestMethod]
	public async Task Readers_see_the_old_list_or_the_new_one_never_a_half_written_file_while_writers_work()
	{
		using TempDirectory directory = new("certificates");
		FileCertificateStore writer = new(directory.Combine("trusted.json"));
		await writer.AddAsync(TestCertificateData.Trusted(Host, 0), Token);
		using CancellationTokenSource stop = new();
		int reads = 0;

		Task[] readers = [.. Enumerable.Range(0, 3).Select(_ => Task.Run(
			async () =>
			{
				FileCertificateStore reader = new(directory.Combine("trusted.json"));
				int previous = 0;

				while (!stop.IsCancellationRequested)
				{
					int count = (await reader.ListAsync(Token)).Count;

					Assert.IsGreaterThanOrEqualTo(previous, count, "a certificate that was seen does not go away");
					Assert.IsGreaterThanOrEqualTo(1, count);
					previous = count;
					_ = Interlocked.Increment(ref reads);
				}
			},
			Token))];

		for (int i = 1; i <= 60; i++)
			await writer.AddAsync(TestCertificateData.Trusted(new HostEndpoint($"h{i}.example", 21), i), Token);

		await stop.CancelAsync();
		await Task.WhenAll(readers);

		Assert.IsGreaterThan(10, reads, "the readers did run while the writer worked");
		Assert.HasCount(61, await writer.ListAsync(Token));
	}

	// ---- Who may read the file ----

	[TestMethod]
	public async Task On_unix_the_file_its_backup_its_lock_and_the_folders_it_made_belong_to_the_user_alone()
	{
		if (OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("Unix file modes do not exist on Windows; the file there inherits the permissions of the folder it is kept in.");

			return;
		}

		using TempDirectory directory = new("certificates");
		string path = Path.Combine(directory.Path, "made", "trusted.json");
		FileCertificateStore store = new(path);

		await store.AddAsync(TestCertificateData.Trusted(Host, 1), Token);
		await store.AddAsync(TestCertificateData.Trusted(new HostEndpoint("other.example", 21), 2), Token);

		const UnixFileMode privateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
		Assert.AreEqual(privateFile, File.GetUnixFileMode(path));
		Assert.AreEqual(privateFile, File.GetUnixFileMode(path + ".bak"));
		Assert.AreEqual(privateFile, File.GetUnixFileMode(path + ".lock"));
		Assert.AreEqual(privateFile | UnixFileMode.UserExecute, File.GetUnixFileMode(Path.GetDirectoryName(path)!));
	}

	[TestMethod]
	public async Task An_existing_folder_keeps_its_permissions()
	{
		if (OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("Unix file modes do not exist on Windows.");

			return;
		}

		using TempDirectory directory = new("certificates");
		const UnixFileMode shared = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute;
		File.SetUnixFileMode(directory.Path, shared);

		await new FileCertificateStore(directory.Combine("trusted.json")).AddAsync(TestCertificateData.Trusted(Host, 1), Token);

		Assert.AreEqual(shared, File.GetUnixFileMode(directory.Path), "only a folder the store makes is private");
	}

	// ---- Helpers ----

	/// <summary>Holds the lock file as another process would.</summary>
	private static FileStream HoldLock(FileCertificateStore store)
	{
		_ = Directory.CreateDirectory(Path.GetDirectoryName(store.FilePath)!);

		return new FileStream(store.FilePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
	}

	/// <summary>Every call fails with the exception for a file that is damaged, and the file is as it was: not rewritten, not backed up, not removed.</summary>
	private async Task AssertUnusableAsync(string path, string content, string? what = null)
	{
		FileCertificateStore store = new(path);
		HostEndpoint host = new("a.example", 21);
		string context = what is null ? content : $"{what}: {content}";

		CertificateStoreCorruptException find = await Assert.ThrowsAsync<CertificateStoreCorruptException>(async () => await store.FindAsync(host, Token), context);
		_ = await Assert.ThrowsAsync<CertificateStoreCorruptException>(async () => await store.ListAsync(Token), context);
		_ = await Assert.ThrowsAsync<CertificateStoreCorruptException>(async () => await store.AddAsync(TestCertificateData.Trusted(host, 1), Token), context);
		_ = await Assert.ThrowsAsync<CertificateStoreCorruptException>(async () => await store.RemoveHostAsync(host, Token), context);

		Assert.AreEqual(path, find.FilePath);
		Assert.AreEqual(content, await File.ReadAllTextAsync(path, Token), $"the file must not be rewritten ({context})");
		Assert.IsFalse(File.Exists(path + ".bak"), "a damaged file is never made the backup of the good one");
		Assert.IsFalse(Directory.GetFileSystemEntries(Path.GetDirectoryName(path)!).Any(entry => entry.EndsWith(".tmp", StringComparison.Ordinal)));
	}
}
