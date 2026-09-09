using System.Buffers.Binary;
using System.Text;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Small authored streams; this fixture only writes framing, never invokes production parsing.</summary>
internal static class SmafFixture
{
    internal static byte[] Voice => Convert.FromHexString("430300000000011000F0FC0014F0F00006F7");

    internal static byte[] Join(params byte[][] parts)
    {
        return parts.SelectMany(p => p).ToArray();
    }

    internal static byte[] Duration(int ticks)
    {
        return ticks < 128 ? [(byte)ticks] : [(byte)(128 | (ticks - 128) >> 7), (byte)((ticks - 128) & 127)];
    }

    internal static byte[] Control(int family, int value, int delta = 0, int channel = 0)
    {
        return Join(Duration(delta), [0, (byte)(channel * 64 + 48 + family), (byte)value]);
    }

    internal static byte[] Short(int family, int value, int delta = 0, int channel = 0)
    {
        return Join(Duration(delta), [0, (byte)(channel * 64 + family * 16 + value)]);
    }

    internal static byte[] Note(int note = 1, int octave = 0, int delta = 0, int gate = 1, int channel = 0)
    {
        return Join(Duration(delta), [(byte)(channel * 64 + octave * 16 + note)], Duration(gate));
    }

    internal static byte[] Direct(int register, int value, int delta = 0, int channel = 0)
    {
        return Join(Duration(delta), [255, 240, 6, 0x43, 3, 0x90, (byte)(register * 16 + channel), (byte)value, 247]);
    }

    internal static byte[] Nop(int delta = 1)
    {
        return Join(Duration(delta), [255, 0]);
    }

    internal static byte[] Sequence(params byte[][] events)
    {
        return Join(Join(events), new byte[4]);
    }

    internal static byte[] Chunk(string id, byte[] data)
    {
        var result = new byte[data.Length + 8];
        Encoding.Latin1.GetBytes(id).CopyTo(result, 0);
        BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(4), data.Length);
        data.CopyTo(result, 8);
        return result;
    }

    internal static byte[] Track(int number, byte[] sequence, byte[][]? voices = null, byte[]? header = null,
        int? stop = null)
    {
        voices ??= number == 1 ? [Voice] : [];
        var seek = Encoding.Latin1.GetBytes("st:\0\0\0\0,sp:\0\0\0\0,");
        BinaryPrimitives.WriteInt32BigEndian(seek.AsSpan(11), stop ?? sequence.Length - 4);
        var setup = Join(voices.Select(v => Join([255, 240, (byte)v.Length], v)).ToArray());
        return Chunk("MTR" + (char)number,
            Join(header ?? [0, 0, 2, 2, 0x33, 0x33], Chunk("MspI", seek), Chunk("Mtsu", setup),
                Chunk("Mtsq", sequence)));
    }

    internal static byte[] Score(params byte[][] tracks)
    {
        return Rechecksum(Chunk("MMMD", Join(Chunk("CNTI", [0, 1, 1, 0, 0]), Join(tracks), new byte[2])));
    }

    internal static byte[] Rechecksum(byte[] bytes)
    {
        var crc = 65535;
        foreach (var value in bytes.AsSpan(0, bytes.Length - 2))
        {
            crc ^= value << 8;
            for (var b = 0; b < 8; b++)
            {
                crc = ((crc << 1) ^ ((crc & 32768) == 0 ? 0 : 0x1021)) & 65535;
            }
        }

        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(bytes.Length - 2), (ushort)(crc ^ 65535));
        return bytes;
    }
}