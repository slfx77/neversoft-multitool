// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;

/// <summary>Preserves the VIF batches in a PS2-layout ShadowVolume resource.</summary>
internal sealed record Ps2ShadowPacket(uint DmaTag, uint TagWord14, int LaneBytes, int PaddingBytes,
    IReadOnlyList<Ps2ShadowPacket.Batch> Batches)
{
    private const int HeaderBytes = 24;
    private const int MinimumBytes = 48;
    internal const int MaximumBytes = 32 + ushort.MaxValue * 16;

    internal sealed record Batch(int CommandOffset, int RecordCount, ReadOnlyMemory<byte> Records);

    internal static Ps2ShadowPacket Read(Stream input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!input.CanRead || !input.CanSeek || input.Position != 0 ||
            input.Length is < MinimumBytes or > MaximumBytes)
        {
            throw new InvalidDataException("Invalid PS2 shadow packet size.");
        }

        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes.AsSpan(0, HeaderBytes));
        var tag = Word(bytes, 16);
        var word14 = Word(bytes, 20);
        if (!bytes.AsSpan(0, 12).SequenceEqual("SHDWPS2 TEST"u8) || Word(bytes, 12) != 1 ||
            (tag >> 16) != 0x6000 || 32 + (tag & ushort.MaxValue) * 16 != bytes.Length ||
            word14 is not (0x00010000 or 0x00010001))
        {
            throw new InvalidDataException("Invalid PS2 shadow packet header.");
        }

        input.ReadExactly(bytes.AsSpan(HeaderBytes));
        var laneBytes = word14 == 0x00010001 ? 2 : 4;
        var unpackOpcode = laneBytes == 2 ? 0x6D008000u : 0x6C008000u;
        var batches = new List<Batch>();
        var offset = HeaderBytes;
        do
        {
            token.ThrowIfCancellationRequested();
            var remaining = bytes.Length - offset;
            if (remaining < 12)
            {
                throw new InvalidDataException("Incomplete PS2 shadow VIF batch.");
            }

            var unpack = Word(bytes, offset + 4);
            var count = (int)((unpack >> 16) & byte.MaxValue);
            var recordBytes = count * laneBytes * 4;
            if (count == 0 || unpack != (unpackOpcode | ((uint)count << 16)) ||
                Word(bytes, offset) != (0x04000000u | (uint)count) || remaining < recordBytes + 12 ||
                Word(bytes, offset + 8 + recordBytes) != 0x17000000)
            {
                throw new InvalidDataException($"Invalid PS2 shadow VIF batch at 0x{offset:X}.");
            }

            batches.Add(new Batch(offset, count, bytes.AsMemory(offset + 8, recordBytes)));
            offset += recordBytes + 12;
        }
        while (bytes.Length - offset > 12 || bytes.AsSpan(offset).ContainsAnyExcept((byte)0));

        return new Ps2ShadowPacket(tag, word14, laneBytes, bytes.Length - offset, batches.AsReadOnly());
    }

    private static uint Word(ReadOnlySpan<byte> bytes, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
}
