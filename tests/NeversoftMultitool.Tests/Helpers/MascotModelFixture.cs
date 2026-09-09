using System.Buffers.Binary;

namespace NeversoftMultitool.Tests.Helpers;

internal static class MascotModelFixture
{
    internal static byte[] Build(bool normals = true, bool conditionalQuad = false)
    {
        var bits = new List<int>();
        Put(0x0005424D, 32);
        Put(2, 8);
        Put(normals ? 2 : 0, 8);
        Put(3, 8);
        Put(1, 8);
        foreach (var value in new[] { 4, 1, 1, 2, 0, 0, 1, conditionalQuad ? 7 : 1, 0 })
        {
            Put(value, 16);
        }

        foreach (var value in new[] { 0, 0, 1, conditionalQuad ? 0 : 1 })
        {
            Put(value, 16);
        }

        if (conditionalQuad)
        {
            for (var i = 1; i < 7; i++)
            {
                foreach (var value in new[] { 0, 0, 0, i == 1 ? 1 : 0 })
                {
                    Put(value, 16);
                }
            }
        }

        Put(3, 8); // Four vertices, signed 8-bit components.
        foreach (var value in new[] { 0, 0, 0, 2, 0, 0, 0, 2, 0, 2, 2, 0 })
        {
            Put(value, 8);
        }

        Align();
        if (normals)
        {
            for (var axis = 0; axis < 4; axis++)
            {
                Put(64, 7);
                Put(axis, 3);
            }
        }

        Align();
        foreach (var value in new[] { 8, 3, 8, 0 })
        {
            Put(value, 8);
        }

        Put(0, 8);
        foreach (var value in new[] { 0, 1, 2 })
        {
            Put(value, 3);
        }

        foreach (var value in new[] { 0, 0, 2, 0, 0, 2 })
        {
            Put(value, 8);
        }

        Put(17, 8);
        foreach (var value in new[] { 0, 1, 2, 3 })
        {
            Put(value, 3);
        }

        foreach (var value in new[] { 0, 0, 2, 0, 0, 2, 2, 2 })
        {
            Put(value, 8);
        }

        Align();
        Put(2, 16);
        Put(-1, 16);
        foreach (var value in new[] { 0, -4096, 0, 10, 4096, 0, 0, 0, 0, 0, 4096, 0 })
        {
            Put(value, 16);
        }

        Put(2, 16);
        Put(0, 16);
        foreach (var value in new[] { 4096, 0, 0, 20, 0, 4096, 0, 0, 0, 0, 4096, 0 })
        {
            Put(value, 16);
        }

        for (var i = 0; i < 20; i++)
        {
            Put(i, 8);
        }

        var bytes = new byte[bits.Count / 8];
        for (var i = 0; i < bits.Count; i++)
        {
            bytes[i / 8] |= (byte)(bits[i] << (i & 7));
        }

        return bytes;

        void Put(int value, int count)
        {
            for (var i = 0; i < count; i++)
            {
                bits.Add((value >> i) & 1);
            }
        }

        void Align()
        {
            while ((bits.Count & 7) != 0)
            {
                bits.Add(0);
            }
        }
    }

    internal static byte[] Bmp()
    {
        // Two equal-RGB palette entries, but only palette index zero is keyed.
        var bytes = new byte[70];
        bytes[0] = (byte)'B';
        bytes[1] = (byte)'M';
        U32(2, bytes.Length);
        U32(10, 62);
        U32(14, 40);
        U32(18, 2);
        U32(22, 2);
        bytes[26] = 1;
        bytes[28] = 8;
        U32(46, 2);
        bytes[54] = bytes[58] = 30;
        bytes[55] = bytes[59] = 20;
        bytes[56] = bytes[60] = 10;
        bytes[62] = 1;
        bytes[63] = 0;
        bytes[66] = 0;
        bytes[67] = 1;
        return bytes;

        void U32(int at, int value)
        {
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(at), value);
        }
    }

    internal static byte[] ReplaceBits(byte[] source, int at, int count, int value)
    {
        var bytes = (byte[])source.Clone();
        for (var i = 0; i < count; i++)
        {
            bytes[(at + i) / 8] = (byte)((bytes[(at + i) / 8] & ~(1 << ((at + i) & 7)))
                                         | (((value >> i) & 1) << ((at + i) & 7)));
        }

        return bytes;
    }
}