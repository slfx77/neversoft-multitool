// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>The scripts that hold the skater editor's lists and rules.</summary>
internal sealed class ThugSkaterScripts
{
    internal const string ListScript = "scripts/game/cas_parts.qb";

    // Underground 2 has no deck layers.
    private static readonly string[] Files =
    [
        ListScript, "scripts/game/cas_skater_m.qb", "scripts/game/cas_skater_f.qb", "scripts/game/cas_skater_shared.qb",
        "scripts/game/decks.qb", "scripts/game/deck_layers.qb", "scripts/game/cas_logos.qb", "scripts/game/scaling.qb",
        "scripts/game/skater/iniskater_exceptions.qb", "scripts/game/skater/skater_profile.qb", "scripts/game/casutils.qb",
        "scripts/cas_ped_m.qb", "scripts/cas_ped_f.qb", "scripts/profile_ped.qb", "levels/mainmenu/mainmenu_scripts.qb"
    ];

    private static readonly uint OptionName = QbChecksum.HashLower("desc_id");
    private static readonly uint BuildScript = QbChecksum.HashLower("create_model_from_appearance");
    private static readonly uint SpreadHeadColour = QbChecksum.HashLower("ModelPropagateHeadColor");

    private readonly IReadOnlyList<Thps3ProQb> _files;
    private readonly Dictionary<uint, Dictionary<uint, Thps3ProQb.Value>> _lists = [];

    internal ThugSkaterScripts(IReadOnlyList<Thps3ProQb> files)
    {
        _files = files;
        Slots = [.. Entries("master_editable_list")];
        Layers = [.. Entries("master_uv_list")];
        Scales = [.. Entries("master_scaling_list").Select(entry => entry.Name("part"))];
    }

    /// <summary>The editor's lists, in the order the game builds them in: which part each one fills and which layers it colours.</summary>
    internal IReadOnlyList<QbScriptParameters> Slots { get; }

    /// <summary>The layers whose picture a player can move.</summary>
    internal IReadOnlyList<QbScriptParameters> Layers { get; }

    /// <summary>The groups of joints a player can scale.</summary>
    internal IReadOnlyList<uint> Scales { get; }

    /// <summary>Whether the game gives the skin of a skater the colour of the head, as Underground 2 does.</summary>
    internal bool SpreadsHeadColour => Function(BuildScript)?.Calls(SpreadHeadColour) ?? false;

    /// <summary>Reads the scripts of a game.</summary>
    /// <param name="find">Finds a file of the game, or returns null.</param>
    /// <param name="token">Cancels the reading.</param>
    internal static ThugSkaterScripts Read(Func<string, string?> find, CancellationToken token)
    {
        var files = new List<Thps3ProQb>();
        foreach (var path in Files.Select(find).OfType<string>())
        {
            token.ThrowIfCancellationRequested();
            files.Add(new Thps3ProQb(QbFile.Parse(path), token));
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

    /// <summary>The choice in a list, or null when the list has none of that name.</summary>
    internal ThugSkaterOption? Option(uint slot, uint name)
    {
        if (!_lists.TryGetValue(slot, out var list))
        {
            _lists[slot] = list = [];
            if (Global(slot) is { Kind: QbTokenType.StartArray } options)
            {
                foreach (var option in options.Elements())
                {
                    if (option.Field("desc_id") is { Kind: QbTokenType.Name } id)
                    {
                        // The game takes the first one it finds.
                        list.TryAdd(id.Key, option);
                    }
                }
            }
        }

        return list.TryGetValue(name, out var found) ? new ThugSkaterOption(found, Fields(found)) : null;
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
