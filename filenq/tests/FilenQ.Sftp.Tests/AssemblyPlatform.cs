// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Runtime.Versioning;

// These tests prepare and check what the SFTP server did with Unix file APIs (permission bits, symbolic links). They need the sshd fixture, which only
// exists on Linux and macOS; on Windows every one of them reports its missing prerequisite instead of running (see FilenQ.TestSupport.ToolLocator).
[assembly: SupportedOSPlatform("linux")]
[assembly: SupportedOSPlatform("macos")]
