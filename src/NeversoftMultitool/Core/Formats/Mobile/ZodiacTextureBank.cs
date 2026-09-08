using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.Formats.Gba;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Named palette/art pairs in Zodiac THPS4's decompressed textures.lvc.</summary>
public static class ZodiacTextureBank
{
    private const int NameBytes = 48;
    private const int RecordBytes = 52;

    /// <summary>Decodes a compatible indexed page or a source-proven 128x128 direct-colour overlay.</summary>
    public static DecodedImage DecodeImage(Entry entry, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (entry.IsGbaPage)
        {
            return new DecodedImage(64, 64, DecodePage(entry).ToRgba());
        }

        if (!entry.IsOverlay)
        {
            throw new NotSupportedException($"Unsupported Zodiac texture representation: {entry.Name}");
        }

        var words = ZodiacHalfwordRle.Decompress(entry.Art, token);
        var rgba = new byte[128 * 128 * 4];
        for (var i = 0; i < words.Length / 2; i++)
        {
            var colour = BinaryPrimitives.ReadUInt16LittleEndian(words.AsSpan(i * 2, 2));
            for (var channel = 0; channel < 3; channel++)
            {
                var value = (colour >> (channel * 5)) & 31;
                rgba[i * 4 + channel] = (byte)((value << 3) | (value >> 2));
            }

            rgba[i * 4 + 3] = colour == 0x7C1F ? (byte)0 : (byte)255;
        }

        return new DecodedImage(128, 128, rgba);
    }

    /// <summary>Reads the explicit 48-byte labels and terminal LAST_LABEL record.</summary>
    public static IReadOnlyList<Entry> Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4 + 3 * RecordBytes || BinaryPrimitives.ReadUInt32LittleEndian(data) != NameBytes)
        {
            throw new InvalidDataException("Invalid Zodiac texture label width");
        }

        var first = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(4 + NameBytes, 4));
        if (first < 4 + 3 * RecordBytes || first >= data.Length || (first - 4) % RecordBytes != 0)
        {
            throw new InvalidDataException("Invalid Zodiac texture directory size");
        }

        var count = (int)(first - 4) / RecordBytes;
        if (count > 8193 || count % 2 != 1)
        {
            throw new InvalidDataException("Invalid Zodiac texture pair count");
        }

        var labels = new string[count];
        var offsets = new int[count];
        var unique = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < count; i++)
        {
            var at = 4 + i * RecordBytes;
            var field = data.Slice(at, NameBytes);
            var length = field.IndexOf((byte)0);
            if (length < 1 || field[length..].ContainsAnyExcept((byte)0))
            {
                throw new InvalidDataException("Invalid Zodiac texture label terminator");
            }

            foreach (var character in field[..length])
            {
                if (!(character is >= (byte)'a' and <= (byte)'z' or >= (byte)'A' and <= (byte)'Z'
                        or >= (byte)'0' and <= (byte)'9' or (byte)'_'))
                {
                    throw new InvalidDataException("Invalid Zodiac texture label character");
                }
            }

            labels[i] = Encoding.ASCII.GetString(field[..length]);
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(at + NameBytes, 4));
            if (!unique.Add(labels[i]) || offset > data.Length || offset % 4 != 0
                || (i > 0 && offset <= offsets[i - 1]))
            {
                throw new InvalidDataException("Invalid Zodiac texture offset order, alignment or duplicate label");
            }

            offsets[i] = (int)offset;
        }

        if (labels[^1] != "LAST_LABEL" || offsets[^1] != data.Length)
        {
            throw new InvalidDataException("Zodiac texture sentinel does not close at end of bank");
        }

        var entries = new List<Entry>((count - 1) / 2);
        for (var i = 0; i < count - 1; i += 2)
        {
            const string paletteSuffix = "_pal_start";
            if (!labels[i].EndsWith(paletteSuffix, StringComparison.Ordinal))
            {
                throw new InvalidDataException("Zodiac texture pair is missing its palette label");
            }

            var name = labels[i][..^paletteSuffix.Length];
            if (name.Length == 0 || labels[i + 1] != name + "_comp_bin_start")
            {
                throw new InvalidDataException("Zodiac texture palette and art labels disagree");
            }

            var palette = data[offsets[i]..offsets[i + 1]];
            var art = data[offsets[i + 1]..offsets[i + 2]];
            if (palette.Length < 4 || palette.Length > 516 || art.Length < 4)
            {
                throw new InvalidDataException("Invalid Zodiac palette or art length");
            }

            entries.Add(new Entry(name, offsets[i], palette.ToArray(), offsets[i + 1], art.ToArray()));
        }

        return entries;
    }

    /// <summary>
    ///     Decodes a verified 64x64 GBA-compatible indexed page. Index zero is
    ///     transparent; remaining indices directly address the stored BGR555 palette.
    ///     Type 0x50 overlays have a different representation; use DecodeImage for those.
    /// </summary>
    public static GbaRiderPage DecodePage(Entry entry)
    {
        if (!entry.IsGbaPage)
        {
            throw new NotSupportedException($"Texture {entry.Name} is not a 64x64 GBA-compatible page");
        }

        if (!GbaBiosRle.TryDecompress(entry.Art, 0, out var pixels, out var used)
            || ((used + 3) & ~3) != entry.Art.Length)
        {
            throw new InvalidDataException($"Invalid RLE stream for texture {entry.Name}");
        }

        var colours = Math.Min(256, entry.Palette.Length / 2);
        var palette = new ushort[256];
        for (var i = 0; i < colours; i++)
        {
            palette[i] = BinaryPrimitives.ReadUInt16LittleEndian(entry.Palette.AsSpan(i * 2, 2));
        }

        foreach (var pixel in pixels)
        {
            if (pixel >= colours)
            {
                throw new InvalidDataException($"Texture {entry.Name} indexes beyond its palette");
            }
        }

        return new GbaRiderPage(pixels, palette, []);
    }

    /// <summary>
    ///     Composites explicitly selected GBA-compatible parts, using THPS4's
    ///     proven shared palette windows. This does not infer Zodiac's runtime outfit.
    /// </summary>
    public static GbaRiderPage BuildPage(IReadOnlyList<Entry> entries,
        IEnumerable<(int PartId, string Name)> selection)
    {
        int[] sizes = [24, 8, 16, 16, 8, 24, 72];
        var indices = new byte[4096];
        var palette = new ushort[256];
        var painted = new List<GbaRiderPart>();
        foreach (var (partId, name) in selection)
        {
            if (partId < 0 || partId >= sizes.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(selection), "Part id must be in 0..6");
            }

            var entry = entries.SingleOrDefault(entry => entry.Name == name)
                        ?? throw new InvalidDataException($"Texture bank is missing selected part {name}");
            var page = DecodePage(entry);
            var start = 160 + (partId is 0 or 6 ? 0 : sizes.Take(partId).Sum());
            var colours = page.Palette.AsSpan(1, sizes[partId]).ToArray();
            colours.CopyTo(palette, start);
            for (var i = 0; i < indices.Length; i++)
            {
                var pixel = page.Indices[i];
                if (pixel > sizes[partId])
                {
                    throw new InvalidDataException($"Texture {name} does not fit part {partId}'s palette window");
                }

                if (pixel != 0)
                {
                    indices[i] = (byte)(pixel + start - 1);
                }
            }

            painted.Add(new GbaRiderPart(partId, 0, 0, 64, 64, start, colours, page.Indices));
        }

        if (painted.Count == 0)
        {
            throw new ArgumentException("At least one texture part must be selected", nameof(selection));
        }

        return new GbaRiderPage(indices, palette, painted);
    }

    public sealed record Entry(
        string Name,
        int PaletteOffset,
        byte[] Palette,
        int ArtOffset,
        byte[] Art)
    {
        public byte Codec => Art[0];
        public int DecodedSize => Art[1] | (Art[2] << 8) | (Art[3] << 16);
        public bool IsGbaPage => Codec == 0x30 && DecodedSize == GbaRiderPage.Size * GbaRiderPage.Size;
        public bool IsOverlay => Codec == 0x50 && DecodedSize == 128 * 128 * 2;
    }

    public sealed record DecodedImage(int Width, int Height, byte[] Rgba);
}
