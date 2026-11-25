// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;

namespace FilenQ.Remote.Tests;

/// <summary>The note that a working folder of an edit carries about the login it came from, and which login may take the folder up again. Pure logic: no server, no clock.</summary>
[TestClass]
public sealed class RemoteEditContextTests
{
	private static RemoteTarget FtpTarget(FtpSecurity security = FtpSecurity.ExplicitTls, int port = 21, string? user = "alice", string host = "files.example")
	{
		FtpEndpoint endpoint = new() { Id = Guid.NewGuid(), Name = "files", Host = host, Port = port, UserName = user, Security = security };
		HostProfile profile = new() { Id = Guid.NewGuid(), Name = "files", Address = host, Endpoints = [endpoint] };

		return RemoteTarget.ForProfile(profile, endpoint);
	}

	private static RemoteTarget SshTarget(int port = 22, string? user = "alice", string host = "files.example")
	{
		SshEndpoint endpoint = new() { Id = Guid.NewGuid(), Host = host, Port = port, UserName = user, Authentication = SshAuthMethod.PrivateKey, PrivateKeyPath = "~/.ssh/id_ed25519" };
		HostProfile profile = new() { Id = Guid.NewGuid(), Name = "web", Address = host, Endpoints = [endpoint] };

		return RemoteTarget.ForProfile(profile, endpoint);
	}

	[TestMethod]
	public void The_note_of_a_login_names_its_server_its_user_and_its_protection_and_no_folder()
	{
		Assert.AreEqual("sftp://alice@files.example:2222", RemoteEditHost.ContextOf(SshTarget(port: 2222)));
		Assert.AreEqual("ftpes://alice@files.example", RemoteEditHost.ContextOf(FtpTarget()));
		Assert.AreEqual("ftps://alice@files.example", RemoteEditHost.ContextOf(FtpTarget(FtpSecurity.ImplicitTls, 990)));
		Assert.AreEqual("ftp-insecure://alice@files.example:2121", RemoteEditHost.ContextOf(FtpTarget(FtpSecurity.None, 2121)));
		Assert.AreEqual("ftpes://files.example", RemoteEditHost.ContextOf(FtpTarget(user: null)));
		Assert.AreEqual("ftps://bob@files.example:2121", RemoteEditHost.ContextOf(RemoteTarget.ForUrl(RemoteUrl.Parse("ftps://bob@files.example:2121/pub/x"))));
	}

	[TestMethod]
	public void A_login_whose_address_cannot_be_written_leaves_no_note()
	{
		Assert.IsNull(RemoteEditHost.ContextOf(FtpTarget(host: "not a host !!")));
		Assert.IsNull(RemoteEditHost.ContextOf(FtpTarget(port: 0)));
		Assert.IsNull(RemoteEditHost.ContextOf(FtpTarget(security: (FtpSecurity)99)));
	}

	[TestMethod]
	public void A_note_that_a_login_wrote_is_the_note_of_that_login()
	{
		foreach (RemoteTarget target in new[]
		{
			SshTarget(),
			FtpTarget(),
			FtpTarget(FtpSecurity.ImplicitTls, 990),
			FtpTarget(FtpSecurity.None, 2121),
			FtpTarget(user: null),
			RemoteTarget.ForUrl(RemoteUrl.Parse("ftpes://carol@files.example/x")),
		})
		{
			string note = RemoteEditHost.ContextOf(target)!;

			Assert.IsTrue(RemoteEditHost.Describes(note, target), note);
		}
	}

	[TestMethod]
	[DataRow("ftpes://alice@files.example", true, DisplayName = "the same server, the same user and the same protection")]
	[DataRow("ftp://alice@files.example", true, DisplayName = "ftp:// is how ftpes:// is written by hand")]
	[DataRow("ftpes://files.example", true, DisplayName = "a note without a user names the server")]
	[DataRow("ftpes://alice@FILES.example:21/somewhere/else", true, DisplayName = "the folder of a note does not matter")]
	[DataRow("ftpes://bob@files.example", false, DisplayName = "another user")]
	[DataRow("ftpes://Alice@files.example", false, DisplayName = "user names are case sensitive")]
	[DataRow("ftpes://alice@files.example:2121", false, DisplayName = "another port")]
	[DataRow("ftpes://alice@other.example", false, DisplayName = "another server")]
	[DataRow("ftps://alice@files.example:21", false, DisplayName = "the same server and port with implicit TLS")]
	[DataRow("ftp-insecure://alice@files.example", false, DisplayName = "the same server without encryption")]
	[DataRow("sftp://alice@files.example:21", false, DisplayName = "the same server and port over SSH")]
	[DataRow("", false, DisplayName = "nothing")]
	[DataRow("this is not an address", false, DisplayName = "no address")]
	[DataRow("ftpes://", false, DisplayName = "an address without a host")]
	public void A_note_is_accepted_by_the_login_of_the_server_it_names_and_by_no_other(string note, bool accepted)
	{
		Assert.AreEqual(accepted, RemoteEditHost.Describes(note, FtpTarget()));
	}

	[TestMethod]
	[DataRow("sftp://alice@files.example", true)]
	[DataRow("sftp://files.example:22/x", true)]
	[DataRow("ftpes://alice@files.example:22", false)]
	[DataRow("ftps://alice@files.example:22", false)]
	[DataRow("ftp-insecure://alice@files.example:22", false)]
	[DataRow("sftp://alice@files.example:2222", false)]
	public void An_ssh_login_takes_up_the_note_of_an_ssh_server_and_not_the_note_of_an_ftp_server(string note, bool accepted)
	{
		Assert.AreEqual(accepted, RemoteEditHost.Describes(note, SshTarget()));
	}

	[TestMethod]
	public void The_protection_of_every_ftp_login_counts()
	{
		foreach ((FtpSecurity security, string scheme) in new[] { (FtpSecurity.ExplicitTls, "ftpes"), (FtpSecurity.ImplicitTls, "ftps"), (FtpSecurity.None, "ftp-insecure") })
		{
			RemoteTarget target = FtpTarget(security, 2121);

			foreach (string other in new[] { "ftpes", "ftps", "ftp-insecure", "sftp" })
				Assert.AreEqual(other == scheme, RemoteEditHost.Describes($"{other}://alice@files.example:2121", target), $"{security} against a note of {other}");
		}
	}

	[TestMethod]
	public void A_login_whose_address_cannot_be_written_takes_up_no_note()
	{
		Assert.IsFalse(RemoteEditHost.Describes("ftpes://alice@files.example", FtpTarget(host: "not a host !!")));
		Assert.IsFalse(RemoteEditHost.Describes("ftpes://alice@files.example", FtpTarget(security: (FtpSecurity)99)));
	}
}
