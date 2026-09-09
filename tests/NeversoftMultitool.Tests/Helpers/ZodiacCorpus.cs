using System.Buffers.Binary;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Helpers;

internal static class ZodiacCorpus
{
    internal static byte[] ReadPrc(TestPaths paths)
    {
        var root = paths.SampleBuildsDir;
        Assert.SkipWhen(root == null || !File.Exists(Path.Combine(root, "mobile-catalog.json")),
            "Imported mobile corpus unavailable.");
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "mobile-catalog.json")));
        var variant = catalog.RootElement.GetProperty("variants").EnumerateArray().FirstOrDefault(value =>
            value.GetProperty("status").GetString() == "imported"
            && value.GetProperty("title").GetProperty("id").GetString() == "thps4-zodiac");
        Assert.SkipWhen(variant.ValueKind == JsonValueKind.Undefined, "Imported Zodiac corpus unavailable.");
        var directory = Path.Combine(root, variant.GetProperty("outputPath").GetString()!);
        return File.ReadAllBytes(Directory.GetFiles(directory, "*.prc", SearchOption.AllDirectories).Single());
    }

    internal static byte[] ReadMember(TestPaths paths, string name)
    {
        var root = paths.SampleBuildsDir;
        Assert.SkipWhen(root == null || !File.Exists(Path.Combine(root, "mobile-catalog.json")),
            "Imported mobile corpus unavailable.");
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "mobile-catalog.json")));
        var variants = catalog.RootElement.GetProperty("variants").EnumerateArray()
            .Where(variant => variant.GetProperty("status").GetString() == "imported"
                              && variant.GetProperty("title").GetProperty("id").GetString() == "thps4-zodiac")
            .ToArray();
        Assert.SkipWhen(variants.Length == 0, "Imported Zodiac corpus unavailable.");
        var directory = Path.Combine(root, variants[0].GetProperty("outputPath").GetString()!);
        var archive =
            File.ReadAllBytes(Directory.GetFiles(directory, "THSL.dat", SearchOption.AllDirectories).Single());
        var entry = ZodiacArchive.GetFileList(archive).Single(entry => entry.Name == name);
        return ZodiacLvc.Decompress(archive.AsSpan((int)entry.Offset, (int)entry.Size),
            TestContext.Current.CancellationToken);
    }

    internal static byte[] ReadGbaRom(TestPaths paths)
    {
        var root = paths.SampleBuildsDir;
        Assert.SkipWhen(root == null, "GBA corpus unavailable.");
        var directory = Directory.GetDirectories(root, "*Pro Skater 4*GBA*").FirstOrDefault();
        Assert.SkipWhen(directory == null, "THPS4 GBA corpus unavailable.");
        return File.ReadAllBytes(Directory.GetFiles(directory, "*.gba").Single());
    }

    internal static byte[] MinimalModel(int clips = 1)
    {
        var data = new byte[124 + clips * 4];
        "S3D\x06"u8.CopyTo(data);
        Word(data, 4, 16); // four-byte frame prefix + four padded s8 vertex triples
        Word(data, 8, 2);
        Word(data, 12, (uint)clips);
        data[16] = 3;
        data[20] = 1;
        Word(data, 24, 120);
        Word(data, 28, 124);
        Word(data, 32, 76);
        Word(data, 36, 88);
        Word(data, 56, 4);
        data[76] = 0;
        data[77] = 1;
        data[78] = 2;
        data[95] = 1;
        data[99] = 1;
        data[111] = 2;
        data[115] = 2;
        data[122] = 1;
        data[126] = 2;
        return data;
    }

    internal static byte[] Bank(params byte[][] models)
    {
        var bytes = new byte[models.Length * 4 + models.Sum(model => model.Length)];
        var cursor = models.Length * 4;
        for (var i = 0; i < models.Length; i++)
        {
            Word(bytes, i * 4, (uint)cursor);
            models[i].CopyTo(bytes, cursor);
            cursor += models[i].Length;
        }

        return bytes;
    }

    internal static byte[] LiteralLz77(byte[] model)
    {
        var data = new List<byte> { 0x10, (byte)model.Length, (byte)(model.Length >> 8), (byte)(model.Length >> 16) };
        for (var i = 0; i < model.Length; i += 8)
        {
            data.Add(0);
            data.AddRange(model.AsSpan(i, Math.Min(8, model.Length - i)).ToArray());
        }

        while (data.Count % 4 != 0)
        {
            data.Add(0);
        }

        return data.ToArray();
    }

    internal static void Word(byte[] data, int offset, uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset, 4), value);
    }

    internal static byte[] MinimalScene(ushort mapOpcode = 1)
    {
        var data = new byte[748];
        uint[] header = [44, 192, 224, 0, 0, 0, 236, 2, 2, 2, 3];
        for (var i = 0; i < header.Length; i++)
        {
            Word(data, i * 4, header[i]);
        }

        Word(data, 76, 0x10000002); // tile 1: red/green top corners
        Word(data, 104, 0x30000004); // blue/white bottom corners
        data.AsSpan(108, 64).Fill(5); // tile 2: yellow, 8bpp
        for (var i = 0; i < 16; i++)
        {
            data[176 + i] = (byte)i;
        }

        Word(data, 208, 1);
        Word(data, 212, 0x40000001);
        Word(data, 216, 0x80000001);
        Word(data, 220, 2);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(224, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(226, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(232, 2), mapOpcode);
        if (mapOpcode >> 14 >= 2)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(234, 2), 1);
        }

        ushort[] colours = [0, 0x001F, 0x03E0, 0x7C00, 0x7FFF, 0x03FF];
        for (var i = 0; i < colours.Length; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(236 + i * 2, 2), colours[i]);
        }

        return data;
    }
}