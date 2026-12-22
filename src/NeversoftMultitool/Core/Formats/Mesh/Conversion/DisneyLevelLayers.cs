// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>What the level list of Disney's Extreme Skate Adventure puts together with the scene of a level.</summary>
/// <param name="StructureName">The name that the list gives the level.</param>
/// <param name="LevelName">The name of the level's files.</param>
/// <param name="SkyName">The name of the sky's files, or null for a level without a sky, which is one inside a room.</param>
/// <param name="Sky">The scene of the sky.</param>
/// <param name="SkyTextures">The textures of the sky.</param>
internal sealed record DisneyLevelLayers(string StructureName, string LevelName, string? SkyName, AssetSource? Sky, AssetSource? SkyTextures)
{
    private const string LevelList = "scripts/disneylevels.qb";

    /// <summary>Finds what belongs to a scene, or returns null when it is not the scene of a level of this game.</summary>
    /// <param name="scene">The scene.</param>
    /// <param name="sceneSuffix">How the console's scenes are called.</param>
    /// <param name="textureSuffix">How the console's files with textures are called.</param>
    internal static DisneyLevelLayers? TryFind(AssetSource scene, string sceneSuffix, string textureSuffix)
    {
        var file = Path.GetFileName(scene.EntryName.Replace('\\', '/'));
        if (!file.EndsWith(sceneSuffix, StringComparison.OrdinalIgnoreCase) || GameFiles.OfLevel(scene) is not var (files, _))
        {
            return null;
        }

        using (files)
        {
            if (files is not PackagedGameFiles || files.Read(LevelList) is not { } list ||
                !Thps4PcLevelManifest.TryParse(QbFile.Parse(list, LevelList), out var levels) ||
                !levels.TryGetValue(file[..^sceneSuffix.Length], out var level))
            {
                return null;
            }

            var sky = Read(sceneSuffix);
            var textures = Read(textureSuffix);
            return new DisneyLevelLayers(level.StructureName, level.LevelName, sky is null ? null : level.SkyName, sky,
                sky is null ? null : textures);

            BufferedAssetSource? Read(string suffix)
            {
                var name = level.SkyName + suffix;
                return level.SkyName is not null && files.Read($"levels/{level.SkyName}/{name}") is { } bytes
                    ? new BufferedAssetSource(name, name, bytes)
                    : null;
            }
        }
    }
}
