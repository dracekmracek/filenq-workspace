// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Secrets;
using FilenQ.Profiles.Storage;
using FilenQ.Sql.PostgreSql;
using FilenQ.TestSupport;

namespace FilenQ.Databases.Tests;

/// <summary>
/// What a person chooses about the password of a database in the form is what the connector does when the database is opened, against a real PostgreSQL server with TLS
/// and passwords: a password that was kept is the one that is sent and nobody is asked, one that was not kept is asked for, and neither is written anywhere but the secret store.
/// </summary>
[TestClass]
public sealed class DatabaseSavedPasswordTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_password_that_the_form_kept_is_sent_by_the_connector_without_a_question_and_is_nowhere_but_in_the_secret_store()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		using Saved saved = await Saved.CreateAsync(pg, authority.Path, new SecretInput(true, pg.AppPassword), Token);

		await using DatabaseConnection connection = await saved.Harness.Connector.ConnectPostgreSqlAsync(saved.Profile, saved.Endpoint, cancellationToken: Token);

		Assert.AreEqual(0, saved.Harness.Interaction.Questions, "a password that was kept is not asked for");
		Assert.AreEqual("42", Only(await connection.ExecuteAsync("select 6 * 7", cancellationToken: Token)));
		Assert.AreEqual(1, saved.Harness.CountingSecrets.Writes, "the password was written to the secret store once, by the editor");
		Assert.DoesNotContain(pg.AppPassword, await File.ReadAllTextAsync(saved.ProfilePath, Token), StringComparison.Ordinal, "the profile file holds a reference and no password");
		Assert.DoesNotContain(pg.AppPassword, saved.Harness.Logger.AllText, StringComparison.Ordinal, "a password is in the log");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_password_that_the_form_did_not_keep_is_asked_for_and_nothing_is_written_for_it()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		using Saved saved = await Saved.CreateAsync(pg, authority.Path, new SecretInput(false, pg.AppPassword), Token);
		saved.Harness.Interaction.Answer(pg.AppPassword);

		await using DatabaseConnection connection = await saved.Harness.Connector.ConnectPostgreSqlAsync(saved.Profile, saved.Endpoint, cancellationToken: Token);

		Assert.HasCount(1, saved.Harness.Interaction.Prompts);
		Assert.IsFalse(saved.Harness.Interaction.Prompts[0].PreviousWasRefused);
		Assert.AreEqual("1", Only(await connection.ExecuteAsync("select 1", cancellationToken: Token)));
		Assert.AreEqual(0, saved.Harness.CountingSecrets.Writes, "what was typed in the form is not kept when the person chose to be asked, and neither is what is typed in the question");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_password_that_the_person_changed_in_the_form_is_the_one_that_is_sent_from_then_on()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		using Saved saved = await Saved.CreateAsync(pg, authority.Path, new SecretInput(true, "Synthetic-Old-And-Wrong-1"), Token);
		saved.Harness.Interaction.Answer(pg.AppPassword);

		await using (DatabaseConnection refused = await saved.Harness.Connector.ConnectPostgreSqlAsync(saved.Profile, saved.Endpoint, cancellationToken: Token))
			Assert.AreEqual("1", Only(await refused.ExecuteAsync("select 1", cancellationToken: Token)));

		Assert.HasCount(1, saved.Harness.Interaction.Prompts, "the saved password was refused and the person was asked");
		Assert.IsTrue(saved.Harness.Interaction.Prompts[0].PreviousWasRefused);

		PostgreSqlEndpointSaved changed = await PostgreSqlEndpointEditor.SaveAsync(
			saved.Store,
			saved.Harness.Secrets,
			saved.Profile,
			saved.Endpoint.Id,
			PostgreSqlEndpointInput.From(saved.Profile, saved.Endpoint) with { Password = new(true, pg.AppPassword) },
			cancellationToken: Token);

		await using DatabaseConnection connection = await saved.Harness.Connector.ConnectPostgreSqlAsync(changed.Profile, changed.Endpoint, cancellationToken: Token);

		Assert.HasCount(1, saved.Harness.Interaction.Prompts, "the new password is used and nobody is asked again");
		Assert.AreEqual("2", Only(await connection.ExecuteAsync("select 2", cancellationToken: Token)));
	}

	private static string Only(QueryExecutionResult result)
	{
		Assert.HasCount(1, result.ResultSets);
		Assert.HasCount(1, result.ResultSets[0].Rows);
		Assert.HasCount(1, result.ResultSets[0].Rows[0]);

		return result.ResultSets[0].Rows[0][0].Text ?? "<NULL>";
	}

	/// <summary>A host in a real profile store with the database of the test saved by the editor, as the form does it.</summary>
	private sealed class Saved : IDisposable
	{
		private readonly TempDirectory _directory;

		private Saved(TempDirectory directory, DbHarness harness, ProfileStore store, string profilePath, HostProfile profile, PostgreSqlEndpoint endpoint)
		{
			_directory = directory;
			Harness = harness;
			Store = store;
			ProfilePath = profilePath;
			Profile = profile;
			Endpoint = endpoint;
		}

		public DbHarness Harness { get; }

		public ProfileStore Store { get; }

		public string ProfilePath { get; }

		public HostProfile Profile { get; }

		public PostgreSqlEndpoint Endpoint { get; }

		public static async Task<Saved> CreateAsync(PostgreSqlFixture pg, string authorityPath, SecretInput password, CancellationToken cancellationToken)
		{
			TempDirectory directory = new("filenq-db-saved");
			DbHarness harness = new();
			string path = directory.Combine("hosts.json");
			ProfileStore store = new(path, harness.Secrets);

			HostProfile host = await store.AddAsync(new HostProfile { Id = HostProfile.NewId(), Name = TestDatabases.ProfileName, Address = "127.0.0.1" }, cancellationToken);

			PostgreSqlEndpointSaved saved = await PostgreSqlEndpointEditor.SaveAsync(
				store,
				harness.Secrets,
				host,
				null,
				new PostgreSqlEndpointInput
				{
					Name = "app",
					Host = "127.0.0.1",
					Port = pg.Port,
					UserName = PostgreSqlFixture.AppUser,
					Database = PostgreSqlFixture.DatabaseName,
					ServerName = PostgreSqlFixture.ServerName,
					RootCertificatePath = authorityPath,
					Password = password,
				},
				cancellationToken: cancellationToken);

			return new Saved(directory, harness, store, path, saved.Profile, saved.Endpoint);
		}

		public void Dispose()
		{
			Store.Dispose();
			_directory.Dispose();
		}
	}
}
