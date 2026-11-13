# FilenQ NativeAOT probe

Files ships NativeAOT. Every library FilenQ adds (SSH.NET, BouncyCastle, Npgsql) therefore has to work in an AOT-compiled
process, not only under the JIT. This console app exercises `FilenQ.Connections` and `FilenQ.Sql.PostgreSql` end to end
against **real** servers and exits `0` only if every expectation held:

| Marker | Meaning |
| --- | --- |
| `hostkey-mismatch=rejected` | a tunnel pinned to a wrong host key fails with `HostKeyRejected` before authentication |
| `tunnel=running` | the tunnel with the right pin is up |
| `tls=… server=…` / `answer=42` | PostgreSQL TLS (`verify-full`) through the tunnel, one query |
| `wrong-server-name=rejected` | trusted chain, wrong logical name → `TlsVerificationFailed`, password never requested |
| `text-rendering=ok`, `bounded-rows=ok`, `cancel=ok` | (`--scenario full` only) server-rendered text, row limit with server-side cancel, cancellation through the tunnel |

## Build and run

The project is not part of `FilenQ.slnx` and does not set `PublishAot` itself (that would make every restore download the
ILCompiler pack and invalidate the lock files). Publish it explicitly, with the runtime identifier of the machine you are on:

```sh
dotnet publish filenq/spikes/FilenQ.NativeAot.Probe -c Release -r osx-arm64 -p:PublishAot=true -o /tmp/filenq-aot-probe
```

Linux needs `clang` and `zlib1g-dev`, Windows needs the "Desktop development with C++" workload. ILC prints every trim/AOT
analysis warning (`TrimmerSingleWarn=false`); read the publish log, do not only look at the exit code.

The probe is driven by the integration tests, which start a throwaway `sshd` and PostgreSQL, run the published binary
against them and cross-check what *the servers* logged:

```sh
FILENQ_AOT_PROBE_EXE=/tmp/filenq-aot-probe/FilenQ.NativeAot.Probe \
  dotnet test --project filenq/tests/FilenQ.Sql.PostgreSql.Tests --filter "FullyQualifiedName~NativeAotProbe"
```

Without `FILENQ_AOT_PROBE_EXE` the tests are inconclusive; `FILENQ_REQUIRE_AOT_PROBE=1` turns that into a failure.

Secrets never appear on the command line: the database password comes from `FILENQ_PROBE_PG_PASSWORD`, an optional
private key passphrase from `FILENQ_PROBE_SSH_PASSPHRASE`.

## What a green run does and does not prove

- It proves the code paths the probe reaches work in a native binary **on the platform it was built and run on**.
- ILC analyses only what is reachable from `Main`. Features the probe does not call (SFTP, shell streams, keyboard-interactive
  or certificate authentication, other Npgsql features) are **not** covered and need their own probe before they are used.
- A native binary on macOS uses Apple's crypto and TLS stacks; on Windows the same code uses CNG and SChannel. A result from one
  platform is not a result for the other. See `docs/IMPLEMENTATION_STATUS.md` for what has actually been run where.
