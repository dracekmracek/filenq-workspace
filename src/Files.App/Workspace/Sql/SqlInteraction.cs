// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Files.App.Workspace.Remote;
using FilenQ.Databases;

namespace Files.App.Workspace.Sql
{
	/// <summary>
	/// What a connection to a database asks of the person: the password of the account. The question is one of the queued dialogs of <see cref="RemoteInteraction"/>, so that it
	/// is shown after the questions of other connections that were made at the same time, and says which database it is about.
	/// </summary>
	internal sealed class SqlInteraction : IDatabaseInteraction
	{
		public static SqlInteraction Instance { get; } = new();

		public ValueTask<string?> RequestPasswordAsync(DatabasePasswordPrompt prompt, CancellationToken cancellationToken)
			=> RemoteInteraction.Instance.RequestDatabasePasswordAsync(prompt, cancellationToken);
	}
}
