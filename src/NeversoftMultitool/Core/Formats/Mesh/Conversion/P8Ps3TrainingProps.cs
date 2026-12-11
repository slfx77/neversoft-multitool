// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Qb;
using static NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom.Ps2WorldzoneQbValues;
using Key = NeversoftMultitool.Core.QbKey.QbKey;
using XbxParkScene = NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Original Tutorial prop visibility groups joined by their node names.</summary>
internal static class P8Ps3TrainingProps
{
    private static readonly uint NodeArray = Key.HashLower("Z_Training_NodeArray");
    private static readonly uint Name = Key.HashLower("Name");
    private static readonly uint Class = Key.HashLower("Class");
    private static readonly uint LevelObject = Key.HashLower("LevelObject");
    private static readonly uint CreatedAtStart = Key.HashLower("CreatedAtStart");
    private static readonly uint CreatedFromVariable = Key.HashLower("CreatedFromVariable");
    private static readonly uint Position = Key.HashLower("Pos");
    private static readonly uint Angles = Key.HashLower("Angles");
    private static readonly uint Scale = Key.HashLower("Scale");

    private static readonly (uint Flag, string Id, string Label, string Variable)[] Lessons =
    [
        (0x9BD064DF, "ollie", "Ollie tutorial props", "NODEFLAG_Z_TRAINING_OLLIE"),
        (0x21211F39, "vert", "Vert tutorial props", "NODEFLAG_Z_TRAINING_VERT"),
        (0x3CF20073, "manual", "Manual tutorial props", "NODEFLAG_Z_TRAINING_MANUAL"),
        (0xC7F243DF, "grinds", "Grinds tutorial props", "NODEFLAG_Z_TRAINING_GRINDS"),
        (0xA19FE502, "combos", "Combos tutorial props", "NODEFLAG_Z_TRAINING_COMBOS")
    ];

    internal static IReadOnlyList<P8Ps3TrainingVisibilityGroup> Read(QbFile qb, XbxParkScene scene,
        string parkPath, CancellationToken token)
    {
        if (!TryParseGlobals(qb, out var parsed))
        {
            return [];
        }
        var rejectedGlobals = qb.Items.Where(item => item.Kind == QbItemKind.Global)
            .GroupBy(item => item.NameChecksum).Where(group => group.Count() != 1 || !parsed.ContainsKey(group.Key))
            .Select(group => group.Key).ToHashSet();
        if (rejectedGlobals.Contains(NodeArray) ||
            !parsed.TryGetValue(NodeArray, out var literal) || literal is not ArrayValue array)
        {
            return [];
        }
        var defaults = ReadDefaults(parkPath, token);
        if (defaults is null)
        {
            return [];
        }

        var globals = parsed.Where(pair => !rejectedGlobals.Contains(pair.Key)).ToDictionary();
        var resolver = new Ps2WorldzoneQbStructResolver(globals);
        var nodes = array.Items.OfType<StructValue>().SelectMany(node => node.Members
                .Where(member => member.Key == Name).Select(member => member.Value).OfType<NameValue>()
                .Select(name => (name.Checksum, Node: node)))
            .ToLookup(pair => pair.Checksum, pair => pair.Node);
        var namedSectors = scene.Sectors.Where(sector => sector.Meshes.Length != 0).ToLookup(sector => sector.Checksum);
        var sectorsByFlag = new Dictionary<uint, List<P8Ps3TrainingSector>>();
        foreach (var declarations in nodes)
        {
            token.ThrowIfCancellationRequested();
            var meshes = namedSectors[declarations.Key].Take(2).ToArray();
            if (meshes.Length > 1 || declarations.Take(2).ToArray() is not [var node] ||
                !resolver.TryResolveInline(node, out var resolved) || resolved.Flags.Overlaps(rejectedGlobals) ||
                !TryGetName(resolved, Class, out var kind) || kind != LevelObject ||
                resolved.Flags.Contains(CreatedAtStart) || resolved.Fields.ContainsKey(CreatedAtStart) ||
                !TryGetName(resolved, CreatedFromVariable, out var flag) || !defaults.ContainsKey(flag) ||
                meshes is [not { RigidTransform: null, BoneIndex: -1, IsSkinned: false }] ||
                resolved.Fields.ContainsKey(Scale) ||
                !TryGetVector(resolved, Position, out var position) || !IsFinite(position) ||
                !TryGetVector(resolved, Angles, out var angles) || !IsFinite(angles) ||
                angles.X != 0 || angles.Z != 0)
            {
                continue;
            }
            if (!sectorsByFlag.TryGetValue(flag, out var sectors))
            {
                sectors = [];
                sectorsByFlag.Add(flag, sectors);
            }
            // The original CGeom bounds enclose local vertices. The joined node supplies position and yaw.
            var placement = Matrix4x4.CreateRotationY(angles.Y) * Matrix4x4.CreateTranslation(position);
            sectors.Add(new P8Ps3TrainingSector(declarations.Key, meshes.SingleOrDefault(), placement));
        }

        return Lessons.Where(lesson => sectorsByFlag.ContainsKey(lesson.Flag)).Select(lesson =>
            new P8Ps3TrainingVisibilityGroup("p8-ps3-training-" + lesson.Id, lesson.Label,
                lesson.Variable, defaults[lesson.Flag], sectorsByFlag[lesson.Flag])).ToArray();
    }

    private static Dictionary<uint, bool>? ReadDefaults(string parkPath, CancellationToken token)
    {
        var zones = Path.GetDirectoryName(parkPath);
        var data = Path.GetDirectoryName(zones);
        if (!string.Equals(Path.GetFileName(zones), "ZONES", StringComparison.OrdinalIgnoreCase) || data is null)
        {
            return null;
        }
        if (FileSystemAssetSource.FindRelativeFile(data, "PAK/qb.pak.ps3") is not { } pack)
        {
            return null;
        }
        using var archive = ArchiveFileSystem.TryOpen(pack);
        if (archive is null)
        {
            return null;
        }
        var chapters = archive.Entries.Where(entry => entry is
        {
            PakTypeHash: 0xA7F505C4, PakFullNameChecksum: 0x3EBF39B4, Size: > 0
        }).Take(2).ToArray();
        if (chapters is not [var chapter])
        {
            return null;
        }
        using var stream = archive.OpenRead(chapter, token);
        return QbStoryNodeFlags.ReadInitializer(QbFile.Parse(stream, chapter.Name, token), token,
            allowProject8BarrierDebugTail: true);
    }
}

internal sealed record P8Ps3TrainingVisibilityGroup(string Id, string Label, string Reference, bool DefaultEnabled,
    IReadOnlyList<P8Ps3TrainingSector> Sectors)
{
    internal ModelVisibilityGroup Select(IReadOnlyDictionary<string, bool>? overrides) => new()
    {
        Id = Id,
        Label = Label,
        DefaultEnabled = DefaultEnabled,
        IsEnabled = overrides?.TryGetValue(Id, out var enabled) == true ? enabled : DefaultEnabled,
        Source = ModelVisibilityGroupSource.TriggerCondition,
        SourceReference = Reference
    };
}

internal sealed record P8Ps3TrainingSector(uint Checksum, XbxSector? Mesh, Matrix4x4? Placement);
