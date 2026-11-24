// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>The US THPS1 disc's level-select records in menu order.</summary>
internal static class Thps1PsxLevelCatalog
{
    internal const string ExecutableName = "SLUS_008.60";
    private const uint LoadAddress = 0x80010000;
    private const int ImageOffset = 0x800;
    private const int Table = 0x95B98;
    private const int Stride = 0x78;
    private const int Count = 9;

    internal sealed record Entry(int Index, string Name, string Location, string GeometryFile, string TriggerFile,
        string ObjectFile, string TextureFile, string MenuArtwork, string LoadingArtwork);

    internal static IReadOnlyList<Entry> Read(ReadOnlySpan<byte> executable)
    {
        if (executable.Length < Table + Count * Stride || !executable.StartsWith("PS-X EXE"u8) ||
            Word(executable, 0x18) != LoadAddress) return [];
        var imageSize = Word(executable, 0x1C);
        if (imageSize < Table + Count * Stride - ImageOffset || imageSize > executable.Length - ImageOffset)
            return [];
        executable = executable[..(ImageOffset + (int)imageSize)];
        if (Text(executable, Table + 0x14) != "SkWare_T" ||
            Text(executable, Table + (Count - 1) * Stride + 0x14) != "SkRos_T") return [];

        var parks = new Entry[Count];
        var geometry = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < Count; i++)
        {
            var row = Table + i * Stride;
            var name = Text(executable, row);
            var location = Text(executable, row + 4);
            var trigger = Text(executable, row + 0x14);
            var artwork = Text(executable, row + 0x24);
            var loading = Text(executable, row + 0x30);
            if (name is null || location is null || trigger is null || trigger.Length is < 4 or > 8 ||
                !trigger.EndsWith("_t", StringComparison.OrdinalIgnoreCase) ||
                !trigger[..^2].All(char.IsAsciiLetterOrDigit) || !BitmapName(artwork) || !BitmapName(loading))
                return [];
            // Each original trigger registers this single-player region with SpoolEnv (0x80).
            // The same trigger can register separate two-player and H-O-R-S-E regions.
            var stem = trigger[..^2].ToLowerInvariant();
            if (!geometry.Add(stem)) return [];
            parks[i] = new(i, name, location, stem + ".psx", stem + "_t.trg", stem + "_o.psx", stem + "_l.psx",
                artwork, loading);
        }
        return parks;
    }

    internal static bool TryMatch(IReadOnlyList<Entry> parks, string entryName, [NotNullWhen(true)] out Entry? park)
    {
        park = parks.FirstOrDefault(p => p.GeometryFile.Equals(entryName, StringComparison.OrdinalIgnoreCase));
        return park is not null;
    }

    private static bool BitmapName([NotNullWhen(true)] string? text) =>
        text is { Length: >= 5 and <= 12 } && text.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase) &&
        text[..^4].All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    private static uint Word(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);

    private static string? Text(ReadOnlySpan<byte> data, int field)
    {
        var address = Word(data, field);
        if (address < LoadAddress || address - LoadAddress >= data.Length - ImageOffset) return null;
        var bytes = data[(ImageOffset + (int)(address - LoadAddress))..];
        var length = bytes[..Math.Min(bytes.Length, 65)].IndexOf((byte)0);
        return length < 1 || bytes[..length].ContainsAnyExceptInRange((byte)0x20, (byte)0x7E)
            ? null : Encoding.ASCII.GetString(bytes[..length]);
    }
}
