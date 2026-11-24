// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>The fixed parks in menu order on the original US THPS1 and THPS2 discs.</summary>
internal static class ThpsPsxLevelCatalog
{
    internal const string Thps1ExecutableName = "SLUS_008.60";
    internal const string Thps2ExecutableName = "SLUS_010.66";
    private const uint LoadAddress = 0x80010000;
    private const int ImageOffset = 0x800;

    private sealed record Layout(string ExecutableName, int Table, int Stride, int Count, int MenuArtworkOffset,
        string FirstTrigger, string LastTrigger);

    private static readonly Layout Thps1 = new(Thps1ExecutableName, 0x95B98, 0x78, 9, 0x24, "SkWare_T", "SkRos_T");
    // THPS2 levelsel.bin reads +0x40 for the level photo and +0x30 for the alternate s2rend artwork.
    // Its eleventh row is the custom park editor and has no fixed single-player trigger.
    private static readonly Layout Thps2 = new(Thps2ExecutableName, 0xA8C44, 0x174, 10, 0x40, "SkHan_T", "SkHvn_T");
    private static readonly Layout[] Layouts = [Thps1, Thps2];

    internal sealed record Entry(int Index, string Name, string Location, string GeometryFile, string TriggerFile,
        string ObjectFile, string TextureFile, string MenuArtwork, string LoadingArtwork)
    {
        internal string? SourceExecutable { get; init; }
    }

    internal static IReadOnlyList<Entry> Read(ReadOnlySpan<byte> executable, string? executableName = null)
    {
        if (executable.Length < ImageOffset || !executable.StartsWith("PS-X EXE"u8) ||
            Word(executable, 0x18) != LoadAddress) return [];
        var imageSize = Word(executable, 0x1C);
        if (imageSize > executable.Length - ImageOffset) return [];
        executable = executable[..(ImageOffset + (int)imageSize)];
        foreach (var layout in Layouts)
        {
            if (executableName is not null && !layout.ExecutableName.Equals(executableName, StringComparison.OrdinalIgnoreCase))
                continue;
            if (executable.Length >= layout.Table + layout.Count * layout.Stride &&
                Text(executable, layout.Table + 0x14) == layout.FirstTrigger &&
                Text(executable, layout.Table + (layout.Count - 1) * layout.Stride + 0x14) == layout.LastTrigger)
                return ReadRows(executable, layout);
        }
        return [];
    }

    private static Entry[] ReadRows(ReadOnlySpan<byte> executable, Layout layout)
    {
        var parks = new Entry[layout.Count];
        var geometry = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < parks.Length; i++)
        {
            var row = layout.Table + i * layout.Stride;
            var name = Text(executable, row);
            var location = Text(executable, row + 4);
            var trigger = Text(executable, row + 0x14);
            var artwork = Text(executable, row + layout.MenuArtworkOffset);
            var loading = Text(executable, row + 0x30);
            if (name is null || location is null || trigger is null || trigger.Length is < 4 or > 8 ||
                !trigger.EndsWith("_t", StringComparison.OrdinalIgnoreCase) ||
                !trigger[..^2].All(char.IsAsciiLetterOrDigit) || !BitmapName(artwork) || !BitmapName(loading))
                return [];
            if (layout == Thps2 && i == 9 && location == " ") location = string.Empty;
            // Each original trigger registers this single-player region with SpoolEnv (0x80).
            // The same trigger can register separate two-player and H-O-R-S-E regions.
            var stem = trigger[..^2].ToLowerInvariant();
            if (!geometry.Add(stem)) return [];
            parks[i] = new(i, name, location, stem + ".psx", stem + "_t.trg", stem + "_o.psx", stem + "_l.psx",
                artwork, loading) { SourceExecutable = layout.ExecutableName };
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
