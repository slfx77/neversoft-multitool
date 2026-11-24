// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Globalization;

namespace NeversoftMultitool.Core.Formats.Gba;

/// <summary>Resolves playable bodies and their adjacent skins from the Downhill Jam resource table.</summary>
internal static class GbaDhjRiderCatalog
{
    internal const int RecordSize = GbaDhjResources.EntryBytes;
    internal const int PreviewClip = 79;
    private const int BodyCount = 24;
    private const int PoseResource = GbaDhjSkin.ModelResourceBase - 1;
    private const int TableOffset = GbaDhjResources.TableAddress - 0x08000000;

    internal sealed record Rider(int Index, int RecordOffset, GbaDhjModel.ModelInfo Model)
    {
        internal string EntryName => string.Create(CultureInfo.InvariantCulture, $"models/{Index:D2}_rider.chr.gba");
        internal string DisplayName => FormatName(Index);
    }

    internal static string? TryGetDisplayName(string entryName)
    {
        const string suffix = "_rider.chr.gba";
        return entryName.Length == suffix.Length + 2 && entryName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(entryName.AsSpan(0, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < BodyCount
            ? FormatName(index) : null;
    }

    private static string FormatName(int index) => string.Create(CultureInfo.InvariantCulture,
        $"{(index < 10 ? "Pro" : "Custom")} rider {index:D2}");

    /// <summary>Identifies a renamed loose record without loading a cartridge per browser row.</summary>
    internal static string? ReadDisplayName(Stream cartridge, ReadOnlySpan<byte> record)
    {
        if (!cartridge.CanSeek || !LooksLikeRecord(record)) return null;
        const int start = TableOffset + GbaDhjSkin.ModelResourceBase * RecordSize;
        const int length = BodyCount * 2 * RecordSize;
        if (cartridge.Length < start + length) return null;
        Span<byte> header = stackalloc byte[0xB0];
        cartridge.Position = 0;
        cartridge.ReadExactly(header);
        if (!GbaDhjCourse.IsDownhillJam(header)) return null;
        Span<byte> entries = stackalloc byte[length];
        cartridge.Position = start;
        cartridge.ReadExactly(entries);
        string? match = null;
        for (var index = 0; index < BodyCount; index++)
        {
            if (!record.SequenceEqual(entries.Slice(index * 2 * RecordSize, RecordSize))) continue;
            if (match is not null) return null;
            match = FormatName(index);
        }
        return match;
    }

    internal static bool LooksLikeRecord(ReadOnlySpan<byte> record) =>
        record.Length == RecordSize && BinaryPrimitives.ReadUInt32LittleEndian(record) == GbaDhjResources.RawKind &&
        BinaryPrimitives.ReadUInt32LittleEndian(record[4..]) > GbaDhjModel.HeaderSize + GbaDhjSkin.ModelHeaderInJbog &&
        BinaryPrimitives.ReadUInt32LittleEndian(record[12..]) == 0;

    internal static IReadOnlyList<Rider> List(ReadOnlySpan<byte> rom, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!GbaDhjCourse.IsDownhillJam(rom)) return [];
        var resources = GbaDhjResources.Read(rom);
        var riders = new List<Rider>(BodyCount);
        for (var index = 0; index < BodyCount; index++)
        {
            token.ThrowIfCancellationRequested();
            var id = GbaDhjSkin.ModelResourceBase + 2 * index;
            if (id + 1 >= resources.Count) break;
            var body = resources[id];
            var skin = resources[id + 1];
            if (body.IsCompressed || body.Size < GbaDhjSkin.ModelHeaderInJbog + GbaDhjModel.HeaderSize ||
                !skin.IsCompressed || skin.Size < sizeof(uint) || body.DataOffset + body.Size != skin.DataOffset ||
                !rom.Slice(body.DataOffset, 4).SequenceEqual("JBOG"u8)) continue;
            var header = body.DataOffset + GbaDhjSkin.ModelHeaderInJbog;
            var model = GbaDhjModel.TryReadModel(rom[..(skin.DataOffset + sizeof(uint))], header, index);
            if (model is null || model.EndOffset != skin.DataOffset + sizeof(uint)) continue;
            riders.Add(new Rider(index, TableOffset + id * RecordSize, model));
        }
        return riders;
    }

    internal static Rider? TryResolve(ReadOnlySpan<byte> rom, ReadOnlySpan<byte> record, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!LooksLikeRecord(record)) return null;
        Rider? match = null;
        foreach (var rider in List(rom, token))
        {
            if (!rom.Slice(rider.RecordOffset, RecordSize).SequenceEqual(record)) continue;
            if (match is not null) return null;
            match = rider;
        }
        return match;
    }

    internal static GbaDhjModel.PoseLibraryInfo? ReadPoses(ReadOnlySpan<byte> rom)
    {
        if (!GbaDhjCourse.IsDownhillJam(rom)) return null;
        var resources = GbaDhjResources.Read(rom);
        if (resources.Count <= PoseResource || resources[PoseResource] is not { IsCompressed: false } block) return null;
        var end = block.DataOffset + block.Size;
        var library = GbaDhjModel.TryReadPoseLibrary(rom[..end], block.DataOffset);
        return library is not null && library.ClipOffsets[^1] + library.ClipFrameCounts[^1] * GbaDhjModel.PoseRecordSize == end
            ? library : null;
    }
}
