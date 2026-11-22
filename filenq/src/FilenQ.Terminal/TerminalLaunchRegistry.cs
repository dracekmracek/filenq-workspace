// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Security.Cryptography;

namespace FilenQ.Terminal;

/// <summary>
/// The terminals that a person has just asked for and that have not started yet. A terminal tab keeps its target as text, and the text is saved with the tabs and
/// comes back at the next start, when a tab is duplicated and when it is moved to another window: none of those is a request to connect, and a terminal that
/// connected on its own would ask for host keys and passwords nobody expected. A tab is created for a request with a token from here, and connects when it is
/// shown only if the token is still registered; a token is used once, and does not outlive the process.
/// </summary>
public sealed class TerminalLaunchRegistry
{
	/// <summary>How many requests are kept: a request that was not answered by the time this many others were made is forgotten (its tab then asks for a click).</summary>
	public const int Capacity = 64;

	private readonly object _gate = new();

	/// <summary>The tokens that are waiting, the oldest first.</summary>
	private readonly List<string> _pending = [];

	/// <summary>The registry of the process.</summary>
	public static TerminalLaunchRegistry Shared { get; } = new();

	/// <summary>Registers a request and returns its token: <see cref="TerminalTarget.LaunchChars"/> characters, random, never given twice.</summary>
	public string Register()
	{
		string token = RandomNumberGenerator.GetHexString(TerminalTarget.LaunchChars, lowercase: true);

		lock (_gate)
		{
			if (_pending.Count >= Capacity)
				_pending.RemoveAt(0);

			_pending.Add(token);
		}

		return token;
	}

	/// <summary>Takes a request that was registered: true once for each token, false for every other text.</summary>
	public bool TryConsume(string? token)
	{
		if (!TerminalTarget.IsLaunchToken(token))
			return false;

		lock (_gate)
			return _pending.Remove(token!);
	}
}
