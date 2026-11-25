// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.RemoteFiles.Sync;

/// <summary>The masks of <see cref="SyncOptions.Exclude"/>: what they may be made of, and the set that a synchronization asks about every entry.</summary>
internal static class SyncMasks
{
	/// <summary>Checks the masks as <see cref="SyncOptions"/> demands; the message names the mask that is not accepted.</summary>
	/// <exception cref="ArgumentException">A mask is empty, too long or holds a NUL, or there are too many.</exception>
	public static void Validate(IReadOnlyList<string> masks)
	{
		if (masks.Count > SyncOptions.MaxMasks)
			throw new ArgumentException($"There are more than {SyncOptions.MaxMasks} masks.", nameof(masks));

		foreach (string mask in masks)
			_ = Compile(mask);
	}

	public static SyncMaskSet Parse(IReadOnlyList<string> masks)
	{
		List<SyncMask> compiled = new(masks.Count);

		foreach (string mask in masks)
			compiled.Add(Compile(mask));

		return new SyncMaskSet([.. compiled]);
	}

	internal static SyncMask Compile(string? mask)
	{
		if (string.IsNullOrWhiteSpace(mask))
			throw new ArgumentException("A mask is empty.", nameof(mask));

		if (mask.Length > SyncOptions.MaxMaskLength)
			throw new ArgumentException($"A mask is longer than {SyncOptions.MaxMaskLength} characters.", nameof(mask));

		if (mask.Contains('\0', StringComparison.Ordinal))
			throw new ArgumentException("A mask holds a character that no name can hold.", nameof(mask));

		ReadOnlySpan<char> text = mask;
		bool directoriesOnly = false;

		// A mask that ends in a slash is for folders. One that starts with a slash is a path from the synchronized folder, which is where every path starts anyway.
		if (text[^1] is '/')
		{
			directoriesOnly = true;
			text = text[..^1];
		}

		bool anchored = text.Length > 0 && text[0] is '/';

		if (anchored)
			text = text[1..];

		if (text.Length is 0)
			throw new ArgumentException("A mask is empty.", nameof(mask));

		bool isPath = anchored || text.Contains('/');
		List<SyncMaskToken> tokens = new(text.Length);

		for (int i = 0; i < text.Length; i++)
		{
			switch (text[i])
			{
				case '*':
					{
						int run = 1;

						while (i + 1 < text.Length && text[i + 1] is '*')
						{
							run++;
							i++;
						}

						tokens.Add(new SyncMaskToken(run > 1 ? SyncMaskTokenKind.DoubleStar : SyncMaskTokenKind.Star, '*'));
						break;
					}

				case '?':
					tokens.Add(new SyncMaskToken(SyncMaskTokenKind.AnyOne, '?'));
					break;

				default:
					tokens.Add(new SyncMaskToken(SyncMaskTokenKind.Literal, char.ToUpperInvariant(text[i])));
					break;
			}
		}

		return new SyncMask([.. tokens], directoriesOnly, isPath);
	}
}

internal enum SyncMaskTokenKind : byte
{
	Literal,
	AnyOne,
	Star,
	DoubleStar,
}

internal readonly record struct SyncMaskToken(SyncMaskTokenKind Kind, char Character);

/// <summary>One mask, ready to be matched.</summary>
internal sealed class SyncMask(SyncMaskToken[] tokens, bool directoriesOnly, bool isPath)
{
	/// <summary>Whether the mask names folders only (it ended in a slash).</summary>
	public bool DirectoriesOnly { get; } = directoriesOnly;

	/// <summary>Whether the mask is a path from the synchronized folder (it holds a slash) and not a name.</summary>
	public bool IsPath { get; } = isPath;

	/// <summary>
	/// Whether the mask covers the text, whole: <c>?</c> is one character but a slash, <c>*</c> any run of characters without a slash, <c>**</c> any run, and case does not matter. The states of the match
	/// are the places in the mask that the text read so far can have reached, so that no mask can make the match slow.
	/// </summary>
	public bool Matches(string text)
	{
		int count = tokens.Length;
		Span<bool> states = stackalloc bool[(count + 1) * 2];
		Span<bool> current = states[..(count + 1)];
		Span<bool> next = states[(count + 1)..];

		current[0] = true;
		Close(current);

		foreach (char character in text)
		{
			next.Clear();
			char upper = char.ToUpperInvariant(character);

			for (int j = 0; j < count; j++)
			{
				if (!current[j])
					continue;

				switch (tokens[j].Kind)
				{
					case SyncMaskTokenKind.Literal:
						if (tokens[j].Character == upper)
							next[j + 1] = true;

						break;

					case SyncMaskTokenKind.AnyOne:
						if (character is not '/')
							next[j + 1] = true;

						break;

					case SyncMaskTokenKind.Star:
						if (character is not '/')
							next[j] = true;

						break;

					default:
						next[j] = true;
						break;
				}
			}

			Close(next);

			Span<bool> swap = current;
			current = next;
			next = swap;

			if (!AnyState(current))
				return false;
		}

		return current[count];
	}

	/// <summary>A star may be nothing: from a place before one the place after it is reached as well.</summary>
	private void Close(Span<bool> states)
	{
		for (int j = 0; j < tokens.Length; j++)
		{
			if (states[j] && tokens[j].Kind is SyncMaskTokenKind.Star or SyncMaskTokenKind.DoubleStar)
				states[j + 1] = true;
		}
	}

	private static bool AnyState(ReadOnlySpan<bool> states)
		=> states.Contains(true);
}

/// <summary>The masks of a synchronization.</summary>
internal sealed class SyncMaskSet(SyncMask[] masks)
{
	public static SyncMaskSet Empty { get; } = new([]);

	/// <summary>Whether an entry is left out.</summary>
	/// <param name="relativePath">The path from the synchronized folder, with <c>/</c>.</param>
	/// <param name="name">The last segment of the path.</param>
	/// <param name="isDirectory">Whether the entry is a folder (on either side).</param>
	public bool IsExcluded(string relativePath, string name, bool isDirectory)
	{
		foreach (SyncMask mask in masks)
		{
			if (mask.DirectoriesOnly && !isDirectory)
				continue;

			if (mask.Matches(mask.IsPath ? relativePath : name))
				return true;
		}

		return false;
	}
}
