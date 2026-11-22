// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers.Binary;

namespace FilenQ.Connections.Keys;

/// <summary>Reads the fields of an SSH wire blob (RFC 4251, section 5). It reads only what is there: a length that reaches beyond the data is refused, never followed.</summary>
internal ref struct SshBlobReader
{
	private ReadOnlySpan<byte> _remaining;

	public SshBlobReader(ReadOnlySpan<byte> data)
	{
		_remaining = data;
	}

	public readonly bool AtEnd
		=> _remaining.IsEmpty;

	/// <summary>Reads a <c>byte</c>.</summary>
	public bool TryReadByte(out byte value)
	{
		value = default;

		if (_remaining.IsEmpty)
			return false;

		value = _remaining[0];
		_remaining = _remaining[1..];

		return true;
	}

	/// <summary>Reads a <c>uint32</c>: four bytes, the most significant first.</summary>
	public bool TryReadUInt32(out uint value)
	{
		value = default;

		if (_remaining.Length < sizeof(uint))
			return false;

		value = BinaryPrimitives.ReadUInt32BigEndian(_remaining);
		_remaining = _remaining[sizeof(uint)..];

		return true;
	}

	/// <summary>Reads a <c>string</c> (also an <c>mpint</c>, which has the same frame): a 32-bit length and that many bytes.</summary>
	public bool TryReadString(out ReadOnlySpan<byte> value)
	{
		value = default;

		if (_remaining.Length < sizeof(uint))
			return false;

		uint length = BinaryPrimitives.ReadUInt32BigEndian(_remaining);

		if (length > _remaining.Length - sizeof(uint))
			return false;

		value = _remaining.Slice(sizeof(uint), (int)length);
		_remaining = _remaining[(sizeof(uint) + (int)length)..];

		return true;
	}
}
