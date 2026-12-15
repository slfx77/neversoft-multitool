// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.ArchiveFs;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;

/// <summary>Finds the skeleton of a compiled PS2 skin in the game the skin belongs to.</summary>
/// <remarks>
///     American Wasteland, Project 8 and Proving Ground keep their skeletons in one package that is always loaded, each under
///     the checksum of its name. People share <c>thps7_human</c>, which has 52 joints. Underground 2's has 50 and numbers them
///     differently from the neck up, so a skeleton of another game does not fit.
/// </remarks>
internal static class ThawPackagedRig
{
    private const string Place = "worlds/global/global.pak.ps2";
    private const string Extension = ".ske";

    /// <summary>The skeleton that people share.</summary>
    internal const string HumanName = "thps7_human";

    private static readonly uint Human = QbChecksum.HashLower(HumanName);

    /// <summary>Loads the skeleton with the skin's own name, or else the one that people share.</summary>
    /// <param name="source">The skin.</param>
    /// <param name="stem">The skin's name without its extensions.</param>
    /// <returns>The skeleton, or null when the skin's game has no such package.</returns>
    internal static Ps2Skeleton? TryLoad(AssetSource source, string stem)
    {
        using var package = Open(source);
        if (package is null)
        {
            return null;
        }

        return Read(package, QbChecksum.HashLower(stem)) ?? Read(package, Human);
    }

    /// <summary>Loads the skeleton that people share.</summary>
    /// <param name="root">The folder that holds the game's data.</param>
    /// <returns>The skeleton, or null when the game has no such package.</returns>
    internal static Ps2Skeleton? TryLoadHuman(string root)
    {
        using var package = FileSystemAssetSource.FindRelativeFile(root, Place) is { } path ? ArchiveFileSystem.TryOpen(path) : null;
        return package is null ? null : Read(package, Human);
    }

    /// <summary>Whether a skin names its joints, and the skeleton has all of them.</summary>
    internal static bool Fits(Ps2Skeleton skeleton, Scene.Ps2Scene skin)
    {
        var corners = skin.MeshGroups.SelectMany(static group => group.Meshes).SelectMany(static mesh => mesh.Vertices)
            .Where(static corner => corner.HasSkinData).ToArray();
        return corners.Length > 0 && Array.TrueForAll(corners,
            corner => Math.Max(corner.BoneIndex0, Math.Max(corner.BoneIndex1, corner.BoneIndex2)) < skeleton.Bones.Length);
    }

    private static Ps2Skeleton? Read(IArchiveFileSystem package, uint name) => package.Entries.FirstOrDefault(entry =>
        entry.PakAssetChecksum == name && entry.Name.EndsWith(Extension, StringComparison.OrdinalIgnoreCase)) is { } rig
        ? SkeletonFile.Parse(package.ReadEntry(rig))
        : null;

    private static IArchiveFileSystem? Open(AssetSource source)
    {
        if (source is ArchiveAssetSource { Backend.FileSystem: { } archive } && archive.FindByPath(Place) is { } entry)
        {
            return archive.TryOpenNested(entry);
        }

        for (var folder = Path.GetDirectoryName(source.FileSystemPath); folder is not null; folder = Path.GetDirectoryName(folder))
        {
            if (FileSystemAssetSource.FindRelativeFile(folder, Place) is { } path)
            {
                return ArchiveFileSystem.TryOpen(path);
            }
        }

        return null;
    }
}
