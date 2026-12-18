// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>The scripts that hold the skater editor's lists and rules.</summary>
internal sealed class ThugSkaterScripts
{
    private static readonly uint OptionName = QbChecksum.HashLower("desc_id");
    private static readonly uint BuildScript = QbChecksum.HashLower("create_model_from_appearance");
    private static readonly uint SpreadHeadColour = QbChecksum.HashLower("ModelPropagateHeadColor");

    private readonly IReadOnlyList<Thps3ProQb> _files;
    private readonly Dictionary<uint, OrderedDictionary<uint, Thps3ProQb.Value>> _lists = [];

    /// <summary>Reads the lists and rules from the scripts.</summary>
    /// <param name="files">The files. A name that several define has the meaning of the first one.</param>
    /// <param name="partLists">
    ///     The lists of parts, the first of which the scripts must have: by default the skater editor's
    ///     <c>master_editable_list</c>. American Wasteland dresses the people of a level from <c>ped_editable_list</c> and the
    ///     level's own list, such as <c>z_ho_editable_list</c>.
    /// </param>
    internal ThugSkaterScripts(IReadOnlyList<Thps3ProQb> files, IReadOnlyList<string>? partLists = null)
    {
        _files = files;
        partLists ??= ["master_editable_list"];
        Slots =
        [
            .. Entries(partLists[0]),
            .. partLists.Skip(1).Select(name => Global(QbChecksum.HashLower(name))).OfType<Thps3ProQb.Value>()
                .SelectMany(static list => list.Elements()).Select(Fields)
        ];
        Layers = Global(QbChecksum.HashLower("master_uv_list")) is null ? [] : [.. Entries("master_uv_list")];
        Scales = [.. Entries("master_scaling_list").Select(entry => entry.Name("part"))];
    }

    /// <summary>The editor's lists, in the order the game builds them in: which part each one fills and which layers it colours.</summary>
    internal IReadOnlyList<QbScriptParameters> Slots { get; }

    /// <summary>The layers whose picture a player can move. THPS4 has none.</summary>
    internal IReadOnlyList<QbScriptParameters> Layers { get; }

    /// <summary>The groups of joints a player can scale.</summary>
    internal IReadOnlyList<uint> Scales { get; }

    /// <summary>Whether the game gives the skin of a skater the colour of the head, as Underground 2 does.</summary>
    internal bool SpreadsHeadColour => Function(BuildScript)?.Calls(SpreadHeadColour) ?? false;

    /// <summary>Reads the scripts of a game.</summary>
    /// <param name="scripts">The files. A name that several define has the meaning of the first one.</param>
    /// <param name="token">Cancels the reading.</param>
    internal static ThugSkaterScripts Read(IEnumerable<QbFile> scripts, CancellationToken token)
    {
        var files = new List<Thps3ProQb>();
        foreach (var script in scripts)
        {
            token.ThrowIfCancellationRequested();
            files.Add(new Thps3ProQb(script, token));
        }

        return new ThugSkaterScripts(files);
    }

    internal Thps3ProQb.Value? Global(uint name) =>
        _files.Select(file => file.Global(name)).FirstOrDefault(value => value is not null);

    internal Thps3ProQb.Value Require(string name) => Global(QbChecksum.HashLower(name))
        ?? throw new InvalidDataException($"The game's scripts have no '{name}'.");

    internal QbScriptBody? Function(uint name)
    {
        foreach (var file in _files)
        {
            if (file.Function(name) is { } body)
            {
                return file.Lines(body);
            }
        }

        return null;
    }

    /// <summary>All choices in a list, in its order.</summary>
    internal IEnumerable<ThugSkaterOption> Options(uint slot) => List(slot).Values.Select(found => new ThugSkaterOption(found, Fields(found)));

    /// <summary>The choice in a list, or null when the list has none of that name.</summary>
    internal ThugSkaterOption? Option(uint slot, uint name) =>
        List(slot).TryGetValue(name, out var found) ? new ThugSkaterOption(found, Fields(found)) : null;

    private OrderedDictionary<uint, Thps3ProQb.Value> List(uint slot)
    {
        if (!_lists.TryGetValue(slot, out var list))
        {
            _lists[slot] = list = [];
            if (Global(slot) is { Kind: QbTokenType.StartArray } options)
            {
                // American Wasteland writes an empty list as one with a pair of zeros.
                foreach (var option in options.Elements().Where(static option => option.Kind == QbTokenType.StartStruct))
                {
                    // One option of THPS4 has every field twice. The game keeps the second value, and takes the first option of a name.
                    if (Fields(option).Value(OptionName) is uint id)
                    {
                        list.TryAdd(id, option);
                    }
                }
            }
        }

        return list;
    }

    /// <summary>The choice a skater has made in a list, or null.</summary>
    internal ThugSkaterOption? Option(uint slot, ThugSkaterAppearance appearance) =>
        appearance.Slot(slot)?.Value(OptionName) is uint name ? Option(slot, name) : null;

    /// <summary>The fields of a struct. The name of another struct on its own stands for that struct's fields.</summary>
    internal QbScriptParameters Fields(Thps3ProQb.Value value)
    {
        var fields = new QbScriptParameters();
        foreach (var field in QbScriptStruct.Read(value))
        {
            if (field is { NameChecksum: 0, Value: uint name } && Global(name) is { Kind: QbTokenType.StartStruct } shared)
            {
                fields.Append(Fields(shared));
            }
            else
            {
                fields.Append([field]);
            }
        }

        return fields;
    }

    private IEnumerable<QbScriptParameters> Entries(string list) => Require(list).Elements().Select(Fields);
}
