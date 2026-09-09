using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.Texture;

/// <summary>Project 8 / Proving Ground J2ME length-prefixed indexed image records.</summary>
public static class InfospaceImageBank
{
    private const int MaximumBankBytes = 64 * 1024 * 1024;
    private const int MaximumBankPixels = 16 * 1024 * 1024;

    public static bool IsCandidateFileName(string path)
    {
        var name = Path.GetFileName(path);
        return name.Length == 24 && name.StartsWith("resource_", StringComparison.OrdinalIgnoreCase) &&
               name.EndsWith("_type_00.bin", StringComparison.OrdinalIgnoreCase) &&
               char.IsAsciiDigit(name[9]) && char.IsAsciiDigit(name[10]) && char.IsAsciiDigit(name[11]) &&
               int.TryParse(name.AsSpan(9, 3), out var id) && id is >= 0 and <= 255;
    }

    public static string GetOutputDirectory(string outputRoot, string relativePath, bool createSubdirectories = true)
    {
        var parts = relativePath.Replace('\\', '/').Split("::");
        if (parts.Length > 1)
        {
            parts[0] = Path.GetFileName(parts[0]);
        }

        var path = string.Join('/', parts);
        if (!createSubdirectories)
        {
            path = Path.GetFileName(path);
        }

        return ArchiveExtractionPath.GetContainedPath(outputRoot, path + "_images", "Packed image output");
    }

    public static string CreateManifest(string source, byte[] data, IReadOnlyList<ImageRecord> records)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("source", source);
            writer.WriteString("sourceSha256", Convert.ToHexStringLower(SHA256.HashData(data)));
            writer.WriteString("logicalFrameMapping",
                "Physical image records only; companion offset tables and animation composition are separate.");
            writer.WriteStartArray("images");
            for (var index = 0; index < records.Count; index++)
            {
                var record = records[index];
                writer.WriteStartObject();
                writer.WriteNumber("index", index);
                writer.WriteString("file", record.FileName(index));
                writer.WriteNumber("offset", record.Offset);
                writer.WriteNumber("encodedLength", record.EncodedLength);
                writer.WriteNumber("width", record.Width);
                writer.WriteNumber("height", record.Height);
                writer.WriteNumber("paletteColors", record.PaletteColors);
                writer.WriteString("encoding", record.Encoding);
                writer.WriteBoolean("transparentIndexZero", record.TransparentIndexZero);
                writer.WriteString("rgbaSha256", Convert.ToHexStringLower(SHA256.HashData(record.Pixels)));
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    public static IReadOnlyList<ImageRecord> Read(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty || data.Length > MaximumBankBytes)
        {
            throw new InvalidDataException("Packed image bank is empty or exceeds 64 MiB.");
        }

        var images = new List<ImageRecord>();
        var offset = 0;
        var remainingPixels = MaximumBankPixels;
        while (offset < data.Length)
        {
            if (images.Count >= 4096)
            {
                throw new InvalidDataException("Packed image bank exceeds 4,096 physical records.");
            }

            if (data.Length - offset < 2)
            {
                throw new InvalidDataException("Packed image record length is truncated.");
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(data[offset..]);
            if (length == 0 || length > data.Length - offset - 2)
            {
                throw new InvalidDataException("Packed image record exceeds the bank bounds.");
            }

            var image = DecodeImage(data.Slice(offset + 2, length), offset, remainingPixels);
            images.Add(image);
            remainingPixels -= image.Width * image.Height;
            offset += length + 2;
        }

        return images;
    }

    public static Ps2TexResult Parse(byte[] data)
    {
        try
        {
            var images = Read(data);
            return new Ps2TexResult(images.Select((image, index) => new Ps2Texture((uint)image.Offset,
                image.Width, image.Height, 0, 0, image.Pixels, image.FileName(index))).ToList());
        }
        catch (InvalidDataException ex)
        {
            return Ps2TexResult.Fail(ex.Message);
        }
    }

    /// <summary>Decodes the same image body used inline by the game's sprite records.</summary>
    public static ImageRecord DecodeImage(ReadOnlySpan<byte> data, int sourceOffset = 0,
        int maximumPixels = MaximumBankPixels)
    {
        if (data.Length < 8)
        {
            throw new InvalidDataException("Packed image header is truncated.");
        }

        var width = BinaryPrimitives.ReadUInt16BigEndian(data);
        var height = BinaryPrimitives.ReadUInt16BigEndian(data[2..]);
        var count = (long)width * height;
        if (width is 0 or > 2048 || height is 0 or > 2048 || count > 1024 * 1024 || count > maximumPixels)
        {
            throw new InvalidDataException("Packed image dimensions exceed the decoded-pixel bounds.");
        }

        var colors = data[4] + 1;
        var position = 5 + colors * 3;
        if (position > data.Length)
        {
            throw new InvalidDataException("Packed image palette is truncated.");
        }

        var palette = data.Slice(5, colors * 3);
        var indices = new byte[(int)count];
        var output = 0;
        string encoding;
        if (colors == 2)
        {
            encoding = "two-color-nibble-runs";
            while (output < indices.Length)
            {
                var value = ReadByte(data, ref position);
                WriteRun(indices, ref output, 1, value >> 4, colors);
                WriteRun(indices, ref output, 0, value & 15, colors);
            }
        }
        else
        {
            var bits = colors switch { <= 2 => 1, <= 4 => 2, <= 16 => 4, _ => 8 };
            if (ReadByte(data, ref position) == 0)
            {
                encoding = $"indexed-rle-{bits}";
                while (output < indices.Length)
                {
                    var value = ReadByte(data, ref position);
                    var index = bits == 8 ? value : value >> (8 - bits);
                    var run = bits == 8
                        ? ReadByte(data, ref position) + 1
                        : (value & ((1 << (8 - bits)) - 1)) + 1;
                    WriteRun(indices, ref output, index, run, colors);
                }
            }
            else
            {
                encoding = $"packed-lsb-{bits}";
                var length = (indices.Length * bits + 7) / 8;
                if (length > data.Length - position)
                {
                    throw new InvalidDataException("Packed image indices are truncated.");
                }

                for (var pixel = 0; pixel < indices.Length; pixel++)
                {
                    var index = (data[position + pixel * bits / 8] >> (pixel * bits % 8)) & ((1 << bits) - 1);
                    WriteRun(indices, ref output, index, 1, colors);
                }

                position += length;
            }
        }

        if (position != data.Length)
        {
            throw new InvalidDataException("Packed image record has trailing bytes.");
        }

        // Both games emit a one-entry PNG tRNS chunk only when palette[0] is
        // exactly FF00FF. Equal colours in other palette slots stay opaque.
        var transparent = palette[0] == 255 && palette[1] == 0 && palette[2] == 255;
        var rgba = new byte[indices.Length * 4];
        for (var pixel = 0; pixel < indices.Length; pixel++)
        {
            var index = indices[pixel];
            palette.Slice(index * 3, 3).CopyTo(rgba.AsSpan(pixel * 4, 3));
            rgba[pixel * 4 + 3] = transparent && index == 0 ? (byte)0 : (byte)255;
        }

        return new ImageRecord(sourceOffset, data.Length, width, height, colors, encoding, transparent, rgba);
    }

    private static byte ReadByte(ReadOnlySpan<byte> data, ref int position)
    {
        if (position >= data.Length)
        {
            throw new InvalidDataException("Packed image pixels are truncated.");
        }

        return data[position++];
    }

    private static void WriteRun(Span<byte> indices, ref int position, int index, int length, int colors)
    {
        if (index >= colors || length > indices.Length - position)
        {
            throw new InvalidDataException(
                $"Packed image palette index {index} or pixel run {length} is out of range for {colors} colors.");
        }

        indices.Slice(position, length).Fill((byte)index);
        position += length;
    }

    public sealed record ImageRecord(
        int Offset,
        int EncodedLength,
        int Width,
        int Height,
        int PaletteColors,
        string Encoding,
        bool TransparentIndexZero,
        byte[] Pixels)
    {
        public string FileName(int index)
        {
            return $"image_{index:D3}_offset_{Offset:X6}.png";
        }
    }
}
