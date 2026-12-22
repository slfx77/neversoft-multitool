// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Reads the fields of a scene one after another.</summary>
/// <param name="data">The file.</param>
/// <param name="isBigEndian">Whether its numbers have the byte order of the GameCube.</param>
/// <param name="format">What error messages call the file.</param>
internal sealed class Thps4PcSceneReader(byte[] data, bool isBigEndian = false, string format = "THPS4 PC scene")
{
    private int Offset { get; set; }
    public long Remaining => data.LongLength - Offset;

    public byte ReadByte(string field)
    {
        Require(1, field);
        return data[Offset++];
    }

    public sbyte ReadSByte(string field)
    {
        return unchecked((sbyte)ReadByte(field));
    }

    public bool ReadBoolean(string field)
    {
        var value = ReadByte(field);
        if (value > 1)
        {
            throw new InvalidDataException($"{format} {field} is {value}, expected 0 or 1");
        }

        return value != 0;
    }

    public short ReadInt16(string field)
    {
        return unchecked((short)ReadUInt16(field));
    }

    public ushort ReadUInt16(string field)
    {
        Require(2, field);
        var value = isBigEndian
            ? BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(Offset, 2))
            : BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(Offset, 2));
        Offset += 2;
        return value;
    }

    public int ReadInt32(string field)
    {
        return unchecked((int)ReadUInt32(field));
    }

    public uint ReadUInt32(string field)
    {
        Require(4, field);
        var value = isBigEndian
            ? BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(Offset, 4))
            : BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(Offset, 4));
        Offset += 4;
        return value;
    }

    public float ReadFiniteSingle(string field)
    {
        var value = ReadSingle(field);
        if (!float.IsFinite(value))
        {
            throw new InvalidDataException($"{format} {field} is not finite");
        }

        return value;
    }

    private float ReadSingle(string field)
    {
        return BitConverter.Int32BitsToSingle(ReadInt32(field));
    }

    public Vector2 ReadSanitizedVector2(string field)
    {
        var x = ReadSingle($"{field} X");
        var y = ReadSingle($"{field} Y");
        return new Vector2(
            float.IsFinite(x) ? x : 0f,
            float.IsFinite(y) ? y : 0f);
    }

    public Vector3 ReadVector3(string field)
    {
        return new Vector3(
            ReadFiniteSingle($"{field} X"),
            ReadFiniteSingle($"{field} Y"),
            ReadFiniteSingle($"{field} Z"));
    }

    public Matrix4x4 ReadMatrix4X4(string field)
    {
        return new Matrix4x4(
            ReadFiniteSingle($"{field} M11"), ReadFiniteSingle($"{field} M12"),
            ReadFiniteSingle($"{field} M13"), ReadFiniteSingle($"{field} M14"),
            ReadFiniteSingle($"{field} M21"), ReadFiniteSingle($"{field} M22"),
            ReadFiniteSingle($"{field} M23"), ReadFiniteSingle($"{field} M24"),
            ReadFiniteSingle($"{field} M31"), ReadFiniteSingle($"{field} M32"),
            ReadFiniteSingle($"{field} M33"), ReadFiniteSingle($"{field} M34"),
            ReadFiniteSingle($"{field} M41"), ReadFiniteSingle($"{field} M42"),
            ReadFiniteSingle($"{field} M43"), ReadFiniteSingle($"{field} M44"));
    }

    public int ReadCount(
        string field,
        long minimumRecordBytes,
        long reserveBytes = 0)
    {
        var raw = ReadUInt32(field);
        return ValidateCount(raw, field, minimumRecordBytes, reserveBytes);
    }

    public int ReadNonZeroCount(
        string field,
        long minimumRecordBytes,
        long reserveBytes = 0)
    {
        var raw = ReadUInt32(field);
        if (raw == 0)
        {
            throw new InvalidDataException($"{format} {field} must be nonzero");
        }

        return ValidateCount(raw, field, minimumRecordBytes, reserveBytes);
    }

    public void Skip(long count, string field)
    {
        Require(count, field);
        Offset = checked(Offset + (int)count);
    }

    public void RequireEnd(string field)
    {
        if (Remaining != 0)
        {
            throw new InvalidDataException(
                $"{format} has {Remaining} trailing bytes after {field}");
        }
    }

    private int ValidateCount(
        uint raw,
        string field,
        long minimumRecordBytes,
        long reserveBytes)
    {
        if (raw > int.MaxValue)
        {
            throw new InvalidDataException($"{format} {field} {raw} is too large");
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(minimumRecordBytes);

        var available = Remaining - reserveBytes;
        if (available < 0 || raw * minimumRecordBytes > available)
        {
            throw new InvalidDataException(
                $"{format} {field} {raw} exceeds the remaining payload");
        }

        return (int)raw;
    }

    private void Require(long count, string field)
    {
        if (count < 0 || count > Remaining)
        {
            throw new InvalidDataException(
                $"{format} {field} overruns the payload at 0x{Offset:X} " +
                $"({count} bytes requested, {Remaining} remain)");
        }
    }
}
