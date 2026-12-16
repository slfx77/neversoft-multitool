// SPDX-License-Identifier: 0BSD

using System.Globalization;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     The nodes of a THPS4, Underground or Underground 2 level, from the script beside its scene: which parts of the scene are
///     there from the start, where the movable ones stand, and which models stand in the level. A switch in the document shows
///     what is not there from the start.
/// </summary>
internal sealed class LevelNodes
{
    /// <summary>The switch for the parts that only a script creates, such as the cones of a goal or what an event leaves behind.</summary>
    internal const string ScriptedPartsId = "level.scripted-parts";

    /// <summary>The switch for the lights that the game creates when it is night.</summary>
    internal const string NightId = "level.night-lights";

    /// <summary>How the switch for the ramps of one pro set begins.</summary>
    internal const string ProSetIdPrefix = "level.pro-set.";

    /// <summary>The switch for the models that only a script creates, such as the cars of one goal.</summary>
    internal const string ScriptedModelsId = "level.scripted-models";

    /// <summary>How the switch for a kind of item begins, such as the letters to collect.</summary>
    internal const string ItemsIdPrefix = "level.items.";

    private const string NetworkSuffix = "_net";
    private const string NightPrefix = "NightOn";
    private const string ProSetPrefix = "ProSet";
    private static readonly uint LevelGeometry = QbChecksum.HashLower("LevelGeometry");
    private static readonly uint LevelObject = QbChecksum.HashLower("LevelObject");

    // Those who walk about name a model only for the program that places the nodes. The game builds most of them from a profile.
    private static readonly uint Pedestrian = QbChecksum.HashLower("Pedestrian");

    private readonly Dictionary<uint, Part> _parts = [];
    private readonly List<Model> _models = [];
    private readonly IReadOnlyDictionary<string, bool>? _choices;
    private readonly bool _isNetworkLevel;

    private LevelNodes(IReadOnlyDictionary<string, bool>? choices, bool isNetworkLevel)
    {
        _choices = choices;
        _isNetworkLevel = isNetworkLevel;
    }

    /// <summary>The nodes for parts of the scene, by the checksum of the part's name. A part without a node is always there.</summary>
    internal IReadOnlyDictionary<uint, Part> Parts => _parts;

    /// <summary>The nodes that name a model file.</summary>
    internal IReadOnlyList<Model> Models => _models;

    /// <summary>Reads the nodes of a level from the script beside its scene.</summary>
    /// <param name="scene">The scene.</param>
    /// <param name="choices">What the viewer chose, by the switch.</param>
    /// <param name="token">Cancels the reading.</param>
    /// <returns>The nodes, or null when there is no such script or it has none. The scene is then shown as it is stored.</returns>
    internal static LevelNodes? TryRead(AssetSource scene, IReadOnlyDictionary<string, bool>? choices, CancellationToken token)
    {
        var level = Path.GetFileName(scene.EntryName.Replace('\\', '/')).Split('.')[0];
        var isNetworkLevel = level.EndsWith(NetworkSuffix, StringComparison.OrdinalIgnoreCase);
        if (isNetworkLevel)
        {
            level = level[..^NetworkSuffix.Length];
        }

        try
        {
            return scene.TryReadRelativeCompanion(level + ".qb") is { } script
                ? Read(new Thps3ProQb(QbFile.Parse(script, level), token), level, isNetworkLevel, choices)
                : null;
        }
        catch (Exception failure) when (Thps4Ps2LevelSources.IsInputFailure(failure))
        {
            return null;
        }
    }

    /// <summary>Reads the nodes of a level.</summary>
    /// <param name="script">The level's script.</param>
    /// <param name="level">The level's name, as its files have it.</param>
    /// <param name="isNetworkLevel">Whether this is the level as network games load it.</param>
    /// <param name="choices">What the viewer chose, by the switch.</param>
    /// <returns>The nodes, or null when the script has none for what the level shows.</returns>
    internal static LevelNodes? Read(
        Thps3ProQb script, string level, bool isNetworkLevel, IReadOnlyDictionary<string, bool>? choices)
    {
        // Underground 2 puts the level's name in front.
        var list = script.Global(QbChecksum.HashLower("NodeArray")) ?? script.Global(QbChecksum.HashLower(level + "_NodeArray"));
        if (list is not { Kind: QbTokenType.StartArray } stored)
        {
            return null;
        }

        var nodes = new LevelNodes(choices, isNetworkLevel);
        foreach (var node in stored.Elements())
        {
            nodes.Add(WithSharedFields(script, node));
        }

        return nodes._parts.Count > 0 || nodes._models.Count > 0 ? nodes : null;
    }

    /// <summary>Whether something is there, by the engine's rules: ParseNodeArray in the released source of Underground.</summary>
    /// <param name="gates">When it is there.</param>
    internal bool IsThere(Gates gates) =>
        !(_isNetworkLevel && gates.IsAbsentInNetGames) &&
        (gates.IsCreatedAtStart || _choices?.GetValueOrDefault(gates.Switch) == true);

    /// <summary>Adds a switch to a document for every kind of thing that is not there from the start.</summary>
    /// <param name="document">The document.</param>
    /// <param name="nodes">When each thing is there.</param>
    internal void AddSwitches(ModelDocument document, IEnumerable<Gates> nodes)
    {
        var kinds = nodes.Where(node => !node.IsCreatedAtStart && !(_isNetworkLevel && node.IsAbsentInNetGames))
            .GroupBy(static node => node.Switch).OrderBy(static kind => kind.Key, StringComparer.Ordinal);
        foreach (var kind in kinds)
        {
            document.VisibilityGroups.Add(new ModelVisibilityGroup
            {
                Id = kind.Key,
                Label = kind.First().Label,
                DefaultEnabled = false,
                IsEnabled = _choices?.GetValueOrDefault(kind.Key) == true,
                Source = ModelVisibilityGroupSource.TriggerCondition,
                SourceReference = $"nodes without CreatedAtStart ({kind.Count()} nodes)"
            });
        }
    }

    private void Add(List<Thps3ProQb.Value> fields)
    {
        if (Field(fields, "Name") is not { } name)
        {
            return;
        }

        var kind = Field(fields, "Class")?.Key;
        if (kind == LevelGeometry || kind == LevelObject)
        {
            var (id, label) = SwitchForPart(name.Name);
            _parts[name.Key] = new Part(
                kind == LevelObject ? ReadPlace(fields) : null, Flag(fields, "Occluder"), ReadGates(fields, id, label));
        }
        else if (kind != Pedestrian && ReadModelPath(fields) is { } path)
        {
            var item = LevelItems.Find(path);
            _models.Add(new Model(name.Name, path, ReadPlace(fields), ReadGates(fields,
                item is { Folder: var folder } ? ItemsIdPrefix + folder : ScriptedModelsId, item?.Label ?? "Models that a script creates")));
        }
    }

    // Without a model of its own a node says "none", and skaters and animals have skins.
    private static string? ReadModelPath(List<Thps3ProQb.Value> fields) =>
        Field(fields, "Model") is { Kind: QbTokenType.String or QbTokenType.LocalString } model &&
        model.Text.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase)
            ? AssetSource.NormalizeRelativeCompanionPath(model.Text[..^".mdl".Length])
            : null;

    private static Gates ReadGates(List<Thps3ProQb.Value> fields, string id, string label) =>
        new(Flag(fields, "CreatedAtStart"), Flag(fields, "AbsentInNetGames"), id, label);

    // A node can name structures whose fields it shares with other nodes. Its own fields come first.
    private static List<Thps3ProQb.Value> WithSharedFields(Thps3ProQb script, Thps3ProQb.Value node)
    {
        const int mostStructures = 32;
        var fields = new List<Thps3ProQb.Value> { node };
        for (var i = 0; i < fields.Count && fields.Count < mostStructures; i++)
        {
            foreach (var (key, data) in fields[i].Fields())
            {
                if (data is null && script.Global(key.Key) is { Kind: QbTokenType.StartStruct } shared)
                {
                    fields.Add(shared);
                }
            }
        }

        return fields;
    }

    private static Thps3ProQb.Value? Field(List<Thps3ProQb.Value> fields, string name)
    {
        foreach (var structure in fields)
        {
            if (structure.Field(name) is { } value)
            {
                return value;
            }
        }

        return null;
    }

    private static bool Flag(List<Thps3ProQb.Value> fields, string name) => fields.Exists(structure => structure.Flag(name));

    private static Matrix4x4 ReadPlace(List<Thps3ProQb.Value> fields)
    {
        // "Position" is the older field, with the depth the other way round.
        var position = Field(fields, "Pos")?.Vector ??
                       (Field(fields, "Position")?.Vector ?? Vector3.Zero) * new Vector3(1, 1, -1);
        var angles = Field(fields, "Angles")?.Vector ?? Vector3.Zero;
        return Matrix4x4.CreateFromQuaternion(Ps2WorldzoneQbObjectResolver.CreateNodeArrayRotation(angles)) *
               Matrix4x4.CreateTranslation(position);
    }

    // The scripts create and remove parts by the beginning of their names.
    private static (string Id, string Label) SwitchForPart(string name)
    {
        if (name.StartsWith(NightPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return (NightId, "Night lights");
        }

        if (name.StartsWith(ProSetPrefix, StringComparison.OrdinalIgnoreCase) && name.Length > ProSetPrefix.Length &&
            char.IsAsciiDigit(name[ProSetPrefix.Length]))
        {
            var number = name[ProSetPrefix.Length].ToString(CultureInfo.InvariantCulture);
            return (ProSetIdPrefix + number, "Pro set " + number);
        }

        return (ScriptedPartsId, "Parts that a script creates");
    }

    /// <summary>When something is there.</summary>
    /// <param name="IsCreatedAtStart">Whether it is there when the level starts.</param>
    /// <param name="IsAbsentInNetGames">Whether network games leave it out.</param>
    /// <param name="Switch">The switch that shows it when it is not there from the start.</param>
    /// <param name="Label">What the switch says.</param>
    internal readonly record struct Gates(bool IsCreatedAtStart, bool IsAbsentInNetGames, string Switch, string Label);

    /// <summary>The node of a part of the scene.</summary>
    /// <param name="Place">Where a movable part stands and how it is turned, or null for a part that is stored in its place.</param>
    /// <param name="IsOccluder">Whether it only hides what lies behind it. The game never draws such a part.</param>
    /// <param name="Gates">When it is there.</param>
    internal readonly record struct Part(Matrix4x4? Place, bool IsOccluder, Gates Gates);

    /// <summary>The node of a car or an item.</summary>
    /// <param name="Name">The node's name.</param>
    /// <param name="Path">The model's path below <c>models</c>, without an extension.</param>
    /// <param name="Place">Where it stands and how it is turned.</param>
    /// <param name="Gates">When it is there.</param>
    internal readonly record struct Model(string Name, string Path, Matrix4x4 Place, Gates Gates);
}
