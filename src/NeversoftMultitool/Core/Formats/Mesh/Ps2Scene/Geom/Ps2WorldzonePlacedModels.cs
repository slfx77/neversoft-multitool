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
///     cars, the movable objects among the level's own geometry, such as a Ferris wheel, and the copies that Proving Ground
///     makes of one bush or lamp.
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
    private static readonly uint Vehicle = QbKeyHash.HashLower("vehicle");
    private static readonly uint LinksKey = QbKeyHash.HashLower("links");
    private static readonly uint NameKey = QbKeyHash.HashLower("name");
    private static readonly uint MasterKey = QbKeyHash.HashLower("mastername");
    private static readonly uint ScaleKey = QbKeyHash.HashLower("scale");
    private static readonly uint PositionKey = QbKeyHash.HashLower("pos");
    private static readonly uint AnglesKey = QbKeyHash.HashLower("Angles");
    private static readonly uint VariableKey = QbKeyHash.HashLower("createdfromvariable");
    private static readonly uint TimeOfDayKey = QbKeyHash.HashLower("createdfromtod");
    private static readonly uint CreatedAtStart = QbKeyHash.HashLower("CreatedAtStart");
    private static readonly uint AbsentInNetGames = QbKeyHash.HashLower("AbsentInNetGames");

    // The modelling program counts height along Z. The bodies of three kinds of car have three angles and only stand over their
    // shadow and wheels when the body is turned over first and then by its angles.
    private static readonly Matrix4x4 HeightAlongY = new(1, 0, 0, 0, 0, 0, -1, 0, 0, 1, 0, 0, 0, 0, 0, 1);

    /// <summary>Reads the nodes of a zone.</summary>
    /// <param name="package">The zone's package.</param>
    /// <param name="entries">The files in it.</param>
    /// <param name="token">Cancels the reading.</param>
    /// <returns>The placed models, also those that are in another package, the movable objects and the copies.</returns>
    internal static Placements Read(
        byte[] package, IReadOnlyList<(uint TypeHash, ArchiveEntry Entry)> entries, CancellationToken token)
    {
        var nodes = new Dictionary<string, List<PlacedNode>>(StringComparer.OrdinalIgnoreCase);
        var objects = new Dictionary<uint, PlacedNode>();
        var copies = new Dictionary<uint, List<PlacedCopy>>();
        foreach (var (type, entry) in entries)
        {
            token.ThrowIfCancellationRequested();
            if (type == NodeQbTypeHash)
            {
                ReadNodes(package, entry, nodes, objects, copies);
            }
        }

        return new Placements(
        [
            .. nodes.Select(model => new PlacedModel(model.Key, model.Value, FindGeometry(entries, model.Key),
                model.Value.Exists(static node => node.HasSkeleton)
                    ? ReadParts(package, Find(entries, ModelQbTypeHash, $"models\\{model.Key}.qb"))
                    : null))
        ], objects, copies);
    }

    /// <summary>Puts the movable objects and the copies of a level in their places.</summary>
    /// <param name="level">The level's own geometry. Everything else in it stands in its place.</param>
    /// <param name="nodes">The zone's nodes.</param>
    /// <returns>The level. What was copied is in it only where its copies stand, as in the game.</returns>
    internal static Ps2GeomScene PlaceObjects(Ps2GeomScene level, Placements nodes)
    {
        if (nodes.Objects.Count == 0 && nodes.Copies.Count == 0)
        {
            return level;
        }

        var leaves = new List<Ps2GeomLeaf>(level.Leaves.Count);
        foreach (var leaf in level.Leaves)
        {
            if (nodes.Copies.TryGetValue(leaf.ActivationChecksum, out var copies))
            {
                leaves.AddRange(copies.Select(copy => leaf.MovedTo(copy.Place, copy.Name)));
            }
            else
            {
                leaves.Add(nodes.Objects.TryGetValue(leaf.ActivationChecksum, out var node)
                    ? leaf.MovedTo(Matrix4x4.CreateFromQuaternion(node.Rotation) * Matrix4x4.CreateTranslation(node.Position))
                    : leaf);
            }
        }

        return new Ps2GeomScene { Leaves = leaves, MdlPreamble = level.MdlPreamble, Bones = level.Bones, Inch = level.Inch };
    }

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

        return new Ps2GeomScene { Leaves = leaves, MdlPreamble = scene.MdlPreamble, Bones = scene.Bones, Inch = scene.Inch };
    }

    private static void ReadNodes(
        byte[] package, ArchiveEntry entry, Dictionary<string, List<PlacedNode>> models, Dictionary<uint, PlacedNode> objects,
        Dictionary<uint, List<PlacedCopy>> copies)
    {
        if (ReadGlobals(package, entry) is not { } globals)
        {
            return;
        }

        var structures = new Ps2WorldzoneQbStructResolver(globals);
        foreach (var (item, array) in globals.Values.OfType<ArrayValue>()
                     .SelectMany(static array => array.Items.OfType<StructValue>().Select(item => (item, array))))
        {
            if (!structures.TryResolveInline(item, out var node))
            {
                continue;
            }

            var model = node.Fields.TryGetValue(ModelKey, out var field) && field is StringValue { String.Length: > 0 } path
                ? Path.ChangeExtension(path.String, null)
                : null;
            var isObject = TryGetName(node, ClassKey, out var kind) && kind == LevelObject;
            TryGetName(node, MasterKey, out var master);
            if ((model is null && !isObject && master == 0) ||
                !TryGetName(node, NameKey, out var name) || !TryGetVector(node, PositionKey, out var position) || !IsFinite(position))
            {
                continue;
            }

            if (!TryGetVector(node, AnglesKey, out var angles) || !IsFinite(angles))
            {
                angles = Vector3.Zero;
            }

            if (master != 0)
            {
                if (!TryGetVector(node, ScaleKey, out var scale) || !IsFinite(scale))
                {
                    scale = Vector3.One;
                }

                if (!copies.TryGetValue(master, out var places))
                {
                    copies[master] = places = [];
                }

                places.Add(new PlacedCopy(name,
                    Matrix4x4.CreateScale(scale) * Turn(angles) * Matrix4x4.CreateTranslation(position)));
                continue;
            }

            TryGetName(node, VariableKey, out var variable);
            TryGetName(node, TimeOfDayKey, out var timeOfDay);
            var rotation = kind == Vehicle && ReadNext(node, array, structures) is { } next && Facing(next - position) is { } facing
                ? facing
                : CreateNodeArrayRotation(angles);
            var place = new PlacedNode(name, position, rotation, TryGetName(node, SkeletonKey, out _),
                new Ps2WorldzoneNodeGates(node.Flags.Contains(CreatedAtStart), variable, timeOfDay,
                    node.Flags.Contains(AbsentInNetGames)));
            if (model is null)
            {
                objects.TryAdd(name, place);
            }
            else if (models.TryGetValue(model, out var modelPlaces))
            {
                modelPlaces.Add(place);
            }
            else
            {
                models[model] = [place];
            }
        }
    }

    // Every car's node has the angles 0. Its script starts with Car_Generic01, which calls Obj_FollowPathLinked, and that turns
    // the car toward the node it is linked to first. The front of a car is at +Z.
    private static Quaternion? Facing(Vector3 way) => way.X * way.X + way.Z * way.Z < 1f
        ? null
        : Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(way.X, way.Z));

    // Links are places in the array of nodes that the node is in.
    private static Vector3? ReadNext(ResolvedStruct node, ArrayValue nodes, Ps2WorldzoneQbStructResolver structures) =>
        node.Fields.TryGetValue(LinksKey, out var links) && links is ArrayValue { Items: [IntegerValue { Integer: >= 0 and var first }, ..] } &&
        first < nodes.Items.Count && nodes.Items[first] is StructValue target && structures.TryResolveInline(target, out var next) &&
        TryGetVector(next, PositionKey, out var position) && IsFinite(position)
            ? position
            : null;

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
                parts[name] = HeightAlongY * Turn(angles) * Matrix4x4.CreateTranslation(position);
            }
        }

        return parts;
    }

    // The order of the program that wrote the nodes. It shows where a level has the same thing twice, stored in place: the two
    // become one when each is turned back by its own node. The game turns what moves in another order: CreateNodeArrayRotation.
    private static Matrix4x4 Turn(Vector3 angles) =>
        Matrix4x4.CreateRotationX(angles.X) * Matrix4x4.CreateRotationZ(angles.Z) * Matrix4x4.CreateRotationY(angles.Y);

    /// <summary>Reads the names and values of a script in a zone's package, or returns null when it cannot be read.</summary>
    internal static IReadOnlyDictionary<uint, IValue>? ReadGlobals(byte[] package, ArchiveEntry entry)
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
    /// <param name="Copies">The copies of parts of that geometry, by the checksum of the part's name.</param>
    internal sealed record Placements(IReadOnlyList<PlacedModel> Models, IReadOnlyDictionary<uint, PlacedNode> Objects,
        IReadOnlyDictionary<uint, List<PlacedCopy>> Copies);

    /// <summary>A copy of a part of the level.</summary>
    /// <param name="Name">The checksum of its own name.</param>
    /// <param name="Place">Its size, its turn and its position. The part itself is stored around its origin and unturned.</param>
    internal readonly record struct PlacedCopy(uint Name, Matrix4x4 Place);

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
