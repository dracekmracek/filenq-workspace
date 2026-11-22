// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers;
using System.Numerics;

namespace FilenQ.Terminal.Tests;

/// <summary>
/// A pool that remembers what was rented from it and what came back, and how. The buffers of a terminal hold what was typed (a password among it) and what
/// was printed, so that every one of them comes back once, and cleared, is something to check rather than to assume. Like the shared pool it hands out
/// arrays that are longer than asked for, and that are not empty: code that takes the length of an array for the length of its data, or that relies on
/// zeros, shows.
/// </summary>
internal sealed class RecordingArrayPool : ArrayPool<byte>
{
	/// <summary>What a fresh array is filled with: anything but zero.</summary>
	public const byte Dirt = 0xA5;

	private readonly object _gate = new();
	private readonly Dictionary<byte[], int> _returns = new(ReferenceEqualityComparer.Instance);
	private readonly List<string> _problems = [];
	private int _rented;
	private int _returned;

	/// <summary>How many arrays were rented so far.</summary>
	public int Rented
	{
		get
		{
			lock (_gate)
				return _rented;
		}
	}

	/// <summary>How many arrays are out now: rented and not given back.</summary>
	public int Outstanding
	{
		get
		{
			lock (_gate)
				return _returns.Count(static pair => pair.Value is 0);
		}
	}

	/// <summary>What was done wrong with the arrays so far: a return that was not cleared, a second return, an array that is not from this pool.</summary>
	public IReadOnlyList<string> Problems
	{
		get
		{
			lock (_gate)
				return [.. _problems];
		}
	}

	/// <summary>How many arrays were given back so far.</summary>
	public int Returned
	{
		get
		{
			lock (_gate)
				return _returned;
		}
	}

	/// <summary>Fails when anything was done wrong with an array so far, and says what.</summary>
	public void AssertNothingWentWrong()
		=> Assert.AreEqual(string.Empty, string.Join(" ", Problems), "what was done wrong with the arrays of the pool");

	/// <inheritdoc/>
	public override byte[] Rent(int minimumLength)
	{
		byte[] array = new byte[Math.Max(16, (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(minimumLength, 1)))];

		Array.Fill(array, Dirt);

		lock (_gate)
		{
			_returns.Add(array, 0);
			_rented++;
		}

		return array;
	}

	/// <inheritdoc/>
	public override void Return(byte[] array, bool clearArray = false)
	{
		ArgumentNullException.ThrowIfNull(array);

		lock (_gate)
		{
			if (!_returns.TryGetValue(array, out int times))
			{
				_problems.Add($"An array of {array.Length} bytes came back that was not rented from this pool.");

				return;
			}

			_returns[array] = times + 1;
			_returned++;

			if (times > 0)
				_problems.Add($"An array of {array.Length} bytes came back more than once.");

			if (!clearArray)
				_problems.Add($"An array of {array.Length} bytes came back without being cleared.");
			else
				Array.Clear(array);
		}
	}
}
