using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Detection;

namespace NeversoftMultitool;

/// <summary>Builds model and level rows from carved GBA records and their original ROM companion.</summary>
internal static class GbaMeshRows
{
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
                (MeshFileKind.GbaModel, GbaThps4ProRoster.RecordSize) => 3, // Body, head and deck.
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
}
