// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Sftp;

/// <summary>What a best-effort cleanup that failed was cleaning up. It is only logged: nobody can do anything about it.</summary>
internal enum CleanupStep
{
	/// <summary>The temporary file of an upload, on the server.</summary>
	TemporaryFile,

	/// <summary>The folder a listing had open, on the server.</summary>
	Listing,

	/// <summary>The SSH connection of the session.</summary>
	Connection,
}
