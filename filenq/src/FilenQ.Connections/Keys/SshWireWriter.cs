// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace FilenQ.Connections.Keys;

/// <summary>
/// Writes the data types of the SSH wire format (RFC 4251 section 5): <c>uint32</c>, <c>string</c> and <c>mpint</c>. It holds private key material, so a buffer that it
/// gives up when it grows, and the one it ends with, are overwritten with zeros (<see cref="Clear"/>).
/// </summary>
internal sealed class SshWireWriter
{
	private byte[] _buffer;
	private int _length;

	public SshWireWriter(int capacity = 256)
	{
		_buffer = new byte[capacity];
	}

	public int Length
		=> _length;

	public SshWireWriter WriteByte(byte value)
	{
		Reserve(1);
		_buffer[_length++] = value;

		return this;
	}

	public SshWireWriter WriteUInt32(uint value)
	{
		Reserve(sizeof(uint));
		BinaryPrimitives.WriteUInt32BigEndian(_buffer.AsSpan(_length), value);
		_length += sizeof(uint);

		return this;
	}

	/// <summary>Writes the bytes as they are, without a length.</summary>
	public SshWireWriter WriteRaw(ReadOnlySpan<byte> value)
	{
		Reserve(value.Length);
		value.CopyTo(_buffer.AsSpan(_length));
		_length += value.Length;

		return this;
	}

	/// <summary>Writes a <c>string</c>: the length as a <c>uint32</c> and the bytes.</summary>
	public SshWireWriter WriteString(ReadOnlySpan<byte> value)
	{
		WriteUInt32((uint)value.Length);

		return WriteRaw(value);
	}

	/// <summary>Writes a <c>string</c> from text, in UTF-8.</summary>
	public SshWireWriter WriteString(string value)
	{
		int count = Encoding.UTF8.GetByteCount(value);
		WriteUInt32((uint)count);
		Reserve(count);
		_length += Encoding.UTF8.GetBytes(value, _buffer.AsSpan(_length));

		return this;
	}

	/// <summary>
	/// Writes an <c>mpint</c> from the big-endian bytes of a non-negative number: without leading zeros, and with one zero byte in front when the first bit is set, so
	/// that the number does not read as a negative one. Zero is an empty <c>string</c>.
	/// </summary>
	public SshWireWriter WriteMpint(ReadOnlySpan<byte> unsignedBigEndian)
	{
		int start = 0;

		while (start < unsignedBigEndian.Length && unsignedBigEndian[start] == 0)
			start++;

		ReadOnlySpan<byte> significant = unsignedBigEndian.Slice(start);

		if (significant.IsEmpty)
			return WriteUInt32(0);

		bool needsPadding = (significant[0] & 0x80) != 0;
		WriteUInt32((uint)(significant.Length + (needsPadding ? 1 : 0)));

		if (needsPadding)
			WriteByte(0);

		return WriteRaw(significant);
	}

	public ReadOnlySpan<byte> AsSpan()
		=> _buffer.AsSpan(0, _length);

	public byte[] ToArray()
		=> AsSpan().ToArray();

	/// <summary>Overwrites what was written with zeros and starts again from empty.</summary>
	public void Clear()
	{
		CryptographicOperations.ZeroMemory(_buffer);
		_length = 0;
	}

	private void Reserve(int count)
	{
		if (_length + count <= _buffer.Length)
			return;

		byte[] bigger = new byte[Math.Max(_buffer.Length * 2, _length + count)];
		_buffer.AsSpan(0, _length).CopyTo(bigger);
		CryptographicOperations.ZeroMemory(_buffer);
		_buffer = bigger;
	}
}
