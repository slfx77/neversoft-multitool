// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>
///     The fixed parks in menu order on the original US THPS1 through THPS4 discs, and the in-game level names of
///     every PlayStation build whose executable carries a level table.
/// </summary>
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
        executable = Image(executable);
        if (executable.IsEmpty)
        {
            return [];
        }
        foreach (var layout in Layouts)
        {
            if (executableName is not null && !layout.ExecutableName.Equals(executableName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (executable.Length >= layout.Table + layout.Count * layout.Stride &&
                Text(executable, layout.Table + layout.TriggerOffset) == layout.FirstTrigger &&
                Text(executable, layout.Table + (layout.Count - 1) * layout.Stride + layout.TriggerOffset) == layout.LastTrigger)
            {
                return ReadRows(executable, layout);
            }
        }
        return [];
    }

    /// <summary>Where the fixed park rows sit, for readers of the rows' other fields.</summary>
    /// <param name="executable">The whole PS-X EXE file.</param>
    /// <returns>
    ///     The executable the rows belong to, the file offset of the first row in the trimmed image, the row stride and
    ///     the park count; null when the executable carries no fixed park table.
    /// </returns>
    internal static (string ExecutableName, int Table, int Stride, int Count)? Rows(ReadOnlySpan<byte> executable)
    {
        if (Read(executable) is not [{ SourceExecutable: { } name }, ..])
        {
            return null;
        }
        var layout = Layouts.First(candidate => candidate.ExecutableName == name);
        return (name, layout.Table, layout.Stride, layout.Count);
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

    /// <summary>Reads the in-game level names an original PlayStation executable lists, in table order.</summary>
    /// <param name="executable">The whole PS-X EXE file.</param>
    /// <param name="includeSkaterDetails">Whether to return the additional verified Tony Hawk level fields.</param>
    /// <returns>The US THPS1-4 parks from their fixed tables, otherwise the one table found by its row shape, or none.</returns>
    /// <remarks>A name only labels a file; it never makes the file one of the fixed parks above.</remarks>
    internal static IReadOnlyList<PsxLevelName> ReadNames(ReadOnlySpan<byte> executable, bool includeSkaterDetails = false)
    {
        var parks = Read(executable);
        if (parks.Count > 0)
        {
            if (!includeSkaterDetails)
            {
                return [.. parks.Select(park => new PsxLevelName(park.Index, park.Name, park.GeometryFile))];
            }

            var layout = Layouts.Single(candidate => candidate.ExecutableName == parks[0].SourceExecutable);
            var fixedImage = Image(executable);
            var names = new PsxLevelName[parks.Count];
            foreach (var park in parks)
            {
                var row = layout.Table + park.Index * layout.Stride;
                var details = layout == Thps4
                    ? new PsxSkaterLevelDetails(park.Location, park.TriggerFile, null, null, null)
                    : ReadSkaterDetails(fixedImage, row, park.Location, park.TriggerFile);
                names[park.Index] = new PsxLevelName(park.Index, park.Name, park.GeometryFile)
                {
                    SkaterDetails = details with
                    {
                        MenuArtwork = park.MenuArtwork,
                        AlternateArtwork = park.AlternateArtwork,
                        MedalScores = details.Competition == true ? ReadMedalScores(fixedImage, row) : null,
                        // Retail THPS1 checks both threshold words in the loop at 0x80067098.
                        TapesToUnlock = layout == Thps1 ? Word(fixedImage, row + 0x3C) : null,
                        MedalsToUnlock = layout == Thps1 ? Word(fixedImage, row + 0x40) : null
                    }
                };
            }
            return names;
        }
        var image = Image(executable);
        if (image.IsEmpty)
        {
            return [];
        }
        return PsxLevelNameTable.Read(image, includeSkaterDetails);
    }

    /// <summary>Reads the VAB name and the competition and initial lock fields in the THPS1–3 row layout.</summary>
    internal static PsxSkaterLevelDetails ReadSkaterDetails(ReadOnlySpan<byte> image, int row, string location,
        string triggerFile) =>
        new(location, triggerFile, Text(image, row + 8), ReadFlag(image, row + 0xC), ReadFlag(image, row + 0x10));

    // Retail US judging routines read +0x18, +0x1C and +0x20 in SLUS_008.60 around 0x8007445C,
    // SLUS_010.66 at 0x8007D014 and SLUS_014.19 at 0x8007EA64.
    private static PsxMedalScores? ReadMedalScores(ReadOnlySpan<byte> image, int row)
    {
        var gold = Word(image, row + 0x18);
        var silver = Word(image, row + 0x1C);
        var bronze = Word(image, row + 0x20);
        return gold >= silver && silver >= bronze && bronze > 0 ? new PsxMedalScores(gold, silver, bronze) : null;
    }

    private static bool? ReadFlag(ReadOnlySpan<byte> image, int field) => Word(image, field) switch
    {
        0 => false,
        1 => true,
        _ => null
    };

    /// <summary>Finds the row whose trigger loads this geometry file; the first row wins, as in the game's own search.</summary>
    /// <param name="names">The rows of one executable's level table.</param>
    /// <param name="entryName">The geometry file name, compared without regard to case.</param>
    /// <param name="name">The matching row.</param>
    /// <returns>True when a row names the file.</returns>
    internal static bool TryMatchName(IReadOnlyList<PsxLevelName> names, string entryName,
        [NotNullWhen(true)] out PsxLevelName? name)
    {
        name = names.FirstOrDefault(row => row.GeometryFile.Equals(entryName, StringComparison.OrdinalIgnoreCase));
        return name is not null;
    }

    /// <summary>Trims a PS-X EXE to the image its header declares.</summary>
    /// <param name="executable">The whole executable file.</param>
    /// <returns>The header and image, or empty when the file is not a PS-X EXE loaded at 0x80010000.</returns>
    internal static ReadOnlySpan<byte> Image(ReadOnlySpan<byte> executable)
    {
        if (executable.Length < ImageOffset || !executable.StartsWith("PS-X EXE"u8) ||
            Word(executable, 0x18) != LoadAddress)
        {
            return ReadOnlySpan<byte>.Empty;
        }
        var imageSize = Word(executable, 0x1C);
        return imageSize > executable.Length - ImageOffset
            ? ReadOnlySpan<byte>.Empty
            : executable[..(ImageOffset + (int)imageSize)];
    }

    private static bool BitmapName([NotNullWhen(true)] string? text) =>
        text is { Length: >= 5 and <= 12 } && text.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase) &&
        text[..^4].All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    internal static uint Word(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);

    /// <summary>Reads the printable string an image pointer field addresses.</summary>
    /// <param name="data">The trimmed executable image.</param>
    /// <param name="field">The file offset of the pointer.</param>
    /// <param name="allowEmpty">Whether an empty string is returned rather than rejected.</param>
    /// <param name="maximumLength">The largest allowed printable string in bytes.</param>
    /// <returns>The string, or null for an invalid image pointer, length or character.</returns>
    internal static string? Text(ReadOnlySpan<byte> data, int field, bool allowEmpty = false, int maximumLength = 64)
    {
        var address = Word(data, field);
        if (address < LoadAddress || address - LoadAddress >= data.Length - ImageOffset) return null;
        var bytes = data[(ImageOffset + (int)(address - LoadAddress))..];
        return PrintableText(bytes, allowEmpty, maximumLength);
    }

    internal static string? PrintableText(ReadOnlySpan<byte> bytes, bool allowEmpty, int maximumLength)
    {
        var length = bytes[..Math.Min(bytes.Length, maximumLength + 1)].IndexOf((byte)0);
        if (length == 0 && allowEmpty) return string.Empty;
        return length < 1 || bytes[..length].ContainsAnyExceptInRange((byte)0x20, (byte)0x7E)
            ? null : Encoding.ASCII.GetString(bytes[..length]);
    }
}
