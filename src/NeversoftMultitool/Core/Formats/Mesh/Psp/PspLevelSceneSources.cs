// SPDX-License-Identifier: 0BSD
using Slfx77.Multitool.Core.IO;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>Inputs selected by an original PSP level loader, borrowed until model preparation finishes.</summary>
internal sealed record PspLevelSceneSources(PspLevelCompositionManifest.Game Game, string StructureName,
    AssetSource Main, AssetSource? Sky, AssetSource? OuterShell, bool IsNetworkVariant)
{
    internal PspLevelCompositionManifest.Entry? ManifestEntry { get; init; }

    internal static PspLevelFile ParseMain(byte[] data, AssetSource source, bool includeObjects,
        CancellationToken token, out PspLevelSceneSources? composition)
    {
        token.ThrowIfCancellationRequested();
        composition = null;
        PspLevelCompositionManifest.Resolved? loose = null;
        if (source is ArchiveAssetSource member)
        {
            composition = PspRemixParkCatalog.TryResolveScene(member, token);
        }
        else if (source.FileSystemPath is { } zonePath &&
                 PspLevelCompositionManifest.IsProject8WorldzoneScenePath(zonePath))
        {
            // Use the same manifest generation as the named catalog. The physical QB.PAK owns its members
            // when present; the exact expanded manifest also works on an extracted-only installation.
            var file = source as FileSystemAssetSource ?? new FileSystemAssetSource(zonePath);
            composition = PspRemixParkCatalog.TryResolveScene(file, token);
        }
        else if (source.FileSystemPath is { } path && PspLevelCompositionManifest.TryResolve(path, out loose, token) &&
            loose != null)
        {
            composition = new(loose.Game, loose.ManifestEntry.StructureName, source,
                loose.SkyScenePath is { } sky ? new FileSystemAssetSource(sky) : null,
                loose.OuterShellScenePath is { } shell ? new FileSystemAssetSource(shell) : null, loose.IsNetworkVariant)
            { ManifestEntry = loose.ManifestEntry };
        }
        if (composition is { Game: PspLevelCompositionManifest.Game.Project8 })
        {
            var placements = includeObjects && PspLevelFile.HasObjectRecords(data)
                ? PspProject8LevelObjectsSource.ReadPlacements(composition, token) : null;
            return ParseWithStartupObjects(data, placements);
        }
        return PspRemixLevelObjectsSource.ParseLevel(data, source, includeObjects, loose, token);
    }

    private static PspLevelFile ParseWithStartupObjects(byte[] data,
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
