# FilenQ NativeAOT probe

Why this exists. Upstream `Files.App` is annotated `IsAotCompatible` and `IsTrimmable`, but it is **published as ReadyToRun
composite, not NativeAOT**; only the separate `Files.App.Server` process sets `PublishAot` (checked in the project files, see
`docs/ARCHITECTURE.md`). FilenQ's libraries must not lower that bar, and a helper process that hosts them may be NativeAOT-published
later. So the question here is narrow: do SSH.NET, BouncyCastle and Npgsql, as FilenQ uses them, work in an AOT-compiled
process, with no trim/AOT warning for the code that is reached? A green run says nothing about whether `Files.App` itself
could be published as NativeAOT.

This console app exercises `FilenQ.Connections` and `FilenQ.Sql.PostgreSql` end to end against **real** servers and exits `0`
only if every expectation held:

| Marker | Meaning |
| --- | --- |
| `hostkey-mismatch=rejected` | a tunnel pinned to a wrong host key fails with `HostKeyRejected` before authentication |
| `tunnel=running` | the tunnel with the right pin is up |
| `tls=… server=…` / `answer=42` | PostgreSQL TLS (`verify-full`) through the tunnel, one query |
| `wrong-server-name=rejected` | trusted chain, wrong logical name → `TlsVerificationFailed`, password never requested |
| `text-rendering=ok`, `bounded-rows=ok`, `cancel=ok` | (`--scenario full` only) server-rendered text, row limit with server-side cancel, cancellation through the tunnel |
| `key=… type=… bits=… protected=… fingerprint=…`, `keys=ok` | (`--scenario keys --keys-directory <folder>`, no server needed) a key of every kind of `FilenQ.Connections.Keys` is made, saved (the Ed25519 and the P-256 key with the passphrase of `FILENQ_PROBE_SSH_PASSPHRASE` when it is set), read back from its `.pub` file and added to the text of an `authorized_keys` file; the files stay in the folder for the real `ssh-keygen` to check |
| `tcp-banner=…`, `tcp-refused=ok`, `tls-inspect=ok …`, `tls-unvouched=rejected`, `tls-pinned=accepted`, `tls-name=mismatch`, `tls-sent-nothing=ok`, `http-redirect=ok`, `http-log-redacted=ok`, `http-tls-refused=ok`, `network=ok` | (`--scenario network --network-directory <folder>`, no server of anyone else needed) the probe makes a TCP server that greets like SSH, a TLS server with a certificate made here and an HTTP server that redirects, and runs the TCP check, the TLS inspector and the HTTP probe of `FilenQ.NetworkTools` against them: a redirect that is followed, the line that is kept about it (with the secrets of the address left out; it is written by source-generated JSON) and an https server that nobody vouches for (refused, with its certificate shown); the certificate stays in the folder for the real `openssl` to check |
| `password-wrong=refused`, `password=ok`, `questions=ok rounds=2`, `questions-declined=stopped`, `combined=ok` | (`--scenario logins`, needs the three throwaway SSH servers of the tests) a wrong password is refused and the right one logs in; a server that asks for a password and then for a code is answered in two rounds, and what it asked reaches the code as it was sent; a person who gives no answer ends the login; a server that wants the password and then the code gets both. The tests check what the servers logged |

## Build and run

The project is not part of `FilenQ.slnx`. A plain `dotnet build` compiles it for the JIT. To publish a native binary, give it
the runtime identifier of the machine you are on with **one project property**:

```sh
rm -rf filenq/spikes/FilenQ.NativeAot.Probe/obj   # see "clean publish" below
dotnet publish filenq/spikes/FilenQ.NativeAot.Probe -c Release -p:ProbeRuntimeIdentifier=osx-arm64 -o /tmp/filenq-aot-probe
```

Do **not** use `-r <rid> -p:PublishAot=true` instead. Those are global MSBuild properties and they flow into the referenced
libraries: the SDK then adds the ILCompiler package and a runtime target to the libraries' committed `packages.lock.json`
files, so a publish silently rewrites tracked files (and CI's "lock files unchanged" check would fail). Switching the lock
files off for that run does not help either; NuGet rejects it with `NU1005` while a lock file exists. `ProbeRuntimeIdentifier`
sets `RuntimeIdentifier` and `PublishAot` inside the probe's own project file, which does not leak.

Clean publish: ILC prints its progress line (`Generating native code`) only when it actually runs. An incremental publish that
finds its native object up to date prints nothing, and `--no-incremental` does not force it. A fresh CI checkout always runs
ILC; locally, delete the probe's `obj/` first. `scripts/ci/Assert-NoAotWarnings.ps1` requires that line, because a publish that
silently ignored the AOT request (a misspelled property gives exit code 0 and a normal managed build) has no AOT warnings either.
If the output directory contains `FilenQ.NativeAot.Probe.dll`, it was not an AOT publish.

Linux needs `clang` and `zlib1g-dev`, Windows needs the "Desktop development with C++" workload. ILC prints every trim/AOT
analysis warning (`TrimmerSingleWarn=false`); read the publish log, do not only look at the exit code.

The probe is driven by the integration tests, which start a throwaway `sshd` and PostgreSQL, run the published binary
against them and cross-check what *the servers* logged:

```sh
FILENQ_AOT_PROBE_EXE=/tmp/filenq-aot-probe/FilenQ.NativeAot.Probe \
  dotnet test --project filenq/tests/FilenQ.Sql.PostgreSql.Tests --filter "FullyQualifiedName~NativeAotProbe"
```

Without `FILENQ_AOT_PROBE_EXE` the tests are inconclusive; `FILENQ_REQUIRE_AOT_PROBE=1` turns that into a failure.

The keys scenario is driven by `NativeAotProbeTests` as well (`The_keys_scenario_makes_saves_reads_and_lists_keys_that_the_real_ssh_keygen_accepts`):
it needs the published binary and a real `ssh-keygen`, and no server. It asks `ssh-keygen` for the fingerprint of every public file and for the public key
that every private file (with its passphrase) holds, and compares them with what the AOT-compiled code printed.

Secrets never appear on the command line: the database password comes from `FILENQ_PROBE_PG_PASSWORD`, an optional
private key passphrase from `FILENQ_PROBE_SSH_PASSPHRASE`.

## What a green run does and does not prove

- It proves the code paths the probe reaches work in a native binary **on the platform it was built and run on**.
- ILC analyses only what is reachable from `Main`. Features the probe does not call (SFTP, shell streams, keyboard-interactive
  or certificate authentication, other Npgsql features) are **not** covered and need their own probe before they are used. The
  keys scenario reaches `FilenQ.Connections.Keys` (generation, the OpenSSH private key format, reading public key files, the text of an
  `authorized_keys` file) and not `FilenQ.Sftp`, which installs a key on a server.
- A native binary on macOS uses Apple's crypto and TLS stacks; on Windows the same code uses CNG and SChannel. A result from one
  platform is not a result for the other. See `docs/IMPLEMENTATION_STATUS.md` for what has actually been run where.
