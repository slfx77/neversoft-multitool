using System.Runtime.CompilerServices;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Detection;

namespace NeversoftMultitool;

/// <summary>Builds model and level rows from carved GBA records and their original ROM companion.</summary>
internal static class GbaMeshRows
{
    // A cartridge's carved archive lives as long as its scan. Retain only the roster names.
    private static readonly ConditionalWeakTable<ArchiveAssetBackend, Dictionary<string, string>> Thps3Names = new();

    internal static IEnumerable<MeshFileEntry> ScanFolderCartridges(IEnumerable<string> paths, string folder,
        ExploreSourceLifetime owner, Action report, CancellationToken token, bool namedSkatersOnly = false)
    {
        foreach (var path in paths)
        {
            var archive = owner.OpenFolderGbaCartridge(path, token);
            if (archive is not null)
            {
                var relativeRom = Path.GetRelativePath(folder, path);
                foreach (var member in archive.Entries)
                {
                    token.ThrowIfCancellationRequested();
                    var kind = MeshTypeDetector.DetectByName(member.Name).Kind;
                    if (kind is not (MeshFileKind.GbaLevel or MeshFileKind.GbaModel)) continue;
                    if (namedSkatersOnly && (kind != MeshFileKind.GbaModel || !IsRosterRecord(member.Size)))
                        continue;
                    var row = TryCreate(new ArchiveAssetSource(archive, member), kind,
                        $"{path}::{member.FullName}", $"{relativeRom}::{member.FullName}");
                    if (row is not null) yield return row;
                }
            }
            report();
        }
    }

    // Both AT3E and AT6E use 0x44-byte named profiles; the companion selects the game.
    internal static bool IsRosterRecord(long size) =>
        size is GbaSkaterModel.CharacterRecordSize or GbaThps4ProRoster.RecordSize or GbaS3DProRoster.RecordSize
            or GbaDhjRiderCatalog.RecordSize;

    internal static MeshFileEntry? TryCreate(AssetSource source, MeshFileKind kind, string displayPath, string relativePath)
    {
        try
        {
            var record = source.ReadBytes();
            var size = record.Length;
            var isCourse = kind == MeshFileKind.GbaLevel && size == GbaDhjCourse.HeaderSize;
            if (isCourse && !GbaDhjCourseCatalog.LooksLikeRecord(record)) return null;
            var isDhjRider = kind == MeshFileKind.GbaModel && size == GbaDhjRiderCatalog.RecordSize;
            if (isDhjRider && !GbaDhjRiderCatalog.LooksLikeRecord(record)) return null;
            var count = (kind, size) switch
            {
                (MeshFileKind.GbaLevel, _) when GbaLevelModelSourceReader.IsRecordSize(size) => 1,
                (MeshFileKind.GbaModel, GbaDhjRiderCatalog.RecordSize) => GbaDhjModel.GroupCount,
                (MeshFileKind.GbaModel, GbaSkaterModel.CharacterRecordSize) => GbaSkaterModel.SubObjectCount,
                (MeshFileKind.GbaModel, GbaThps3RiderModel.DirectoryRecordSize) => 2,
                (MeshFileKind.GbaModel, GbaThps4ProRoster.RecordSize) => 3, // THPS4; THPS3 has two parts.
                (MeshFileKind.GbaModel, GbaThps4RiderModel.DirectoryRecordSize) => GbaThps4RiderModel.MaxParts,
                (MeshFileKind.GbaModel, GbaS3DModel.HeaderSize or GbaS3DProRoster.RecordSize) => GbaS3DModel.MaxParts,
                _ => 0
            };
            if (count == 0 || !source.CompanionExists(GbaLevelCarver.RomEntryName)) return null;
            string? browserName = null;
            if (isDhjRider)
            {
                if (source is ArchiveAssetSource { Backend.Type: ArchiveAssetType.Gba })
                    browserName = GbaDhjRiderCatalog.TryGetDisplayName(source.EntryName);
                else
                {
                    using var cartridge = source.TryOpenCompanion(GbaLevelCarver.RomEntryName, 32L * 1024 * 1024);
                    if (cartridge is not null) browserName = GbaDhjRiderCatalog.ReadDisplayName(cartridge, record);
                }
            }
            else if (kind == MeshFileKind.GbaModel && size == GbaThps3ProRoster.RecordSize &&
                     IsThps3Profile(source, record, out browserName))
            {
                if (browserName is null) return null;
                count = 2; // Body and deck.
            }
            else if (isCourse && GbaDhjCourseCatalog.TryGetIndex(source.EntryName, out var course))
                browserName = GbaDhjCourseCatalog.DisplayName(course);
            return new MeshFileEntry
            {
                FileName = source.EntryName,
                FilePath = displayPath,
                RelativePath = relativePath,
                Format = kind == MeshFileKind.GbaLevel ? "GBA Level" : "GBA Character",
                IsDownhillJamCourse = isCourse,
                BrowserName = browserName,
                ObjectCount = count,
                MeshCount = 1,
                Source = source
            };
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return null;
        }
    }

    private static bool IsThps3Profile(AssetSource source, byte[] record, out string? name)
    {
        name = null;
        if (source is ArchiveAssetSource { Backend.Type: ArchiveAssetType.Gba } carved)
        {
            // This archive is constructed by GbaLevelCarver. Only THPS3 has the 20-byte rider directory.
            if (carved.Backend.FindByPath("models/00_rider.chr.gba")?.Size != GbaThps3RiderModel.DirectoryRecordSize)
                return false;
            var names = Thps3Names.GetValue(carved.Backend, static archive =>
            {
                var companion = archive.FindByPath("models/" + GbaLevelCarver.RomEntryName);
                return companion is null ? [] : GbaThps3ProRoster.Read(archive.ReadEntryBytes(companion))
                    .ToDictionary(pro => pro.EntryName, pro => pro.Name, StringComparer.OrdinalIgnoreCase);
            });
            names.TryGetValue(carved.Entry.FullName, out name);
            return true;
        }

        using var cartridge = source.TryOpenCompanion(GbaLevelCarver.RomEntryName, 32L * 1024 * 1024);
        Span<byte> header = stackalloc byte[0xB0];
        if (cartridge is null || !cartridge.CanSeek || cartridge.Length < header.Length) return false;
        cartridge.ReadExactly(header);
        if (!GbaThps3ProRoster.IsCartridge(header)) return false;
        name = GbaThps3ProRoster.ReadDisplayName(cartridge, record);
        return true;
    }
}
