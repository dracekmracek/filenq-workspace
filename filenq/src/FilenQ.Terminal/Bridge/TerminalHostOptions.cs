// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers;

namespace FilenQ.Terminal.Bridge;

/// <summary>The settings of a <see cref="TerminalHost"/>.</summary>
public sealed class TerminalHostOptions
{
	/// <summary>The smallest <see cref="AckWindowChars"/>.</summary>
	public const int MinAckWindowChars = 1024;

	/// <summary>The largest <see cref="AckWindowChars"/>.</summary>
	public const int MaxAckWindowChars = 16 * 1024 * 1024;

	/// <summary>How long the page has to say that it is ready, from <see cref="TerminalHost.RunAsync"/> on: a page that is never ready is a page that did not load.</summary>
	public TimeSpan ReadyTimeout { get; init; } = TimeSpan.FromSeconds(30);

	/// <summary>
	/// How many characters of output may be on their way to the page, drawn or not, before the host waits for the page to catch up: it is this, and not
	/// the memory of the page, that bounds what a program that prints without end can cost.
	/// </summary>
	public int AckWindowChars { get; init; } = 256 * 1024;

	/// <summary>
	/// Whether a paste that holds a line break waits for the agreement of the person (<see cref="ITerminalHostUi.ConfirmPasteAsync"/>). On unless a person
	/// switched it off.
	/// </summary>
	public bool ConfirmMultiLinePaste { get; init; } = true;

	/// <summary>Test seam: where the buffers of what is typed come from and go back to (cleared, whatever the pool).</summary>
	internal ArrayPool<byte> Pool { get; init; } = ArrayPool<byte>.Shared;

	/// <summary>Test seam: how long the host waits for its work to stop when it is disposed or has ended, before it leaves a callback that does not return behind.</summary>
	internal TimeSpan DisposeTimeout { get; init; } = TimeSpan.FromSeconds(10);

	/// <summary>Test seam: how many bytes of input may wait for the program. A paste of the largest size fits.</summary>
	internal int MaxQueuedInputBytes { get; init; } = 8 * 1024 * 1024;

	internal void Validate()
	{
		if (ReadyTimeout <= TimeSpan.Zero || ReadyTimeout > TimeSpan.FromMinutes(5))
			throw new ArgumentOutOfRangeException(nameof(ReadyTimeout), "The ready timeout must be between 0 and 5 minutes.");

		ArgumentOutOfRangeException.ThrowIfLessThan(AckWindowChars, MinAckWindowChars);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(AckWindowChars, MaxAckWindowChars);

		ArgumentNullException.ThrowIfNull(Pool);

		if (DisposeTimeout <= TimeSpan.Zero)
			throw new ArgumentOutOfRangeException(nameof(DisposeTimeout), "The dispose timeout must be positive.");

		ArgumentOutOfRangeException.ThrowIfLessThan(MaxQueuedInputBytes, 1);
	}
}
