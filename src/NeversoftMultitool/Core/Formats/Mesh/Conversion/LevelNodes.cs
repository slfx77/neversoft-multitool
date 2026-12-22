// SPDX-License-Identifier: 0BSD

using System.Globalization;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     The nodes of a THPS3, THPS4, Underground or Underground 2 level, from the script beside its scene: which parts of the scene are
///     there from the start, where the movable ones stand, and which models and people stand in the level. A switch in the
///     document shows what is not there from the start.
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

    /// <summary>The switch for the people and animals.</summary>
    internal const string PeopleId = "level.people";

    /// <summary>The switch for the people and animals that only a script creates, such as those of one goal.</summary>
    internal const string ScriptedPeopleId = "level.scripted-people";

    private const string NightPrefix = "NightOn";
    private const string ProSetPrefix = "ProSet";
    private static readonly uint LevelGeometry = QbChecksum.HashLower("LevelGeometry");
    private static readonly uint LevelObject = QbChecksum.HashLower("LevelObject");

    // THPS3 names a piece of its scene so. Its loader hides such a piece when it lacks CreatedAtStart (SLUS-20013 0x16AF58).
    private static readonly uint EnvironmentObject = QbChecksum.HashLower("EnvironmentObject");

    private static readonly uint Pedestrian = QbChecksum.HashLower("Pedestrian");

    // THPS3's people and animals of other classes, which have models that bend.
    private static readonly uint PedestrianPro = QbChecksum.HashLower("Pedestrian_Pro");
    private static readonly uint AnimatingObject = QbChecksum.HashLower("AnimatingObject");

    private readonly Dictionary<uint, Part> _parts = [];
    private readonly Dictionary<uint, string> _partNames = [];
    private readonly List<Model> _models = [];
    private readonly List<LevelPerson> _people = [];
    private readonly HashSet<uint> _present = [];
    private readonly IReadOnlyDictionary<string, bool>? _choices;
    private readonly bool _isNetworkLevel;
    private readonly uint[] _pieces;
    private readonly bool _isThps3;

    private LevelNodes(IReadOnlyDictionary<string, bool>? choices, bool isNetworkLevel, uint[] pieces, bool isThps3)
    {
        _choices = choices;
        _isNetworkLevel = isNetworkLevel;
        _pieces = pieces;
        _isThps3 = isThps3;
    }

    /// <summary>The nodes for parts of the scene, by the checksum of the part's name. A part without a node is always there.</summary>
    internal IReadOnlyDictionary<uint, Part> Parts => _parts;

    /// <summary>The nodes that name a model file.</summary>
    internal IReadOnlyList<Model> Models => _models;

    /// <summary>The nodes for people and animals.</summary>
    internal IReadOnlyList<LevelPerson> People => _people;

    /// <summary>Whether the viewer wants to see the people and animals.</summary>
    internal bool ShowsPeople => _choices?.GetValueOrDefault(PeopleId, true) != false;

    /// <summary>Whether a node of this name is there from the start.</summary>
    internal bool HasAtStart(uint name) => _present.Contains(name);

    /// <summary>Reads the nodes of a level from the script beside its scene.</summary>
    /// <param name="scene">The scene.</param>
    /// <param name="choices">What the viewer chose, by the switch.</param>
    /// <param name="token">Cancels the reading.</param>
    /// <returns>The nodes, or null when there is no such script or it has none. The scene is then shown as it is stored.</returns>
    internal static LevelNodes? TryRead(AssetSource scene, IReadOnlyDictionary<string, bool>? choices, CancellationToken token)
    {
        try
        {
            using var files = LevelFiles.Of(scene);
            if (files?.ReadNodes() is not { } bytes)
            {
                return null;
            }

            var script = new Thps3ProQb(QbFile.Parse(bytes, files.Name), token);
            var nodes = Read(script, files.Name, files.IsNetworkLevel, choices);
            nodes?.TurnAlongPaths(new QbScriptSet([script, .. files.ReadSharedScripts(token)]), token);
            return nodes;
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
        Thps3ProQb script, string level, bool isNetworkLevel, IReadOnlyDictionary<string, bool>? choices) =>
        Read(script, level, isNetworkLevel, choices, [LevelGeometry, LevelObject], false);

    /// <summary>Reads the nodes of a THPS3 level, which name the pieces of its scene EnvironmentObject.</summary>
    /// <param name="script">The level's script.</param>
    /// <param name="choices">What the viewer chose, by the switch.</param>
    /// <returns>The nodes, or null when the script has none for what the level shows.</returns>
    internal static LevelNodes? ReadThps3(Thps3ProQb script, IReadOnlyDictionary<string, bool>? choices) =>
        Read(script, string.Empty, false, choices, [EnvironmentObject], true);

    /// <summary>Applies what the level's start script creates and removes to the parts, models and people that it names.</summary>
    /// <param name="changes">The creations and removals, in the order they happen.</param>
    internal void Start(IReadOnlyList<Thps3Ps2LevelStart.Change> changes)
    {
        foreach (var change in changes)
        {
            foreach (var (key, text) in _partNames)
            {
                if (change.Applies(key, text))
                {
                    var part = _parts[key];
                    _parts[key] = part with { Gates = part.Gates with { IsCreatedAtStart = change.Creates } };
                }
            }

            for (var index = 0; index < _models.Count; index++)
            {
                if (_models[index] is var model && change.Applies(model.Key, model.Name))
                {
                    _models[index] = model with { Gates = model.Gates with { IsCreatedAtStart = change.Creates } };
                }
            }

            for (var index = 0; index < _people.Count; index++)
            {
                if (_people[index] is var person && change.Applies(person.Key, person.Name))
                {
                    _people[index] = person with { Gates = person.Gates with { IsCreatedAtStart = change.Creates } };
                }
            }
        }
    }

    private static LevelNodes? Read(Thps3ProQb script, string level, bool isNetworkLevel,
        IReadOnlyDictionary<string, bool>? choices, uint[] pieces, bool isThps3)
    {
        // Underground 2 puts the level's name in front.
        var list = script.Global(QbChecksum.HashLower("NodeArray")) ?? script.Global(QbChecksum.HashLower(level + "_NodeArray"));
        if (list is not { Kind: QbTokenType.StartArray } stored)
        {
            return null;
        }

        var nodes = new LevelNodes(choices, isNetworkLevel, pieces, isThps3);
        var all = stored.Elements().Select(node => WithSharedFields(script, node)).ToList();
        var positions = all.ConvertAll(ReadLinkedPosition);
        foreach (var fields in all)
        {
            nodes.Add(fields, positions);
        }

        return nodes._parts.Count > 0 || nodes._models.Count > 0 || nodes._people.Count > 0 ? nodes : null;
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

    /// <summary>Moves the models, people and animals as their scripts do first.</summary>
    /// <param name="start">
    ///     From the script one starts with, the node it links to first and where its node has it: where it stands, the animation it
    ///     plays or null, and whether it stays. One that takes itself away is there only later, as far as the level's start goes.
    /// </param>
    internal void Move(Func<uint?, Vector3?, Matrix4x4, (Matrix4x4 Place, uint? Clip, bool Stays)> start)
    {
        for (var index = 0; index < _models.Count; index++)
        {
            var model = _models[index];
            var (place, _, stays) = start(model.Script, model.Next, model.Place);
            _models[index] = model with { Place = place, Gates = Stay(model.Gates, stays) };
        }

        for (var index = 0; index < _people.Count; index++)
        {
            var person = _people[index];
            var (place, clip, stays) = start(person.Script, person.Next, person.Place);
            _people[index] = person with { Place = place, Plays = clip, Gates = Stay(person.Gates, stays) };
        }

        static Gates Stay(Gates gates, bool stays) => stays ? gates : gates with { IsCreatedAtStart = false };
    }

    /// <summary>Turns the cars and walkers toward their paths, as the scripts they start with do.</summary>
    /// <param name="scripts">The scripts of the level and the game.</param>
    /// <param name="token">Cancels the work.</param>
    internal void TurnAlongPaths(QbScriptSet scripts, CancellationToken token)
    {
        var answers = new Dictionary<uint, bool>();
        Move((script, next, place) =>
        {
            token.ThrowIfCancellationRequested();
            if (script is { } name && next is { } to)
            {
                if (!answers.TryGetValue(name, out var turns))
                {
                    answers[name] = turns = LevelNodeScript.FacesNext(scripts, name);
                }

                if (turns && LevelNodeScript.Toward(place.Translation, to) is { } turn)
                {
                    return (Matrix4x4.CreateFromQuaternion(turn) * Matrix4x4.CreateTranslation(place.Translation), null, true);
                }
            }

            return (place, null, true);
        });
    }

    private void Add(List<Thps3ProQb.Value> fields, List<Vector3> positions)
    {
        if (Field(fields, "Name") is not { } name)
        {
            return;
        }

        if (Flag(fields, "CreatedAtStart") && !(_isNetworkLevel && Flag(fields, "AbsentInNetGames")))
        {
            _present.Add(name.Key);
        }

        var kind = Field(fields, "Class")?.Key;
        if (kind is { } piece && _pieces.Contains(piece))
        {
            var (id, label) = SwitchForPart(name.Name);
            _partNames[name.Key] = name.Name;
            _parts[name.Key] = new Part(
                kind == LevelObject ? ReadPlace(fields) : null, Flag(fields, "Occluder"), ReadGates(fields, id, label));
        }
        else if (_isThps3 && ReadModelName(fields) is var model &&
                 (kind == Pedestrian || ((kind == PedestrianPro || kind == AnimatingObject) && model is not null)))
        {
            _people.Add(ReadPerson(fields, name) with { Skin = model, Next = ReadNext(fields, positions) });
        }
        else if (kind == Pedestrian)
        {
            _people.Add(ReadPerson(fields, name) with { Next = ReadNext(fields, positions) });
        }
        else if ((_isThps3 ? ReadModelName(fields) : ReadModelPath(fields)) is { } path)
        {
            var item = _isThps3 ? LevelItems.FindThps3(path) : LevelItems.Find(path);
            _models.Add(new Model(name.Name, path, ReadPlace(fields), ReadGates(fields,
                item is { Folder: var folder } ? ItemsIdPrefix + folder : ScriptedModelsId, item?.Label ?? "Models that a script creates"))
            {
                Key = name.Key,
                Script = Name(fields, "TriggerScript"),
                Next = ReadNext(fields, positions)
            });
        }
    }

    // The node that the first of its links leads to.
    private static Vector3? ReadNext(List<Thps3ProQb.Value> fields, List<Vector3> positions) =>
        Field(fields, "Links") is { Kind: QbTokenType.StartArray } links &&
        links.Elements().Take(1).ToArray() is [{ Kind: QbTokenType.Integer } first] && (uint)first.Integer < (uint)positions.Count
            ? positions[first.Integer]
            : null;

    // THPS3 names the folder of the model below Models, which holds a file of the same name.
    private static string? ReadModelName(List<Thps3ProQb.Value> fields) =>
        Field(fields, "Model") is { Kind: QbTokenType.String or QbTokenType.LocalString, Text: var model } &&
        model.Length > 0 && model.IndexOfAny(['/', '\\', '.']) < 0
            ? model
            : null;

    // Without a model of its own a node says "none", and skaters and animals have skins.
    private static string? ReadModelPath(List<Thps3ProQb.Value> fields) =>
        Field(fields, "Model") is { Kind: QbTokenType.String or QbTokenType.LocalString } model &&
        model.Text.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase)
            ? AssetSource.NormalizeRelativeCompanionPath(model.Text[..^".mdl".Length])
            : null;

    private static LevelPerson ReadPerson(List<Thps3ProQb.Value> fields, Thps3ProQb.Value name)
    {
        var gates = ReadGates(fields, ScriptedPeopleId, "People and animals that a script creates");
        var profile = Name(fields, "Profile");
        return new LevelPerson(name.Name, name.Key, ReadPlace(fields), gates)
        {
            // Those with a profile name a model only for the program that places the nodes.
            Skin = profile is null && LastField(fields, "Model") is { Kind: QbTokenType.String or QbTokenType.LocalString } model &&
                   model.Text.EndsWith(".skin", StringComparison.OrdinalIgnoreCase)
                ? model.Text.Replace('\\', '/')
                : null,
            Profile = profile,
            Skeleton = Name(fields, "SkeletonName"),
            Clips = [.. new[] { Name(fields, "AnimName"), Name(fields, "Extra_Anims") }.OfType<uint>()],
            DefaultClip = Name(fields, "defaultAnimName"),
            Script = Name(fields, "TriggerScript")
        };
    }

    private static uint? Name(List<Thps3ProQb.Value> fields, string name) =>
        LastField(fields, name) is { Kind: QbTokenType.Name } value ? value.Key : null;

    // Some people have a field twice. The game then takes the second one.
    private static Thps3ProQb.Value? LastField(List<Thps3ProQb.Value> fields, string name)
    {
        var key = QbChecksum.HashLower(name);
        return fields.Select(structure => structure.Fields().LastOrDefault(field => field.Key.Key == key && field.Data is not null).Data)
            .FirstOrDefault(static value => value is not null);
    }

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

    // Where a node is, for those that link to it. One whose position is missing or is no vector is at the origin, since a
    // waypoint without one must not cost the level its other nodes.
    private static Vector3 ReadLinkedPosition(List<Thps3ProQb.Value> fields)
    {
        if (Field(fields, "Pos") is { Kind: QbTokenType.Vector } pos)
        {
            return pos.Vector;
        }

        return Field(fields, "Position") is { Kind: QbTokenType.Vector } position
            ? position.Vector * new Vector3(1, 1, -1)
            : Vector3.Zero;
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
    internal readonly record struct Model(string Name, string Path, Matrix4x4 Place, Gates Gates)
    {
        /// <summary>The checksum of the node's name, by which scripts create and remove it.</summary>
        internal uint Key { get; init; }

        /// <summary>The script it starts with.</summary>
        internal uint? Script { get; init; }

        /// <summary>Where the first node that it links to is.</summary>
        internal Vector3? Next { get; init; }
    }
}
