// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>The fixed parks in menu order on the original US THPS1 through THPS4 discs.</summary>
internal static class ThpsPsxLevelCatalog
{
    internal const string Thps1ExecutableName = "SLUS_008.60";
    internal const string Thps2ExecutableName = "SLUS_010.66";
    internal const string Thps3ExecutableName = "SLUS_014.19";
    internal const string Thps4ExecutableName = "SLUS_014.85";
    private const uint LoadAddress = 0x80010000;
    private const int ImageOffset = 0x800;

    private sealed record Layout(string ExecutableName, int Table, int Stride, int Count, int? MenuArtworkOffset,
        string FirstTrigger, string LastTrigger, int TriggerOffset = 0x14, int AlternateArtworkOffset = 0x30,
        string GeometrySuffix = ".psx");

    private static readonly Layout Thps1 = new(Thps1ExecutableName, 0x95B98, 0x78, 9, 0x24, "SkWare_T", "SkRos_T");
    // THPS2 levelsel.bin reads +0x40 for the level photo and +0x30 for the alternate s2rend artwork.
    // Its eleventh row is the custom park editor and has no fixed single-player trigger.
    private static readonly Layout Thps2 = new(Thps2ExecutableName, 0xA8C44, 0x174, 10, 0x40, "SkHan_T", "SkHvn_T");
    // THPS3 levelsel.bin at 0x3A20 indexes the +0x40 photograph by 0x174-byte rows.
    // Downhill reuses Suburbia's image. The following editor row has an empty trigger.
    private static readonly Layout Thps3 = new(Thps3ExecutableName, 0xA9C04, 0x174, 9, 0x40, "aafoun_T", "aadnhl_T");
    // THPS4's active menu selects a separate indexed photo. The +0x24 pointer still names legacy artwork.
    private static readonly Layout Thps4 = new(Thps4ExecutableName, 0xABE68, 0x68, 8, null, "a1col_T", "a9xxx_T",
        TriggerOffset: 0x10, AlternateArtworkOffset: 0x24, GeometrySuffix: "_g.psx");
    private static readonly Layout[] Layouts = [Thps1, Thps2, Thps3, Thps4];

    internal static IEnumerable<string> ExecutableNames => Layouts.Select(layout => layout.ExecutableName);

    internal sealed record Entry(int Index, string Name, string Location, string GeometryFile, string TriggerFile,
        string ObjectFile, string TextureFile, string MenuArtwork, string AlternateArtwork)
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
                Text(executable, layout.Table + layout.TriggerOffset) == layout.FirstTrigger &&
                Text(executable, layout.Table + (layout.Count - 1) * layout.Stride + layout.TriggerOffset) == layout.LastTrigger)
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
            var location = Text(executable, row + 4, allowEmpty: layout == Thps3);
            var trigger = Text(executable, row + layout.TriggerOffset);
            var artwork = layout.MenuArtworkOffset is { } photoOffset
                ? Text(executable, row + photoOffset) : Thps4MenuArtwork(i, trigger);
            var alternate = Text(executable, row + layout.AlternateArtworkOffset);
            if (name is null || location is null || trigger is null || trigger.Length is < 4 or > 8 ||
                !trigger.EndsWith("_t", StringComparison.OrdinalIgnoreCase) ||
                !trigger[..^2].All(char.IsAsciiLetterOrDigit) || !BitmapName(artwork) || !BitmapName(alternate))
                return [];
            if (layout == Thps2 && i == 9 && location == " ") location = string.Empty;
            // Each original trigger registers this single-player region with SpoolEnv (0x80).
            // The same trigger can register separate two-player and H-O-R-S-E regions.
            var stem = trigger[..^2].ToLowerInvariant();
            if (!geometry.Add(stem)) return [];
            parks[i] = new(i, name, location, stem + layout.GeometrySuffix, stem + "_t.trg", stem + "_o.psx", stem + "_l.psx",
                artwork, alternate) { SourceExecutable = layout.ExecutableName };
        }
        return parks;
    }

    private static string? Thps4MenuArtwork(int row, string? trigger)
    {
        // levelsel.bin +0x1BD0..1C38 loads a%x_img.bmp, skipping slot 4.
        // +0x2E24..2EA4 binds the selected row to the same slot; each fixed trigger carries its ID.
        var digit = (char)('1' + row + (row >= 3 ? 1 : 0));
        return trigger is { Length: >= 2 } && trigger[0] is 'a' or 'A' && trigger[1] == digit
            ? $"a{digit}_img.bmp" : null;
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

    private static string? Text(ReadOnlySpan<byte> data, int field, bool allowEmpty = false)
    {
        var address = Word(data, field);
        if (address < LoadAddress || address - LoadAddress >= data.Length - ImageOffset) return null;
        var bytes = data[(ImageOffset + (int)(address - LoadAddress))..];
        var length = bytes[..Math.Min(bytes.Length, 65)].IndexOf((byte)0);
        if (length == 0 && allowEmpty) return string.Empty;
        return length < 1 || bytes[..length].ContainsAnyExceptInRange((byte)0x20, (byte)0x7E)
            ? null : Encoding.ASCII.GetString(bytes[..length]);
    }
}
