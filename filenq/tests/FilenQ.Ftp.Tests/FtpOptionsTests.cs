// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Ftp.Tests;

[TestClass]
public sealed class FtpOptionsTests
{
	private const string Pin = "SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

	private static FtpConnectionOptions Valid(
		string host = "ftp.test.local",
		string user = "tester",
		string password = "secret",
		int port = 0,
		FtpEncryption encryption = FtpEncryption.Explicit,
		string? serverName = null,
		TimeSpan? connectTimeout = null,
		IReadOnlyCollection<string>? pins = null,
		bool requirePinned = false)
		=> new()
		{
			Host = host,
			UserName = user,
			Password = password,
			Port = port,
			Encryption = encryption,
			ServerName = serverName,
			ConnectTimeout = connectTimeout ?? TimeSpan.FromSeconds(5),
			TrustedCertificateFingerprints = pins,
			RequirePinnedCertificate = requirePinned,
		};

	[TestMethod]
	public void Encrypted_by_default_and_valid_with_the_usual_values()
	{
		FtpConnectionOptions options = Valid();

		options.Validate();

		Assert.AreEqual(FtpEncryption.Explicit, options.Encryption);
		Assert.AreEqual(FtpEncryption.Explicit, new FtpConnectionOptions { Host = "h", UserName = "u", Password = "p" }.Encryption, "No encryption must be chosen on purpose.");
	}

	[TestMethod]
	public void The_port_is_the_usual_one_for_the_kind_of_encryption_unless_given()
	{
		Assert.AreEqual(21, Valid().EffectivePort);
		Assert.AreEqual(21, Valid(encryption: FtpEncryption.None).EffectivePort);
		Assert.AreEqual(990, Valid(encryption: FtpEncryption.Implicit).EffectivePort);
		Assert.AreEqual(2121, Valid(port: 2121, encryption: FtpEncryption.Implicit).EffectivePort);
	}

	[TestMethod]
	public void The_certificate_is_checked_against_the_host_unless_a_name_is_given()
	{
		Assert.AreEqual("ftp.test.local", Valid().CertificateName);
		Assert.AreEqual("ftp.test.local", Valid(serverName: "  ").CertificateName);
		Assert.AreEqual("real.example", Valid(serverName: "real.example").CertificateName);
	}

	[TestMethod]
	public void An_empty_password_is_allowed_because_some_servers_have_accounts_without_one()
		=> Valid(password: string.Empty).Validate();

	[TestMethod]
	public void Values_that_could_end_a_command_line_are_refused()
	{
		Assert.Throws<ArgumentException>(() => Valid(host: "ftp.test.local\r\nUSER root").Validate());
		Assert.Throws<ArgumentException>(() => Valid(user: "tester\nPASS x").Validate());
		Assert.Throws<ArgumentException>(() => Valid(password: "se\rcret").Validate());
		Assert.Throws<ArgumentException>(() => Valid(serverName: "a\0b").Validate());
	}

	[TestMethod]
	public void Missing_values_are_refused()
	{
		Assert.Throws<ArgumentException>(() => Valid(host: " ").Validate());
		Assert.Throws<ArgumentException>(() => Valid(user: string.Empty).Validate());
		Assert.Throws<ArgumentNullException>(() => new FtpConnectionOptions { Host = "h", UserName = "u", Password = null! }.Validate());
	}

	[TestMethod]
	[DataRow(-1)]
	[DataRow(65536)]
	public void A_port_outside_the_range_is_refused(int port)
		=> Assert.Throws<ArgumentOutOfRangeException>(() => Valid(port: port).Validate());

	[TestMethod]
	public void A_connect_timeout_is_a_positive_time_of_at_most_five_minutes()
	{
		Assert.Throws<ArgumentOutOfRangeException>(() => Valid(connectTimeout: TimeSpan.Zero).Validate());
		Assert.Throws<ArgumentOutOfRangeException>(() => Valid(connectTimeout: TimeSpan.FromMinutes(6)).Validate());
		Valid(connectTimeout: TimeSpan.FromMinutes(5)).Validate();
	}

	[TestMethod]
	public void An_undefined_encryption_is_refused()
		=> Assert.Throws<ArgumentOutOfRangeException>(() => Valid(encryption: (FtpEncryption)42).Validate());

	[TestMethod]
	public void Pinned_fingerprints_must_be_well_formed()
	{
		Valid(pins: [Pin]).Validate();

		Assert.Throws<ArgumentException>(() => Valid(pins: ["not a fingerprint"]).Validate());
		Assert.Throws<ArgumentException>(() => Valid(pins: [Pin, "SHA1:abc"]).Validate());
	}

	[TestMethod]
	public void A_connection_that_accepts_only_a_pinned_certificate_needs_a_pin_and_is_not_that_way_by_default()
	{
		Assert.IsFalse(Valid().RequirePinnedCertificate);

		Assert.Throws<ArgumentException>(() => Valid(requirePinned: true).Validate());
		Assert.Throws<ArgumentException>(() => Valid(requirePinned: true, pins: []).Validate());
		Valid(requirePinned: true, pins: [Pin]).Validate();
		Valid(requirePinned: false, pins: []).Validate();
	}

	[TestMethod]
	public void The_usual_session_options_are_valid()
		=> new FtpOptions().Validate();

	[TestMethod]
	public void Time_limits_are_bounded()
	{
		Assert.Throws<ArgumentOutOfRangeException>(() => new FtpOptions { OperationTimeout = TimeSpan.Zero }.Validate());
		Assert.Throws<ArgumentOutOfRangeException>(() => new FtpOptions { OperationTimeout = TimeSpan.FromHours(2) }.Validate());
		Assert.Throws<ArgumentOutOfRangeException>(() => new FtpOptions { OperationTimeout = TimeSpan.FromHours(1) + TimeSpan.FromTicks(1) }.Validate());
		Assert.Throws<ArgumentOutOfRangeException>(() => new FtpOptions { KeepAliveInterval = TimeSpan.FromMilliseconds(500) }.Validate());
		Assert.Throws<ArgumentOutOfRangeException>(() => new FtpOptions { KeepAliveInterval = TimeSpan.FromSeconds(-1) }.Validate());
		Assert.Throws<ArgumentOutOfRangeException>(() => new FtpOptions { ConnectionCheckTimeout = TimeSpan.FromMilliseconds(500) }.Validate());
		Assert.Throws<ArgumentOutOfRangeException>(() => new FtpOptions { ConnectionCheckTimeout = TimeSpan.FromSeconds(-1) }.Validate());
		Assert.Throws<ArgumentOutOfRangeException>(() => new FtpOptions { ConnectionCheckTimeout = TimeSpan.FromHours(1) + TimeSpan.FromTicks(1) }.Validate());

		new FtpOptions { OperationTimeout = TimeSpan.FromTicks(1) }.Validate();
		new FtpOptions { OperationTimeout = TimeSpan.FromHours(1) }.Validate();
		new FtpOptions { KeepAliveInterval = TimeSpan.Zero }.Validate();
		new FtpOptions { KeepAliveInterval = TimeSpan.FromSeconds(1) }.Validate();
		new FtpOptions { ConnectionCheckTimeout = TimeSpan.Zero }.Validate();
		new FtpOptions { ConnectionCheckTimeout = TimeSpan.FromSeconds(1) }.Validate();
		new FtpOptions { ConnectionCheckTimeout = TimeSpan.FromHours(1) }.Validate();
		Assert.AreEqual(TimeSpan.FromSeconds(10), new FtpOptions().ConnectionCheckTimeout, "The usual question about an idle connection is answered in ten seconds or the connection is lost.");
	}

	[TestMethod]
	public void The_blocks_of_a_transfer_have_a_smallest_and_a_largest_size_and_both_are_allowed()
	{
		Assert.Throws<ArgumentOutOfRangeException>(() => new FtpOptions { BufferSize = FtpOptions.MinBufferSize - 1 }.Validate());
		Assert.Throws<ArgumentOutOfRangeException>(() => new FtpOptions { BufferSize = FtpOptions.MaxBufferSize + 1 }.Validate());
		Assert.Throws<ArgumentOutOfRangeException>(() => new FtpOptions { BufferSize = 0 }.Validate());

		new FtpOptions { BufferSize = FtpOptions.MinBufferSize }.Validate();
		new FtpOptions { BufferSize = FtpOptions.MaxBufferSize }.Validate();
	}

	[TestMethod]
	public void A_listing_bound_has_a_floor()
	{
		Assert.Throws<ArgumentOutOfRangeException>(() => new FtpOptions { MaxEntriesPerFolder = FtpOptions.MinEntriesPerFolder - 1 }.Validate());
		new FtpOptions { MaxEntriesPerFolder = FtpOptions.MinEntriesPerFolder }.Validate();
	}
}
