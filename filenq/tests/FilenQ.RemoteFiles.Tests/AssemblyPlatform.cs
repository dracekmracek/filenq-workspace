// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Runtime.Versioning;

// These tests prepare and check what the FTP and SFTP servers did with Unix file APIs (permission bits, symbolic links). They need the SFTP test server (OpenSSH) and the FTP test server (pyftpdlib), whose fixtures have only
// been written for Linux and macOS; on Windows every integration test reports its missing prerequisite instead of running (see FilenQ.TestSupport.SshdFixture and FilenQ.TestSupport.FtpServerFixture).
[assembly: SupportedOSPlatform("linux")]
[assembly: SupportedOSPlatform("macos")]
