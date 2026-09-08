using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Gba;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Zodiac THPS4's offset-addressed S3D06 model bank, after LVC decompression.</summary>
public static class ZodiacModelBank
{
    /// <summary>
    ///     Reads the complete bank. Each model is raw S3D06 or a bounded GBA BIOS
    ///     LZ77 stream; the latter allows only its observed zero alignment padding.
    /// </summary>
    public static IReadOnlyList<Entry> Parse(ReadOnlySpan<byte> data, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (data.Length < 8)
        {
            throw new InvalidDataException("Truncated Zodiac model directory");
        }

        var first = BinaryPrimitives.ReadUInt32LittleEndian(data);
        if (first < 8 || first % 4 != 0 || first > 1024 * 4 || first >= data.Length)
        {
            throw new InvalidDataException("Invalid Zodiac model directory size");
        }

        var count = (int)first / 4;
        var offsets = new int[count + 1];
        for (var i = 0; i < count; i++)
        {
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(i * 4, 4));
            if (offset >= data.Length || offset % 4 != 0 || (i > 0 && offset <= offsets[i - 1]))
            {
                throw new InvalidDataException("Invalid Zodiac model offset order or alignment");
            }

            offsets[i] = (int)offset;
        }

        offsets[count] = data.Length;
        var entries = new List<Entry>(count);
        for (var i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            var stored = data[offsets[i]..offsets[i + 1]];
            var compressed = stored[0] == 0x10;
            var encodedSize = stored.Length;
            byte[] payload;
            if (compressed)
            {
                if (!GbaBiosLz77.TryDecompress(stored, 0, out payload, out encodedSize, 1)
                    || ((encodedSize + 3) & ~3) != stored.Length
                    || stored[encodedSize..].ContainsAnyExcept((byte)0))
                {
                    throw new InvalidDataException($"Invalid LZ77 stream for Zodiac model {i}");
                }
            }
            else
            {
                payload = stored.ToArray();
            }

            var model = GbaThps4RiderModel.TryParsePayload(payload, i, (uint)offsets[i], compressed)
                        ?? throw new InvalidDataException($"Invalid S3D06 payload for Zodiac model {i}");
            entries.Add(new Entry(i, offsets[i], stored.Length, encodedSize, model));
        }

        return entries;
    }

    public sealed record Entry(
        int Index,
        int Offset,
        int StoredSize,
        int EncodedSize,
        GbaThps4RiderModel.ModelInfo Model);
}
