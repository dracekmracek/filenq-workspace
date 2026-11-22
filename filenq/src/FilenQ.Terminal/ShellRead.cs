// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Renci.SshNet;

namespace FilenQ.Terminal;

/// <summary>Reads what a <see cref="ShellStream"/> holds into <paramref name="destination"/>, and says how many bytes that was. A seam of <see cref="SshTerminalSession"/> for tests.</summary>
internal delegate int ShellRead(ShellStream shell, Span<byte> destination);
