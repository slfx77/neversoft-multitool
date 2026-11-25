// SPDX-License-Identifier: 0BSD
using Slfx77.Multitool.Core.IO;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>Inputs selected by an original PSP level loader, borrowed until model preparation finishes.</summary>
internal sealed record PspLevelSceneSources(PspLevelCompositionManifest.Game Game, string StructureName,
    AssetSource Main, AssetSource? Sky, AssetSource? OuterShell, bool IsNetworkVariant)
{
    internal static PspLevelFile ParseMain(byte[] data, AssetSource source, bool includeObjects,
        CancellationToken token, out PspLevelSceneSources? composition)
    {
        token.ThrowIfCancellationRequested();
        composition = null;
        if (source is ArchiveAssetSource && PspProject8LevelObjectsSource.LocateScene(source) is { } archiveOwner)
        {
            // Resolve the loader once for both the persistent sky and optional zone objects.
            var entry = archiveOwner.ReadManifestEntry(token);
            if (entry == null) return PspLevelFile.Parse(data);

            composition = new(PspLevelCompositionManifest.Game.Project8, entry.StructureName,
                source, archiveOwner.SkyScene, null, archiveOwner.Network);
            var placements = includeObjects && PspLevelFile.HasObjectRecords(data)
                ? archiveOwner.ReadStartupPlacements(token) : null;
            return ParseWithStartupObjects(data, placements);
        }

        if (source is ArchiveAssetSource member)
        {
            composition = PspRemixParkCatalog.TryResolveScene(member, token);
        }
        PspLevelCompositionManifest.Resolved? loose = null;
        if (source.FileSystemPath is { } path && PspLevelCompositionManifest.TryResolve(path, out loose, token) &&
            loose != null)
        {
            composition = new(loose.Game, loose.ManifestEntry.StructureName, source,
                loose.SkyScenePath is { } sky ? new FileSystemAssetSource(sky) : null,
                loose.OuterShellScenePath is { } shell ? new FileSystemAssetSource(shell) : null, loose.IsNetworkVariant);
        }
        return PspRemixLevelObjectsSource.ParseLevel(data, source, includeObjects, loose, token);
    }

    internal static PspLevelFile ParseWithStartupObjects(byte[] data,
        IReadOnlyDictionary<uint, PspRemixLevelNodes.Placement>? placements)
    {
        if (placements is { Count: > 0 })
        {
            try
            {
                return PspLevelFile.Parse(data, placements);
            }
            catch (Exception ex) when (ex is InvalidDataException or OverflowException)
            {
                System.Diagnostics.Debug.WriteLine($"Unable to place PSP startup geometry: {ex.Message}");
            }
        }
        return PspLevelFile.Parse(data);
    }

    internal static PspLevelFile ReadLayer(AssetSource source, CancellationToken token)
    {
        // The GE reader uses offsets into the original layer. Capture only this declared member.
        using var stream = source.OpenRead(token);
        var reader = new BorrowedBinaryReader(stream, token);
        var data = new byte[checked((int)reader.Length)];
        reader.Read(0, data);
        token.ThrowIfCancellationRequested();
        return PspLevelFile.Parse(data);
    }
}
