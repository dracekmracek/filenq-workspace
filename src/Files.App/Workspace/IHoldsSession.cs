// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace Files.App.Workspace
{
	/// <summary>
	/// A page that can hold a live session, a terminal or a database connection, that disposing the page ends. A workspace asks the person before it closes, replaces or leaves a tile whose page says
	/// it has one, and does not ask about a page that only offers to connect.
	/// </summary>
	internal interface IHoldsSession
	{
		/// <summary>Whether a session is open, or being opened.</summary>
		bool HasSession { get; }
	}
}
