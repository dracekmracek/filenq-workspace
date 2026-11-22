// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Databases;

/// <summary>A password is needed for the login to a database: none is saved, or the one that was tried was refused.</summary>
/// <param name="Host">The server, as the profile names it.</param>
/// <param name="Port">The port.</param>
/// <param name="Database">The database that is being opened.</param>
/// <param name="UserName">The user that logs in.</param>
/// <param name="ProfileName">The name of the profile that is being connected.</param>
/// <param name="PreviousWasRefused">True when the server refused a password a moment ago, so the dialog can say that it was wrong.</param>
/// <param name="PreviousWasSaved">
/// True when the password that the server refused was the one that is saved for the endpoint, so the dialog can say that it stays saved until it is replaced in the form of the endpoint. False when no
/// password was refused, or the one that was refused had been typed.
/// </param>
public sealed record DatabasePasswordPrompt(string Host, int Port, string Database, string UserName, string ProfileName, bool PreviousWasRefused, bool PreviousWasSaved = false);

/// <summary>
/// What a connection to a database needs from the person at the keyboard, besides what the SSH side asks (<c>FilenQ.Remote.IRemoteInteraction</c>). The
/// application implements it with a dialog; a test implements it with answers. The method may be called on any thread and must not block it, and an
/// implementation that shows a dialog queues the questions of connections that are made at the same time.
/// </summary>
public interface IDatabaseInteraction
{
	/// <summary>
	/// Asks for the password. <see langword="null"/> means that the person declined: the connection is then abandoned without an error message, because the person
	/// knows what they did. The server asks for a password only when its configuration wants one, so a database that trusts the login is connected without this call.
	/// </summary>
	ValueTask<string?> RequestPasswordAsync(DatabasePasswordPrompt prompt, CancellationToken cancellationToken);
}
