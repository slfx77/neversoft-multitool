using System.Buffers.Binary;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Constructs explicit sector layouts without invoking the production demuxer.</summary>
internal static class StrStreamTestFixture
{
    /// <summary>Creates one normalized video sector with independently specified chunk metadata.</summary>
    /// <param name="number">Raw unsigned frame ID.</param><param name="index">Chunk index.</param><param name="count">Declared chunk count.</param>
    /// <param name="value">Allocated compressed-piece fill value.</param><param name="form2">Whether the piece contains 2292 instead of 2016 bytes.</param>
    /// <param name="width">Declared width.</param><param name="height">Declared height.</param><returns>A 2336-byte normalized sector.</returns>
    internal static byte[] Video(uint number, ushort index = 0, ushort count = 1, byte value = 1,
        bool form2 = false, ushort width = 16, ushort height = 16)
    {
        var data = new byte[2336];
        data[2] = form2 ? (byte)0x68 : (byte)0x48;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(8), 0x0160);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(10), 0x8001);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(12), index);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(14), count);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), number);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(24), width);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(26), height);
        data.AsSpan(40, form2 ? 2292 : 2016).Fill(value);
        data.AsSpan(form2 ? 2332 : 2056).Fill(0xEE);
        return data;
    }

    /// <summary>Creates one normalized audio sector with a distinguishable payload.</summary>
    /// <param name="value">Payload fill value.</param><returns>A 2336-byte sector whose audio bit is set.</returns>
    internal static byte[] Audio(byte value)
    {
        var data = new byte[2336];
        data.AsSpan().Fill(value);
        data[2] = 0x64;
        return data;
    }

    /// <summary>Concatenates complete normalized sectors with exact ordering.</summary>
    /// <param name="sectors">The independent sectors.</param><returns>A standard STR byte array.</returns>
    internal static byte[] Join(params byte[][] sectors)
    {
        var data = new byte[sectors.Sum(sector => sector.Length)];
        var position = 0;
        foreach (var sector in sectors)
        {
            sector.CopyTo(data, position);
            position += sector.Length;
        }
        return data;
    }

    /// <summary>Wraps normalized sectors in RIFF/CDXA with distinguishable discarded sync bytes.</summary>
    /// <param name="normalized">Whole 2336-byte sectors.</param><returns>A 44-byte RIFF header followed by raw 2352-byte sectors.</returns>
    internal static byte[] Riff(byte[] normalized)
    {
        var count = normalized.Length / 2336;
        var data = new byte[44 + count * 2352];
        "RIFF"u8.CopyTo(data);
        "CDXA"u8.CopyTo(data.AsSpan(8));
        for (var sector = 0; sector < count; sector++)
        {
            data.AsSpan(44 + sector * 2352, 16).Fill(0xCC);
            normalized.AsSpan(sector * 2336, 2336).CopyTo(data.AsSpan(60 + sector * 2352));
        }
        return data;
    }
}
