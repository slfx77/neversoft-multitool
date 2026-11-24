// SPDX-License-Identifier: 0BSD

using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gba;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Models.Catalog;
using Slfx77.Multitool.Core.Models.Export;
using Slfx77.Multitool.Core.Models.Sources;
using Slfx77.Multitool.Media.IO;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Reads a carved level record against its original GBA cartridge and prepares the ordinary map document.</summary>
internal sealed class GbaLevelModelSourceReader : IModelSourceReader, IModelSourceFormatMetadataProvider
{
    private const int MaximumRomBytes = 32 * 1024 * 1024;
    private const int RomBase = 0x08000000;

    public string FormatId => "nmt.gba.level";
    public bool SupportsInspectionWithoutPixelDecoding => false;

    public ModelSourceFormatMetadata FormatMetadata { get; } = new("Game Boy Advance park",
        ["THPS2", "THPS3", "THPS4", "Underground", "Underground 2", "American Sk8land", "Downhill Jam"],
        SceneUnits.Unknown, "Isometric maps use sixteen document units per game unit. Downhill Jam retains its original coordinate scale. Physical scale is unknown.",
        [
            new("source", "Original carved level record and sibling rom.gbarom",
                "The level record must match a unique entry in the cartridge's level table."),
            new("geometry", "Isometric park surface or polygonal Downhill Jam course",
                "Isometric maps use sampled collision and registered artwork. Downhill Jam supplies indexed course faces and palette texture pages. Full native detail retains the original record.")
        ]);

    internal static bool IsRecordSize(long size) =>
        size is GbaLevelCarver.LevelRecordSize or GbaThps3LevelArt.LevelRecordStride or GbaLaterLevelArt.ArtRecordStride or GbaDhjCourse.HeaderSize;

    public ModelProbeResult Probe(ModelSourceCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        if (!candidate.IsComplete || candidate.Length is { } length && length != candidate.ContentLength ||
            !MatchesLayout(candidate.Content))
            return ModelProbeResult.NotAModel;

        return new ModelProbeResult(ModelProbeKind.Supported, ModelProbeConfidence.Tentative,
            new ModelProbeEvidence(0, candidate.ContentLength, "Compact GBA park record with the expected binary layout."));
    }

    private static bool MatchesLayout(ReadOnlySpan<byte> record)
    {
        switch (record.Length)
        {
            case GbaDhjCourse.HeaderSize:
                return GbaDhjCourseCatalog.LooksLikeRecord(record);
            case GbaLaterLevelArt.ArtRecordStride:
                for (var offset = 0; offset < 0x18; offset += 4)
                    if (!IsPointer(record, offset)) return false;
                return Word(record, 0x18) < 0x10000000;
            case GbaThps3LevelArt.LevelRecordStride:
                return Half(record, 0) is >= 32 and <= 1024 && Half(record, 2) is >= 32 and <= 1024 &&
                    Word(record, 4) is > 0 and <= 0x4000 && IsPointer(record, 8) && IsPointer(record, 0xC) &&
                    IsPointer(record, 0x10) && IsPointer(record, 0x20) && Word(record, 0x20) + 512 == Word(record, 8);
            case GbaLevelCarver.LevelRecordSize:
                return Half(record, 0x13C) is > 0 and <= 256 && Half(record, 0x13E) is > 0 and <= 256 &&
                    IsPointer(record, 0x140) && IsPointer(record, 0x144) && IsPointer(record, 0x148) && IsPointer(record, 0x14C);
            default:
                return false;
        }
    }

    private static uint Word(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
    private static ushort Half(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
    private static bool IsPointer(ReadOnlySpan<byte> data, int offset) => Word(data, offset) is >= RomBase and < RomBase + MaximumRomBytes;

    public ModelReadResult Read(ModelSourceItem item, ModelReadContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(item);
        cancellationToken.ThrowIfCancellationRequested();
        if (!ReferenceEquals(context.Item.Source, item.Source) || context.Item.Reference != item.Reference)
            throw new ArgumentException("The GBA reader requires the context's exact source occurrence.", nameof(item));
        if (context.Purpose == ModelReadPurpose.Inspection)
            throw new NotSupportedException("Preparing GBA park geometry and textures requires the original cartridge data.");

        var record = SourceFileRead.ReadToEndBytes(context.Input, GbaLevelCarver.LevelRecordSize, cancellationToken);
        if (item.Length is { } length && length != record.Length || !MatchesLayout(record))
            throw new InvalidDataException("The source does not contain a complete GBA level record.");
        var cartridge = ResolveCartridge(context, cancellationToken);
        if (cartridge.Length > MaximumRomBytes) throw new InvalidDataException("The GBA cartridge exceeds 32 MiB.");
        byte[] rom;
        using (var stream = cartridge.OpenReadAsync(cancellationToken).AsTask().GetAwaiter().GetResult())
            rom = SourceFileRead.ReadToEndBytes(stream, MaximumRomBytes, cancellationToken);
        if (cartridge.Length is { } expected && rom.LongLength != expected)
            throw new InvalidDataException("The cartridge length differs from the companion entry.");
        var match = FindLevel(rom, record, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var document = match.Course is { } course
            ? GbaDhjCourseGeometryWriter.BuildCourse(rom, course, GbaDhjCourseCatalog.DisplayName(course.Index), cancellationToken)
            : BuildIsometricPark(record, rom, match);
        var full = context.NativeDetail == ModelNativeDetail.Full;
        var identity = item.Reference.ToString();
        var metadata = WriteMetadata(rom.AsSpan(0xAC, 4), match);
        var state = new SceneElementRef(SceneElementKind.Document);
        ReadOnlyMemory<byte>? rawRecord = full ? new ReadOnlyMemory<byte>(record) : (ReadOnlyMemory<byte>?)null;
        SceneNativeState[] sourceStates =
        [
            new(state, "nmt.gba.levelRecord", 1, metadata, new SceneSourceLocation(identity, "record", 0, record.Length, item.Reference), rawRecord),
            new(state, "nmt.gba.cartridgeRecord", 1, metadata,
                new SceneSourceLocation(cartridge.Reference.ToString(), "record", match.CarvedOffset, record.Length, cartridge.Reference))
        ];
        if (!GbaLevelSceneAdapter.TryAdaptForInspection(document, identity, out var scene, out var reason, cancellationToken, sourceStates))
            throw new InvalidDataException(reason);

        var evidence = match.Course is { } downhill
            ? $"Original course polygons and texture pages. The cartridge contains {downhill.ObjectCount} placed objects whose models are unresolved."
            : "Original compact park record and its unique entry in the cartridge table.";
        var coverage = new ModelSourceCoverage(item.Reference, evidence,
            [new("record", "gba.level-record"), new("cartridgeRecord", "gba.cartridge-record-reference")],
            [new("record", full ? ModelSourceCoverageKind.NativeOnly : ModelSourceCoverageKind.Dropped,
                full ? "The complete carved record is retained." : "Packed record bytes require full native detail."),
             new("cartridgeRecord", ModelSourceCoverageKind.NativeOnly, "The original cartridge entry and record offsets are retained.")],
            cancellationToken);
        return new ModelReadResult(scene, coverage);
    }

    private static ModelDocument BuildIsometricPark(byte[] record, byte[] rom, LevelRecord match)
    {
        var levelName = $"level{match.Index}";
        var location = "";
        if (record.Length == GbaLevelCarver.LevelRecordSize)
        {
            var level = GbaLevelCarver.ListLevels(rom)[match.Index];
            levelName = level.Name;
            location = level.Location;
        }
        var native = new GbaLevelNativeSource(record, rom, match.ParentOffset, levelName, location);
        var document = ModelDocument.CreateNative(levelName, ModelSourceKind.GbaLevel, native);
        GbaLevelGeometryWriter.Populate(document, native);
        return document;
    }

    private static ModelSourceItem ResolveCartridge(ModelReadContext context, CancellationToken token)
    {
        var item = context.Item;
        var directory = Path.GetDirectoryName(item.Reference.Path);
        var candidates = context.CompanionResolver(item, GbaLevelCarver.RomEntryName, token).AsTask().GetAwaiter().GetResult();
        ModelSourceItem? found = null;
        foreach (var candidate in candidates)
        {
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(item.Source, candidate.Source) ||
                !item.Source.PathComparer.Equals(Path.GetDirectoryName(candidate.Reference.Path), directory) ||
                !GbaLevelCarver.RomEntryName.Equals(Path.GetFileName(candidate.Reference.Path), StringComparison.OrdinalIgnoreCase))
                continue;
            if (found is not null) throw new InvalidDataException("Multiple rom.gbarom companions match this level.");
            found = candidate;
        }
        return found ?? throw new InvalidDataException("Place the original rom.gbarom beside the carved GBA level record.");
    }

    private static string WriteMetadata(ReadOnlySpan<byte> gameCode, LevelRecord record)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("gameCode", Encoding.ASCII.GetString(gameCode));
            writer.WriteNumber("levelIndex", record.Index);
            writer.WriteNumber("parentRecordOffset", record.ParentOffset);
            if (record.Course is { } course)
                writer.WriteNumber("placedObjectCount", course.ObjectCount);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static LevelRecord FindLevel(byte[] rom, byte[] record, CancellationToken token)
    {
        if (rom.Length < 0xC0 || !rom.AsSpan(4, 4).SequenceEqual(new byte[] { 0x24, 0xFF, 0xAE, 0x51 }))
            throw new InvalidDataException("The rom.gbarom companion lacks the original GBA cartridge header.");
        if (record.Length == GbaDhjCourse.HeaderSize)
        {
            var course = GbaDhjCourseCatalog.TryResolve(rom, record, token)
                ?? throw new InvalidDataException("The course record does not match a unique course in the Downhill Jam cartridge resource table.");
            return new LevelRecord(course.Index, course.HeaderOffset, course.HeaderOffset, course);
        }
        IEnumerable<LevelRecord> entries = record.Length switch
        {
            GbaLaterLevelArt.ArtRecordStride => GbaLaterLevelArt.FindLevels(rom)
                .Select(l => new LevelRecord(l.Index, l.ArtRecordOffset, l.LevelRecordOffset)),
            GbaThps3LevelArt.LevelRecordStride => GbaThps3LevelArt.FindLevels(rom)
                .Select(l => new LevelRecord(l.Index, l.LevelRecordOffset, l.LevelRecordOffset)),
            _ => GbaLevelImages.FindLevels(rom).Select((l, index) =>
            {
                var offset = (int)(l.RecordAddress - RomBase) - 0x144;
                return new LevelRecord(index, offset, offset);
            })
        };
        LevelRecord? found = null;
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if (entry.CarvedOffset < 0 || entry.CarvedOffset > rom.Length - record.Length ||
                !rom.AsSpan(entry.CarvedOffset, record.Length).SequenceEqual(record)) continue;
            if (found.HasValue) throw new InvalidDataException("This record matches multiple levels in rom.gbarom.");
            found = entry;
        }
        return found ?? throw new InvalidDataException("The level record does not belong to the level table in this rom.gbarom.");
    }

    internal static ModelMemoryEstimate EstimateMemory(ModelInputItem input) =>
        new(input.Source.Length ?? GbaLevelCarver.LevelRecordSize, 2L * 1024 * 1024 * 1024 + 2L * MaximumRomBytes,
            "A 32 MiB cartridge, decoded artwork up to 8192 square, its coverage and the prepared collision geometry.");

    private readonly record struct LevelRecord(int Index, int CarvedOffset, int ParentOffset, GbaDhjCourse.CourseInfo? Course = null);
}
