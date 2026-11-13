# ADR-002: Where FilenQ keeps secrets on Windows

* Status: **PROVISIONAL**. Not confirmed by the owner. The code that implements it **was never executed on Windows**, so the decision rests on Microsoft's documentation and on tests that ran against a fake.
* Date: 2026-11-13
* Deciders: the agent proposes; the repository owner decides.
* Related: `docs/SECURITY_MODEL.md` (finding F2 and the rules of section 3), `docs/ARCHITECTURE.md` (decision D4 and section 2.3), `docs/KNOWN_LIMITATIONS.md` (D7, E2), `docs/DECISIONS/ADR-001-framework.md`.

## Context

A host profile (`FilenQ.Profiles`) never holds a secret. It holds a **reference** that names one profile, one endpoint and one purpose (a password or the passphrase of a key file), and the secret lives behind the contract `ISecretStore`
(`filenq/src/FilenQ.Profiles/Secrets/ISecretStore.cs`). This record chooses the implementation for Windows. The rules it must meet come from `docs/SECURITY_MODEL.md`: credentials are kept in an operating-system secret store, never in
settings, SQLite, logs, the clipboard history or CI; nothing in the product may be able to read a secret that belongs to another endpoint.

What the product needs from the store: one short secret per endpoint and purpose (a password or a passphrase; tens to a few hundred in total); deleting one secret without touching the others; calls that do not block the user
interface; no copy of a server password on other computers or in an online account; the user can see and remove the entries without FilenQ; no new package dependency; testable.

What upstream Files does: Git credentials go to the Windows `PasswordVault` (`docs/ARCHITECTURE.md`, section 1.5); FTP credentials stay in a static in-memory dictionary. Neither is reused.

**What Microsoft's documentation says** (pages read on 2026-11-13; none of it was observed on a machine):

* The Win32 credential functions (`CredWriteW`, `CredReadW`, `CredDeleteW`, `CredFree`) store a *generic* credential: "stored securely but has no other significant characteristics". The credential is identified by its target name and type, and the name is case-insensitive.
  A generic credential's target name may have 32,767 characters, its data at most `CRED_MAX_CREDENTIAL_BLOB_SIZE` (5 * 512 = 2,560) bytes, and the application defines the encoding and byte order of the data.
  [CREDENTIALW](https://learn.microsoft.com/en-us/windows/win32/api/wincred/ns-wincred-credentialw), [CredWriteW](https://learn.microsoft.com/en-us/windows/win32/api/wincred/nf-wincred-credwritew),
  [CredReadW](https://learn.microsoft.com/en-us/windows/win32/api/wincred/nf-wincred-credreadw), [CredDeleteW](https://learn.microsoft.com/en-us/windows/win32/api/wincred/nf-wincred-creddeletew).
* Persistence `CRED_PERSIST_LOCAL_MACHINE` keeps the credential for all later logon sessions of this user on this computer, "not visible to logon sessions for this user on other computers".
  `CRED_PERSIST_ENTERPRISE` is visible on other computers (it roams where the account has roaming state).
* `PasswordVault` (the Credential Locker) is meant to "roam them between devices with the user's Microsoft account", and "you can only store up to 20 credentials per app".
  Apps that do not run in an AppContainer "can access all the user's lockers". [Credential locker](https://learn.microsoft.com/en-us/windows/apps/develop/security/credential-locker), [PasswordVault](https://learn.microsoft.com/en-us/uwp/api/windows.security.credentials.passwordvault).
* `ProtectedData` (DPAPI) is Windows only; data protected with `DataProtectionScope.CurrentUser` "can be decrypted only by the same current user"; using it while impersonating a user can fail unless that user's profile is loaded.
  [ProtectedData](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.protecteddata).

**What is not known:** how any of this behaves on a real Windows machine; whether a packaged (MSIX) application and an unpackaged one see the same entries; how company policy, roaming profiles, virtual desktops and Credential Guard affect generic credentials;
whether a runner of GitHub Actions has a logon session with a credential set.

## Decision (provisional)

1. **Windows Credential Manager through the Win32 credential API**, one generic credential per `SecretRef`: `filenq/src/FilenQ.Secrets.Windows/WindowsSecretStore.cs:29`.
2. The **target name is the reference's key** (`filenq/<profile id>/<endpoint id>/<purpose>`, lower case, so that the case-insensitive match can never merge two secrets).
3. The **data is the secret's UTF-16 code units, least significant byte first**, copied unchanged: any string comes back exactly, even one that is not valid UTF-16, and the bytes do not depend on the platform. This allows 1,280 characters
   (`filenq/src/FilenQ.Secrets.Windows/WindowsSecretStore.cs:32`); `SecretLimits.GuaranteedLength` (1,024) is the length every store accepts, so an input form can check once. An empty secret is refused: it would be no secret.
4. Persisted with **`CRED_PERSIST_LOCAL_MACHINE`**: `filenq/src/FilenQ.Secrets.Windows/Credentials/NativeMethods.cs:23`. `CRED_PERSIST_ENTERPRISE` and the Credential Locker are not used, so a secret does not leave the computer.
5. The calls are synchronous Windows calls, run on the thread pool so that no caller waits for them (`filenq/src/FilenQ.Secrets.Windows/WindowsSecretStore.cs:100`); cancellation takes effect before a call starts, not during it.
6. Buffers that hold a secret are cleared after use (`filenq/src/FilenQ.Secrets.Windows/Credentials/NativeCredentialApi.cs:38` and the store). A .NET `string` cannot be erased and stays until the garbage collector reclaims it.
7. Nothing is logged but the operation and the Windows error code; exception messages carry no secret, key or reference.
8. **No encryption is added on top** (no master password) in this version. Windows' own protection is what the product relies on; section "Consequences" says what that does and does not give.

## Alternatives considered

| Alternative | For | Against (on current evidence) |
| :--- | :--- | :--- |
| `PasswordVault` (Credential Locker), as upstream uses for Git | WinRT, short code, already in the product | documented to **roam with the user's Microsoft account**: server passwords would leave the computer. Documented limit of **20 credentials per app**, far too few. Desktop apps can read all lockers of the user anyway |
| An own file protected with DPAPI (`ProtectedData`, current user) | no size limit; one file the product controls; no dependency on the credential service | the user cannot see or remove an entry in Windows; the product must write its own atomic file store with a lock and a format (the profile store shows how much that is); any process of the same user can decrypt it as well; impersonation caveat. **The fallback** if the 2,560-byte limit or a policy blocks the chosen approach |
| An own vault encrypted with a master password | protects a copied file and, while locked, other processes | the product would own a cryptographic design and a key-derivation choice; friction for every connection; better added later as an optional layer behind the same contract |
| Gating with Windows Hello | proof that the user is present | needs hardware and user interface, and is an access check, not a place to keep data |
| Integration with a password manager (KeePass, 1Password) | enterprise-managed secrets | a dependency and licenses per product; possible later as another `ISecretStore` |
| A secret in the profile file | trivial | forbidden by the security rules |

## Consequences

* Positive: Windows manages and protects the data with the user's logon credentials; entries are per user and stay on this computer; the user sees and deletes them in the Windows credential list; each secret is deleted on its own;
  no cryptography, file format or package in FilenQ's code; one small native surface (four functions and one structure), whose layout is tested against the documentation on every platform.
* Accepted: **every process that runs as the same user can read these credentials** if it knows or enumerates the names; an administrator can too. This is a decision about where secrets live, not a defence against malware that runs as the user (`docs/SECURITY_MODEL.md`, T3).
* Accepted: a secret longer than 1,280 characters is refused (a long token would need the DPAPI alternative).
* Accepted: entries are **not removed when FilenQ is uninstalled** and no hook is assumed; a command that finds and removes orphaned entries, those whose names start with "filenq/" (the Win32 API can enumerate by a name filter), is not written.
* Accepted: no secret moves to another computer with the profiles. Exporting profiles exports references only, and the user enters the secrets again. That is the design, not a gap.
* Accepted: in a logon session without a credential set (a network logon) the store fails with Windows error 1312 and `SecretStoreException` says `Unavailable`; the product must show that and not fall back to storing the secret elsewhere.
* Accepted: the entries are named by identifiers, which are not friendly in the Windows list. The user name written to each entry is "FilenQ", which Windows documents as ignored for generic credentials.
* Risk accepted for now: **nothing here ran on Windows.** The native layer is compiled on macOS and Linux (its logic with a fake API and the structure layout are tested there); the 17 tests against the real Credential Manager have never executed.

## What would confirm or reverse this

Confirm (all required):

1. The 17 native tests of `filenq/tests/FilenQ.Secrets.Windows.Tests/NativeWindowsSecretStoreContractTests.cs` pass on a Windows runner and on an authorized Windows device. Among them: the credential Windows records is generic and persisted for this computer only (a test reads it back with the raw API),
   and a missing credential gives error 1168 in both read and delete.
2. The same store works from inside the packaged application with its own identity, which no test covers.
3. A test on a company-managed device, with company policy and, where used, a roaming profile, shows that the credential is stored and does not leave the machine.

Reverse or reconsider (any one):

* The native tests fail in a way that cannot be fixed (for instance, Windows records another persistence than requested).
* Company policy blocks persistent generic credentials on the devices the owner works with.
* The 2,560-byte limit is hit by real secrets.
* A security review requires protection against other processes of the same user: then a master-password layer or Windows Hello gating is added, and this record is superseded.

## Not decided here

Encryption of the profile file itself (`docs/SECURITY_MODEL.md`, F7), a master password, a command for orphaned entries, and exporting secrets. The owner's decisions on any of them would be recorded in a new decision record, and nothing here depends on them.
