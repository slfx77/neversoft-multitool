// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Qb;
using QbKeyHash = NeversoftMultitool.Core.QbKey.QbKey;
using static NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom.Ps2WorldzoneQbObjectResolver;
using static NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom.Ps2WorldzoneQbValues;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

/// <summary>
///     Finds where a zone's nodes put what has its own origin: the models that they name by file, such as American Wasteland's
///     cars, and the movable objects among the level's own geometry, such as a Ferris wheel.
/// </summary>
/// <remarks>
///     A node has <c>model = "veh\veh_cop\veh_cop.mdl"</c>. The package keeps the model under the checksum of that path below
///     <c>models</c>, with the extension <c>.geom</c> or <c>.mdl</c>. Props name a profile instead:
///     <see cref="Ps2WorldzoneQbObjectResolver" />.
/// </remarks>
internal static class Ps2WorldzonePlacedModels
{
    private static readonly uint ModelKey = QbKeyHash.HashLower("model");
    private static readonly uint SkeletonKey = QbKeyHash.HashLower("SkeletonName");
    private static readonly uint ClassKey = QbKeyHash.HashLower("Class");
    private static readonly uint LevelObject = QbKeyHash.HashLower("levelobject");
    private static readonly uint NameKey = QbKeyHash.HashLower("name");
    private static readonly uint PositionKey = QbKeyHash.HashLower("pos");
    private static readonly uint AnglesKey = QbKeyHash.HashLower("Angles");
    private static readonly uint VariableKey = QbKeyHash.HashLower("createdfromvariable");
    private static readonly uint TimeOfDayKey = QbKeyHash.HashLower("createdfromtod");
    private static readonly uint CreatedAtStart = QbKeyHash.HashLower("CreatedAtStart");
    private static readonly uint AbsentInNetGames = QbKeyHash.HashLower("AbsentInNetGames");

    // The modelling program counts height along Z. Its picture of a part is turned over, then rotated about X, Z and Y: the
    // program's X, Y and Z. The bodies of three kinds of car have three angles and only then stand over their shadow and wheels.
    private static readonly Matrix4x4 HeightAlongY = new(1, 0, 0, 0, 0, 0, -1, 0, 0, 1, 0, 0, 0, 0, 0, 1);

    /// <summary>Reads the nodes of a zone.</summary>
    /// <param name="package">The zone's package.</param>
    /// <param name="entries">The files in it.</param>
    /// <param name="token">Cancels the reading.</param>
    /// <returns>The placed models, also those that are in another package, and the movable objects.</returns>
    internal static Placements Read(
        byte[] package, IReadOnlyList<(uint TypeHash, ArchiveEntry Entry)> entries, CancellationToken token)
    {
        var nodes = new Dictionary<string, List<PlacedNode>>(StringComparer.OrdinalIgnoreCase);
        var objects = new Dictionary<uint, PlacedNode>();
        foreach (var (type, entry) in entries)
        {
            token.ThrowIfCancellationRequested();
            if (type == NodeQbTypeHash)
            {
                ReadNodes(package, entry, nodes, objects);
            }
        }

        return new Placements(
        [
            .. nodes.Select(model => new PlacedModel(model.Key, model.Value, FindGeometry(entries, model.Key),
                model.Value.Exists(static node => node.HasSkeleton)
                    ? ReadParts(package, Find(entries, ModelQbTypeHash, $"models\\{model.Key}.qb"))
                    : null))
        ], objects);
    }

    /// <summary>Puts the movable objects of a level in their places.</summary>
    /// <param name="level">The level's own geometry. Everything in it stands in its place but the movable objects.</param>
    /// <param name="objects">The nodes of the movable objects, by the checksum of their names.</param>
    /// <returns>The level.</returns>
    internal static Ps2GeomScene PlaceObjects(Ps2GeomScene level, IReadOnlyDictionary<uint, PlacedNode> objects) =>
        objects.Count == 0
            ? level
            : new Ps2GeomScene
            {
                Leaves =
                [
                    .. level.Leaves.Select(leaf => objects.TryGetValue(leaf.ActivationChecksum, out var node)
                        ? leaf.MovedTo(node.Position, node.Rotation)
                        : leaf)
                ],
                MdlPreamble = level.MdlPreamble,
                Bones = level.Bones
            };

    /// <summary>Finds the geometry of a model in a package.</summary>
    /// <param name="entries">The files in the package.</param>
    /// <param name="model">The model's path below <c>models</c>, without an extension.</param>
    /// <returns>The file, or null when the package does not have it.</returns>
    internal static ArchiveEntry? FindGeometry(IReadOnlyList<(uint TypeHash, ArchiveEntry Entry)> entries, string model) =>
        Find(entries, Ps2WorldzoneDetection.WorldzoneMdlTypeHash, $"models\\{model}.geom", $"models\\{model}.mdl");

    /// <summary>Puts the parts of a model in their places.</summary>
    /// <param name="scene">The model, whose parts each have their own origin.</param>
    /// <param name="parts">Where each part belongs, by the checksum of its name.</param>
    /// <returns>The whole model, or null when a part has no place.</returns>
    internal static Ps2GeomScene? Assemble(Ps2GeomScene scene, IReadOnlyDictionary<uint, Matrix4x4> parts)
    {
        var leaves = new List<Ps2GeomLeaf>(scene.Leaves.Count);
        foreach (var leaf in scene.Leaves)
        {
            if (!parts.TryGetValue(leaf.Checksum, out var place))
            {
                return null;
            }

            leaves.Add(leaf.WithGeometry(Ps2MdlPlacementResolver.ApplyPlacement(leaf.Vertices, place), leaf.SourceBatchStarts));
        }

        return new Ps2GeomScene { Leaves = leaves, MdlPreamble = scene.MdlPreamble, Bones = scene.Bones };
    }

    private static void ReadNodes(
        byte[] package, ArchiveEntry entry, Dictionary<string, List<PlacedNode>> models, Dictionary<uint, PlacedNode> objects)
    {
        if (ReadGlobals(package, entry) is not { } globals)
        {
            return;
        }

        var structures = new Ps2WorldzoneQbStructResolver(globals);
        foreach (var item in globals.Values.OfType<ArrayValue>().SelectMany(static array => array.Items).OfType<StructValue>())
        {
            if (!structures.TryResolveInline(item, out var node))
            {
                continue;
            }

            var model = node.Fields.TryGetValue(ModelKey, out var field) && field is StringValue { String.Length: > 0 } path
                ? Path.ChangeExtension(path.String, null)
                : null;
            var isObject = TryGetName(node, ClassKey, out var kind) && kind == LevelObject;
            if ((model is null && !isObject) ||
                !TryGetName(node, NameKey, out var name) || !TryGetVector(node, PositionKey, out var position) || !IsFinite(position))
            {
                continue;
            }

            if (!TryGetVector(node, AnglesKey, out var angles) || !IsFinite(angles))
            {
                angles = Vector3.Zero;
            }

            TryGetName(node, VariableKey, out var variable);
            TryGetName(node, TimeOfDayKey, out var timeOfDay);
            var place = new PlacedNode(name, position, CreateNodeArrayRotation(angles), TryGetName(node, SkeletonKey, out _),
                new Ps2WorldzoneNodeGates(node.Flags.Contains(CreatedAtStart), variable, timeOfDay,
                    node.Flags.Contains(AbsentInNetGames)));
            if (model is null)
            {
                objects.TryAdd(name, place);
            }
            else if (models.TryGetValue(model, out var places))
            {
                places.Add(place);
            }
            else
            {
                models[model] = [place];
            }
        }
    }

    // The model's own script lists its parts between its rails and triggers. Most are of the class ModelExport, the van's of levelgeometry.
    private static Dictionary<uint, Matrix4x4>? ReadParts(byte[] package, ArchiveEntry? script)
    {
        if (script is null || ReadGlobals(package, script) is not { } globals)
        {
            return null;
        }

        var parts = new Dictionary<uint, Matrix4x4>();
        var structures = new Ps2WorldzoneQbStructResolver(globals);
        foreach (var item in globals.Values.OfType<ArrayValue>().SelectMany(static array => array.Items).OfType<StructValue>())
        {
            if (structures.TryResolveInline(item, out var node) && TryGetName(node, NameKey, out var name) &&
                TryGetVector(node, PositionKey, out var position) && TryGetVector(node, AnglesKey, out var angles))
            {
                parts[name] = HeightAlongY * Matrix4x4.CreateRotationX(angles.X) * Matrix4x4.CreateRotationZ(angles.Z) *
                              Matrix4x4.CreateRotationY(angles.Y) * Matrix4x4.CreateTranslation(position);
            }
        }

        return parts;
    }

    private static IReadOnlyDictionary<uint, IValue>? ReadGlobals(byte[] package, ArchiveEntry entry)
    {
        try
        {
            return TryReadEntry(package, entry, out var data) && TryParseGlobals(QbFile.Parse(data, entry.FullName), out var globals)
                ? globals
                : null;
        }
        catch (Exception exception) when (IsOptionalQbParseFailure(exception))
        {
            return null;
        }
    }

    private static ArchiveEntry? Find(IReadOnlyList<(uint TypeHash, ArchiveEntry Entry)> entries, uint type, params string[] paths)
    {
        var keys = Array.ConvertAll(paths, QbKeyHash.HashLower);
        return entries.FirstOrDefault(file => file.TypeHash == type && keys.Contains(file.Entry.PakAssetChecksum)).Entry;
    }

    /// <summary>What the nodes of a zone put in its place.</summary>
    /// <param name="Models">The models.</param>
    /// <param name="Objects">The movable objects of the level's own geometry, by the checksum of their names.</param>
    internal sealed record Placements(IReadOnlyList<PlacedModel> Models, IReadOnlyDictionary<uint, PlacedNode> Objects);

    /// <summary>A model and the nodes that name it.</summary>
    /// <param name="Model">Its path below <c>models</c>, as the nodes write it but without the extension.</param>
    /// <param name="Nodes">The nodes.</param>
    /// <param name="Geometry">Its geometry in the zone's package, or null when it is not there.</param>
    /// <param name="Parts">
    ///     Where its parts belong, by the checksum of their names, or null when the model is stored in one piece.
    /// </param>
    internal sealed record PlacedModel(
        string Model, IReadOnlyList<PlacedNode> Nodes, ArchiveEntry? Geometry, IReadOnlyDictionary<uint, Matrix4x4>? Parts);

    /// <summary>A place where the game can create a model.</summary>
    /// <param name="Name">The checksum of the node's name.</param>
    /// <param name="Position">Where.</param>
    /// <param name="Rotation">Which way it faces.</param>
    /// <param name="HasSkeleton">Whether the node names a skeleton, so the model is stored in parts.</param>
    /// <param name="Gates">When.</param>
    internal readonly record struct PlacedNode(
        uint Name, Vector3 Position, Quaternion Rotation, bool HasSkeleton, Ps2WorldzoneNodeGates Gates);
}
