// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Reads the selected park's original level QB for the opening camera.</summary>
internal static class Thug2XbxParkFocusSource
{
    /// <summary>Measures the playable subject when the menu, scene and level script have the same owner.</summary>
    /// <param name="park">The park selected from the game's menu.</param>
    /// <param name="source">The retained main scene occurrence.</param>
    /// <param name="document">The prepared main and sky, optionally with a collision overlay.</param>
    /// <param name="token">Cancels optional script reading and geometry measurement.</param>
    /// <returns>Playable bounds in prepared scene coordinates, or null to frame the whole park.</returns>
    internal static Bounds3? Measure(IThug2XbxPark park, AssetSource source, ModelDocument document, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (park.IsNetworkVariant || !Thug2XbxLevelManifest.IsShippingStem(park.LevelStem))
        {
            return null;
        }
        try
        {
            var script = park switch
            {
                Thug2XbxPackedParkCatalog.Park packed when source is ArchiveAssetSource archive &&
                    ReferenceEquals(Thug2XbxPackedParkCatalog.FindMain(packed, archive.Backend, token)?.Entry, archive.Entry)
                    => ReadPacked(packed, token),
                Thug2XbxParkCatalog.Park loose when source.FileSystemPath is { } path &&
                    string.Equals(loose.ScenePath, Path.GetFullPath(path),
                        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
                    => ReadLoose(loose, token),
                _ => null
            };
            token.ThrowIfCancellationRequested();
            return script is null ? null : Thug2XbxParkFocus.Measure(document, script, park.LevelStem, token);
        }
        catch (Exception failure) when (Thug2XbxLevelComposer.IsOptionalFailure(failure))
        {
            return null;
        }
    }

    private static byte[]? ReadPacked(Thug2XbxPackedParkCatalog.Park park, CancellationToken token)
    {
        var stem = park.LevelStem;
        var pre = Path.GetDirectoryName(park.ScenePackagePath);
        if (pre is null || FileSystemAssetSource.FindRelativeFile(pre, stem + "_scripts.prx") is not { } package)
        {
            return null;
        }
        return Thug2XbxPrxPackage.Read(package, backend =>
            Thug2XbxPackedParkCatalog.Unique(backend, $"levels/{stem}/{stem}.qb", token)?.ReadBytes(), token);
    }

    private static byte[]? ReadLoose(Thug2XbxParkCatalog.Park park, CancellationToken token)
    {
        // A direct scene owns its sibling QB. Extracted scenes and scripts live in distinct
        // packages under this install's pre directory, even if a second loose copy also exists.
        var owner = new FileInfo(park.ScenePath).Directory;
        var stem = park.LevelStem;
        if (owner?.Parent?.Parent is not { } container ||
            !owner.Name.Equals(stem, StringComparison.OrdinalIgnoreCase) ||
            !owner.Parent.Name.Equals("levels", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        string? path;
        if (container.Name.Equals("data", StringComparison.OrdinalIgnoreCase))
        {
            path = FileSystemAssetSource.FindRelativeFile(owner.FullName, stem + ".qb");
        }
        else if (container.Name.Equals(stem + "scn", StringComparison.OrdinalIgnoreCase) &&
            container.Parent is { } pre && pre.Name.Equals("pre", StringComparison.OrdinalIgnoreCase))
        {
            path = FileSystemAssetSource.FindRelativeFile(pre.FullName, $"{stem}_scripts/levels/{stem}/{stem}.qb");
        }
        else
        {
            return null;
        }
        token.ThrowIfCancellationRequested();
        return path is null ? null : File.ReadAllBytes(path);
    }
}
