// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.ArchiveFs;
using Key = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>The authored startup node package for the Project 8 PSP Marseilles scene.</summary>
internal sealed record PspProject8LevelObjectsSource(AssetSource ZonePackage, bool Network)
{
    private const string Zone = "z_ms";
    private const string DirectoryName = "worlds/worldzones/z_ms/";
    private const string Sky = "testlevel_sky";
    private const string NodesMember = DirectoryName + "z_ms.qb.psp";
    // Both variants store the .nqb node array using the platform-independent .qb path as the PAK key.
    private static readonly uint NodesAsset = Key.HashLower(@"worlds\worldzones\z_ms\z_ms.qb");
    private static readonly uint NodesType = Key.HashLower(".nqb");
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    /// <summary>Checks exact same-owner scene and companion paths without reading their payloads.</summary>
    internal static PspProject8LevelObjectsSource? Locate(AssetSource level)
    {
        var network = Names.Equals(level.EntryName, Zone + "_net.psp_level");
        if (!network && !Names.Equals(level.EntryName, Zone + ".psp_level"))
        {
            return null;
        }
        try
        {
            PspRemixParkSources sources;
            if (level is FileSystemAssetSource file)
            {
                var path = file.FileSystemPath;
                if (PspRemixParkPaths.DataForLevel(path) is not { } root ||
                    !Names.Equals(Path.GetRelativePath(root, path).Replace('\\', '/'), DirectoryName + level.EntryName))
                {
                    return null;
                }
                sources = new PspRemixParkSources(root);
            }
            else if (level is ArchiveAssetSource archived && PspRemixParkSources.IsDisc(archived.Backend))
            {
                sources = new PspRemixParkSources(archived.Backend);
                if (sources.FindFile(DirectoryName + level.EntryName) is not ArchiveAssetSource main ||
                    !ReferenceEquals(main.Entry, archived.Entry))
                {
                    return null;
                }
            }
            else
            {
                return null;
            }
            var zonePak = sources.FindFile(DirectoryName + (network ? "z_ms_net.pak.psp" : "z_ms.pak.psp"));
            return zonePak != null && sources.FindFile($"skies/{Sky}/{Sky}.psp_level") != null &&
                (sources.FindFile(PspRemixParkPaths.Project8Package) ?? sources.FindFile(PspRemixParkPaths.Project8Manifest)) != null
                ? new(zonePak, network) : null;
        }
        catch (Exception ex) when (PspRemixParkSources.OptionalFailure(ex))
        {
            return null;
        }
    }

    internal static IReadOnlyDictionary<uint, PspRemixLevelNodes.Placement>? ReadPlacements(
        PspLevelSceneSources composition, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (composition.Game != PspLevelCompositionManifest.Game.Project8 ||
            composition.ManifestEntry is not { IsStreamingLevel: true, OuterShellName: null } entry ||
            !Names.Equals(entry.LevelName, Zone) || !Names.Equals(entry.SkyName, Sky) ||
            entry.StructureChecksum != Key.HashLower("Level_Z_MS") || entry.LoadScriptChecksum != Key.HashLower("Load_Z_MS") ||
            Locate(composition.Main) is not { } owner || composition.IsNetworkVariant != owner.Network)
        {
            return null;
        }
        try
        {
            return PspProject8ParkPackage.ReadPackage(owner.ZonePackage, ReadNodes, token);
        }
        catch (Exception ex) when (PspRemixParkSources.OptionalFailure(ex))
        {
            System.Diagnostics.Debug.WriteLine($"Unable to read PSP startup nodes from {owner.ZonePackage.DisplayName}: {ex.Message}");
            return null;
        }

        IReadOnlyDictionary<uint, PspRemixLevelNodes.Placement>? ReadNodes(IArchiveFileSystem pak)
        {
            var matches = pak.Entries.Where(item => item.PakAssetChecksum == NodesAsset && item.PakTypeHash == NodesType)
                .Take(2).ToArray();
            if (matches is not [{ InCompanion: false, Size: >= 28 } nodes] ||
                !Names.Equals(nodes.FullName.Replace('\\', '/'), NodesMember))
            {
                return null;
            }
            token.ThrowIfCancellationRequested();
            using var input = pak.OpenRead(nodes, token);
            return PspProject8LevelNodes.Read(input, Zone, token);
        }
    }
}
