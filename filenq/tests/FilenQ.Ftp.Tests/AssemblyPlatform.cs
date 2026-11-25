// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Runtime.Versioning;

// These tests prepare and check what the FTP server did with Unix file APIs (permission bits, symbolic links). They need the FTP test server (pyftpdlib), whose fixture has only
// been written for Linux and macOS; on Windows every integration test reports its missing prerequisite instead of running (see FilenQ.TestSupport.FtpServerFixture).
[assembly: SupportedOSPlatform("linux")]
[assembly: SupportedOSPlatform("macos")]
