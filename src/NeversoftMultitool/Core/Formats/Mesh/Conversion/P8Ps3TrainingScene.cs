// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;
using XbxParkScene = NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>The original Training node declarations used to prepare the initial level view.</summary>
internal sealed record P8Ps3TrainingScene(P8Ps3TrainingCamera? Camera,
    IReadOnlyList<P8Ps3TrainingVisibilityGroup> Visibility)
{
    internal const string TutorialGroupId = "p8-ps3-training-special-abilities-gaps";
    private const uint TrainingMain = 0x46DD005E;
    private const uint TrainingNodes = 0xF18F75D5;
    private const uint NodeArrayType = 0x49875607;
    private const uint TutorialSector = 0xD7FBF11C;

    internal static P8Ps3TrainingScene? Read(ArchiveAssetSource main, XbxParkScene scene, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (main.Entry.PakFullNameChecksum != TrainingMain ||
            !Path.GetFileName(main.Backend.ArchivePath).Equals("z_training.pak.ps3", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var nodeFiles = main.Backend.Entries.Where(entry => entry is
        {
            PakTypeHash: NodeArrayType, PakFullNameChecksum: TrainingNodes,
            PakParentChecksum: TrainingMain, InCompanion: false, Size: > 0
        }).Take(2).ToArray();
        if (nodeFiles is not [var nodeFile])
        {
            return null;
        }

        try
        {
            var nodeSource = new ArchiveAssetSource(main.Backend, nodeFile);
            using var stream = nodeSource.OpenRead(token);
            var qb = QbFile.Parse(stream, nodeSource.EntryName, token);
            var script = new Thps3ProQb(qb, token);
            var nodes = script.RequireGlobal("Z_Training_NodeArray").Elements().ToArray();
            var visibility = new List<P8Ps3TrainingVisibilityGroup>();
            if (FindTutorialOverlay(nodes, scene) is { } overlay)
            {
                visibility.Add(new P8Ps3TrainingVisibilityGroup(TutorialGroupId, "Special Abilities tutorial overlay",
                    "Z_Training_g_specialabilities_gaps_00 (D7FBF11C)", false,
                    [new P8Ps3TrainingSector(overlay.Checksum, overlay, null)]));
            }
            visibility.AddRange(ReadProps(qb, scene, main.Backend.ArchivePath, token));
            return new P8Ps3TrainingScene(P8Ps3TrainingCamera.Read(nodes, scene), visibility);
        }
        catch (Exception failure) when (ArchiveFileSystem.IsUnmarkedInputFailure(failure) &&
                                        failure is InvalidDataException or IOException or ArgumentException)
        {
            return null;
        }
    }

    private static XbxSector? FindTutorialOverlay(Thps3ProQb.Value[] nodes, XbxParkScene scene)
    {
        var tutorial = nodes.Where(node => node.Field("Name")?.Key == TutorialSector).Take(2).ToArray();
        var sectors = scene.Sectors.Where(sector => sector.Checksum == TutorialSector).Take(2).ToArray();
        return tutorial is [var node] && sectors is [var sector] && sector.Meshes.Length > 0 &&
               node.Field("Class")?.Key == QbChecksum.HashLower("LevelGeometry") &&
               node.Field("CollisionMode")?.Key == QbChecksum.HashLower("Geometry") &&
               !node.Flag("CreatedAtStart") && node.Field("CreatedFromVariable") is null
            ? sector : null;
    }

    private static IReadOnlyList<P8Ps3TrainingVisibilityGroup> ReadProps(QbFile qb, XbxParkScene scene,
        string parkPath, CancellationToken token)
    {
        try
        {
            return P8Ps3TrainingProps.Read(qb, scene, parkPath, token);
        }
        catch (Exception failure) when (ArchiveFileSystem.IsUnmarkedInputFailure(failure) &&
                                        failure is InvalidDataException or IOException or ArgumentException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    internal (ModelVisibilityGroup[] Groups, Dictionary<XbxSector, Matrix4x4?> SectorOverrides,
        Dictionary<uint, Matrix4x4?> CollisionOverrides) SelectVisibility(
        IReadOnlyDictionary<string, bool>? overrides)
    {
        var groups = new ModelVisibilityGroup[Visibility.Count];
        var sectorOverrides = new Dictionary<XbxSector, Matrix4x4?>();
        var collisionOverrides = new Dictionary<uint, Matrix4x4?>();
        for (var i = 0; i < Visibility.Count; i++)
        {
            var source = Visibility[i];
            var selected = source.Select(overrides);
            groups[i] = selected;
            foreach (var sector in source.Sectors)
            {
                var placement = selected.IsEnabled ? sector.Placement : null;
                if (sector.Mesh is { } mesh && (!selected.IsEnabled || sector.Placement.HasValue))
                {
                    sectorOverrides.Add(mesh, placement);
                }
                if (sector.Placement.HasValue)
                {
                    collisionOverrides.Add(sector.Checksum, placement);
                }
            }
        }
        return (groups, sectorOverrides, collisionOverrides);
    }
}
