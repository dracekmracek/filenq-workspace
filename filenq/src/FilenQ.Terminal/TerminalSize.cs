// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Runtime.CompilerServices;

namespace FilenQ.Terminal;

/// <summary>
/// The size of a terminal in character cells. A size is always inside the limits below, so that a value from a window, or from a page that
/// draws one, can neither ask a server for a screen of a million columns nor for none.
/// </summary>
/// <remarks><c>default(TerminalSize)</c> is 0 by 0 and is not a size: it is refused wherever a size is needed.</remarks>
public readonly record struct TerminalSize
{
	/// <summary>The smallest width: what the fit logic of xterm.js settles for in a tiny pane.</summary>
	public const int MinColumns = 2;

	/// <summary>The widest terminal: wider than a screen of any size shows with a readable font.</summary>
	public const int MaxColumns = 1000;

	/// <summary>The smallest height.</summary>
	public const int MinRows = 1;

	/// <summary>The highest terminal.</summary>
	public const int MaxRows = 500;

	/// <param name="columns">Between <see cref="MinColumns"/> and <see cref="MaxColumns"/>.</param>
	/// <param name="rows">Between <see cref="MinRows"/> and <see cref="MaxRows"/>.</param>
	/// <exception cref="ArgumentOutOfRangeException">One of the numbers is outside its limits.</exception>
	public TerminalSize(int columns, int rows)
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(columns, MinColumns);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(columns, MaxColumns);
		ArgumentOutOfRangeException.ThrowIfLessThan(rows, MinRows);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(rows, MaxRows);

		Columns = columns;
		Rows = rows;
	}

	/// <summary>The width in cells.</summary>
	public int Columns { get; }

	/// <summary>The height in cells.</summary>
	public int Rows { get; }

	/// <summary>80 by 24, what a terminal shows before anything has measured its window.</summary>
	public static TerminalSize Default => new(80, 24);

	/// <summary>Whether this is a size and not <c>default</c>.</summary>
	public bool IsValid => Columns >= MinColumns;

	/// <summary>Makes a size from numbers that may be outside the limits.</summary>
	/// <returns>False when a number is outside its limits.</returns>
	public static bool TryCreate(int columns, int rows, out TerminalSize size)
	{
		if (columns is >= MinColumns and <= MaxColumns && rows is >= MinRows and <= MaxRows)
		{
			size = new TerminalSize(columns, rows);

			return true;
		}

		size = default;

		return false;
	}

	/// <summary>Throws for <c>default</c>, which is no size.</summary>
	internal static void ThrowIfInvalid(TerminalSize size, [CallerArgumentExpression(nameof(size))] string? parameterName = null)
	{
		if (!size.IsValid)
			throw new ArgumentException("The terminal has no size.", parameterName);
	}

	/// <inheritdoc/>
	public override string ToString()
		=> FormattableString.Invariant($"{Columns}x{Rows}");
}
