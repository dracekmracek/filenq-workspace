# Security model

Last updated: 2026-11-13 (milestone M0, in progress).

FilenQ Workspace is a workstation tool that holds credentials and opens SSH, SFTP, FTP, RDP and database sessions to servers an administrator is responsible for. A mistake in it can
expose a production host, so the rules below are requirements, and each states what currently enforces it. Evidence labels: **OBSERVED (run)** = a test or command that was executed (on macOS only; nothing has run on Windows
or on a CI runner), **OBSERVED (code)** = read in the source, **REQUIREMENT** = not yet implemented, **OPEN** = undecided.

## 1. Assets

| Asset | Why it matters |
| :--- | :--- |
| passwords, key passphrases, private keys, tokens, database passwords | direct access to servers |
| known host keys, pinned fingerprints, trusted TLS roots | decide whether a server is who it claims to be |
| host profiles (names, addresses, environment labels, paths) | describe the infrastructure |
| file contents, SQL results, terminal output | may contain customer or production data |
| the workstation itself | a session tool must not weaken it (clipboard, child processes, local listeners) |

## 2. Threats considered

| # | Threat | Example |
| :-: | :--- | :--- |
| T1 | an attacker on the network path | a swapped SSH host key, a downgraded FTP session, a forged database certificate |
| T2 | a hostile or compromised server | an enormous result set or cell, hostile file names, terminal escape sequences, a path in a listing that escapes the target folder |
| T3 | malware or another user on the workstation | reading stored secrets, logs, crash dumps or the clipboard history |
| T4 | the supply chain | a malicious or vulnerable dependency, a mutable CI action, a poisoned update channel |
| T5 | operator error | a destructive statement on the wrong environment, connecting to production while meaning to test |
| T6 | accidental disclosure | telemetry, crash reports, logs that carry secrets or SQL text |

Not done: no formal threat-modeling session, no penetration test, no review by a security professional.

## 3. Rules and what enforces them today

| Rule | State | Evidence |
| :--- | :--- | :--- |
| SSH host keys are verified, fail-closed; an unknown host is refused until the user trusts a shown fingerprint; a changed key cannot be approved through; pins override the store; no "accept all" | implemented in the library, **not wired to any UI** | OBSERVED (run), macOS: `filenq/tests/FilenQ.Connections.Tests/SshTunnelHostKeyTests.cs` (`Unknown_host_is_refused_before_authentication_and_works_after_the_user_trusts_the_key`, `A_wrong_pin_is_refused_even_if_the_key_is_stored_and_before_authentication`, `A_changed_host_key_is_refused_cannot_be_approved_through_and_needs_an_explicit_forget`) |
| SSH sessions offer modern algorithms only by default; the legacy ones that SSH.NET also offers (`diffie-hellman-group1-sha1`, `diffie-hellman-group14-sha1`, `diffie-hellman-group-exchange-sha1`, the CBC ciphers, `3des-cbc`, `hmac-sha1`, `ssh-rsa` with SHA-1) are an explicit per-host opt-in that the user interface shows | **REQUIREMENT** (owner decision of 2026-11-13: legacy servers must stay reachable); **only the data model exists**: a profile's SSH endpoint carries a `LegacySshAlgorithms` flag set, default none, and the validator refuses unknown flags. Nothing reads it: the SSH library does not restrict algorithms yet | `docs/KNOWN_LIMITATIONS.md`, E8: the default `ConnectionInfo` of SSH.NET 2026.0.0 offers all of them; test `Only_known_legacy_algorithm_flags_are_accepted` |
| a tunnel listens on loopback unless the caller opts in explicitly | implemented | `filenq/src/FilenQ.Connections/Ssh/SshTunnelOptions.cs:36-42`, `:76`; test `Exposing_the_forwarded_port_beyond_loopback_needs_an_explicit_opt_in` |
| database connections verify the certificate chain **and** the server name; no option can weaken it; the password provider is not called when verification fails | implemented for PostgreSQL; MSSQL not started | OBSERVED (run), macOS: `filenq/tests/FilenQ.Sql.PostgreSql.Tests/PostgreSqlTlsTests.cs` (`A_certificate_from_an_untrusted_authority_is_rejected_before_any_credential_is_requested`, `A_name_that_is_not_in_the_certificate_is_rejected_even_when_the_authority_is_trusted`, `No_public_option_can_weaken_certificate_or_name_verification`) |
| results from a server are bounded (rows, cell size, total size, result sets) and a limit cancels the statement on the server | implemented for PostgreSQL | `filenq/tests/FilenQ.Sql.PostgreSql.Tests/PostgreSqlQueryTests.cs` (`Rows_are_bounded_and_the_rest_of_the_query_is_canceled_instead_of_downloaded`, `A_huge_cell_is_streamed_and_cut_without_being_materialized`); SFTP and terminal output not started |
| secrets never appear in errors or logs | implemented for the two libraries | tests `Logs_never_contain_secrets_or_key_material` (SSH), `A_wrong_password_is_reported_as_authentication_failure_and_never_appears_in_errors_or_logs` and `Logs_contain_counts_and_codes_but_never_the_SQL_its_results_or_server_messages` (PostgreSQL). Only these two libraries have been checked |
| cancellation and disposal release sockets, listeners and server-side work | implemented for the two libraries | `SshTunnelBehaviorTests` and `PostgreSqlQueryTests` (cancellation, disposal, server loss) |
| a session is read-only by default | implemented, and documented as **not a security boundary** | test `The_read_only_guard_is_not_a_security_boundary` |
| credentials are kept in an OS secret store, never in settings, SQLite, logs, the clipboard history or CI | **REQUIREMENT; Windows Credential Manager chosen provisionally** (`docs/DECISIONS/ADR-002-windows-secret-storage.md`). The contract is `ISecretStore`; the implementations are an in-memory one (tests) and `WindowsSecretStore`, **which never ran on Windows** | see section 4, finding F2 |
| a host profile never contains a secret, only a reference that names its own profile, endpoint and purpose; a reference to another endpoint's secret is refused, in memory and in a file that is read | implemented in `FilenQ.Profiles` | OBSERVED (run), macOS: `filenq/tests/FilenQ.Profiles.Tests/ProfileValidatorTests.cs` (`A_secret_reference_must_name_its_own_profile_endpoint_and_purpose`, `A_cross_profile_secret_reference_is_a_problem_even_when_the_other_profile_exists`), `filenq/tests/FilenQ.Profiles.Tests/ProfileStoreFileSafetyTests.cs` (a plain text where a secret reference is expected makes the file unreadable), `filenq/tests/FilenQ.Profiles.Tests/ProfileStoreTests.cs` (`The_file_holds_secret_references_in_text_and_enums_as_names_and_no_secret`). The model has no field that could carry a password; the check is that the file holds none |
| deleting or changing a profile deletes the secrets nothing refers to any more; a failing secret store does not undo the change, and the failure is counted and logged | implemented in `FilenQ.Profiles`, against the in-memory store and a store that always throws | `filenq/tests/FilenQ.Profiles.Tests/ProfileStoreTests.cs` (`Update_deletes_the_secrets_that_are_no_longer_referenced_and_keeps_the_others`, `Remove_deletes_the_profile_and_its_secrets_and_reports_the_counts`, `A_failing_secret_store_does_not_undo_a_removal_and_the_failures_are_counted_and_logged`). Not tested against a real secret store: none exists yet |
| the Windows secret store keeps a secret only in the Windows Credential Manager, persisted for this computer only (never enterprise or roaming), clears its own buffers after use, and puts no secret, key or reference into an exception message or a log | implemented in `FilenQ.Secrets.Windows`; **tested against a fake credential API on macOS only; never run against the real Windows API** | `filenq/tests/FilenQ.Secrets.Windows.Tests/WindowsSecretStoreLogicTests.cs` (clearing of buffers, no secret or key in messages and logs, mapping of Windows errors, no caller waits), `filenq/tests/FilenQ.Secrets.Windows.Tests/NativeCredentialLayoutTests.cs` (the declared native structure against the documented layout); mutation checks of eleven defects (`docs/TEST_MATRIX.md`, section 2). The 17 tests against the real Credential Manager, among them one that reads back what Windows recorded (type and persistence), have never run (`docs/KNOWN_LIMITATIONS.md`, D7) |
| profile logs contain counts and states, never a name, address, label, note, path or user name | implemented in `FilenQ.Profiles` | `Logs_carry_counts_and_states_but_nothing_about_a_profile` (a mutation that logged the profile name was caught by it). Only this library's own messages were checked |
| the profile file is replaced atomically, kept as a backup, never overwritten when it is unreadable or was written by a newer version, and moved aside, not deleted, when the user starts fresh | implemented in `FilenQ.Profiles`; **macOS only** | `filenq/tests/FilenQ.Profiles.Tests/ProfileStoreFileSafetyTests.cs`, `filenq/tests/FilenQ.Profiles.Tests/ProfileStoreTests.cs`; mutation checks of the atomic write, the lock, the version check and the protection of unreadable files (`docs/TEST_MATRIX.md`, section 2). The Windows behavior of rename-over and sharing modes is untested |
| production hosts are visibly distinguished and guarded against destructive actions | **REQUIREMENT**, not started | an environment value (development, test, production) is stored in the host profile; nothing in a user interface shows it or guards anything |
| no telemetry or crash reporting in a FilenQ build | **REQUIREMENT** | see finding F3; the FilenQ libraries contain no telemetry |
| FTP is never used without explicit encryption and certificate validation | **REQUIREMENT**, not started | see finding F1 |

## 4. Findings in the adopted upstream code

**F1. FTP sends the password in cleartext and never asks for TLS (OBSERVED (code) and (run, macOS)).**
`FtpStorageFolder` and `FtpStorageFile` build their client as `new(host, credentials, port)` (`src/Files.App/Utils/Storage/StorageItems/FtpStorageFolder.cs:380`,
`src/Files.App/Utils/Storage/StorageItems/FtpStorageFile.cs:270`); nothing in `src/Files.App` sets an encryption mode or certificate handling, and the URL scheme only changes the default port
(`src/Files.App/Utils/Storage/Helpers/FtpHelpers.cs:54`). Against synthetic local servers with the pinned FluentFTP 55.1.0, such a client
(1) sent `USER` and `PASS` unencrypted and never sent `AUTH TLS`, even when the server offered it (the tests build the client the way upstream does; they do not use URLs, but the factory ignores the scheme, so by code reading the
same holds for `ftps://` and `ftpes://` URLs);
(2) once the caller enabled TLS without a handler, rejected an untrusted certificate before sending any credential;
(3) with an accept-all handler connected and encrypted the password (so an accept-all handler is a deliberate security hole, not a convenience).
The tests are `filenq/tests/FilenQ.UpstreamCharacterization.Tests/FtpTlsCharacterizationTests.cs` and `filenq/tests/FilenQ.UpstreamCharacterization.Tests/UpstreamFtpSourceTests.cs`.
Not observed: the behavior inside the running Files app, and anything on Windows (SChannel). **Consequence:** do not reuse upstream's FTP stack for FilenQ's remote connections, and do not
describe it as secure. A FilenQ FTP/FTPS provider must set an explicit encryption mode, validate certificates, and never install an accept-all handler.

**F2. Credentials: one vault use, one in-memory dictionary (OBSERVED (code)).** Git credentials go to the Windows `PasswordVault` (`src/Files.App/Helpers/CredentialsHelpers.cs:9`). FTP credentials live in a
static in-memory dictionary for the life of the process (`src/Files.App/Utils/Storage/Helpers/FtpManager.cs:10`): never written to disk (good), but never cleared and not protected. FilenQ needs a storage mechanism for
SSH, SFTP, RDP and database secrets; the choice is recorded **provisionally** in `docs/DECISIONS/ADR-002-windows-secret-storage.md`: the Windows Credential Manager (generic credentials, persisted for this computer only). `PasswordVault` was rejected on Microsoft's own documentation: it roams with the user's Microsoft account and allows 20 credentials per app (documentation read, not tested). Upstream's Git credentials still use `PasswordVault`, so by that documentation they roam; that is upstream behavior FilenQ did not change and did not observe. Neither store defends against malware that runs as the same user (T3).

**F3. Sentry crash reporting is initialized in every non-`Dev` build (OBSERVED (code)).** `src/Files.App/App.xaml.cs:177-179`; the environment is `Dev` unless the CD manifest script replaces a placeholder
(`src/Files.App/Helpers/Application/AppLifecycleHelper.cs:74-77`, `.github/scripts/Configure-AppxManifest.ps1:164`). FilenQ's `windows-build.yml` does not call that script, so a FilenQ test build runs as `Dev` and does not
initialize Sentry (code reading, not a runtime observation). **Before any build with another identity, Sentry must be removed or hard-disabled.** What Sentry would send was not examined.

**F4. Update checks exist only for the CD environments (OBSERVED (code)).** `src/Files.App.Server/Catalogs/UpdateCatalog.cs:58-61` selects the update path by environment, and the same file names the hosts `files.community` (`:89`) and `cdn.files.community` (`:98-99`). A FilenQ build needs its own
update story or none; it must never point at upstream's.

**F5. Windows ACL editing is switched off in the UI (OBSERVED (code))** (`src/Files.App/Data/Items/AccessControlEntry.cs:30-31`). This is a missing feature, not a vulnerability, and it means FilenQ must not tell a user that
permission changes were saved when upstream's pages do nothing on save (`src/Files.App/Views/Properties/SecurityPage.xaml.cs:36-37`).

**F6. In FilenQ's own PostgreSQL library, the system trust store is not hermetic (OBSERVED (code)).** `PostgreSqlTlsTrust.SystemStore` defers to Npgsql, which for libpq compatibility lets `PGSSLROOTCERT` or
`~/.postgresql/root.crt` replace the operating-system roots; `CustomRoots` consults nothing from the environment (`filenq/src/FilenQ.Sql.PostgreSql/PostgreSqlTlsTrust.cs:11-15`). `SystemStore` has no positive-path test.

**F7. The profile file is plain JSON (OBSERVED (code) and (run, macOS)).** `FilenQ.Profiles` writes names, addresses, labels, notes, folders and user names unencrypted, by design: it contains no secret (above) but it describes the infrastructure
(section 1) and is readable by anyone who can read the file. On Unix the store creates it with owner-only permissions (test `On_Unix_the_files_are_private_to_the_user`); on Windows the file inherits the permissions of the folder it is written to, which was not examined and which the library does
not choose (the caller passes the path). Whether the file should be encrypted at rest, for example with the user's DPAPI key, is **OPEN**: it would protect against another local user and against a copied folder, not against malware that runs as the user (T3).

## 5. Build, CI and supply chain (OBSERVED (code))

* All four FilenQ workflows request `permissions: contents: read` only, check out with `persist-credentials: false`, reference no `secrets.*`, and pin every action to a full commit SHA
  (`.github/workflows/windows-build.yml`, `.github/workflows/filenq-ci.yml`, `.github/workflows/repository-checks.yml`, `.github/workflows/docs-references.yml`).
* Tools downloaded by CI (actionlint, shellcheck) are pinned and checked against a SHA-256 in the workflow.
* FilenQ projects restore with lock files and NuGet audit in `all` mode and treat warnings as errors (`filenq/Directory.Build.props:18`, `:28-30`), so a known-vulnerable package is meant to fail the build.
  That path has not been exercised by an actual vulnerable package.
* The Windows test package is signed with a certificate that is created for the run and deleted afterwards (`scripts/ci/New-EphemeralSigningCert.ps1`, `scripts/ci/Remove-EphemeralSigningCert.ps1`);
  no private key is stored in the repository. It is acceptable on authorized test devices only.
* The test projects bring in two telemetry packages (`Microsoft.ApplicationInsights`, `Microsoft.Testing.Extensions.Telemetry`); `scripts/dev/env.sh` sets the opt-out variables. That the opt-out is honoured by every
  package was not tested.

## 6. Not covered yet

* Windows-specific display of secrets (clipboard history exclusion, window-capture exclusion for secret fields), and everything about the Credential Manager store on a real Windows machine: nothing has run (ADR-002).
* RDP: credential delegation, clipboard and drive redirection defaults, certificate validation of the RDP server.
* Terminal: escape-sequence handling, paste protection, process-tree ownership.
* SFTP: path handling for hostile listings, symlink handling, atomic uploads, resume verification.
* Key generation in the details panel: algorithm defaults, passphrase handling, file permissions of the result.
* The production-safety design (environment labels, confirmation for destructive actions, read-only sessions as a UI default).
* A dependency vulnerability review beyond what NuGet audit reports, and a review of the whole upstream closure (70 packages, `docs/LICENSING.md` section 4).
