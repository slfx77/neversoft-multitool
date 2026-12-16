// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Townspeople;

/// <summary>Dresses the people of one level. Where the game leaves a part to chance, everyone gets the same one every time.</summary>
/// <remarks>THUG source: <c>resolve_randomized_desc_ids</c>, Gfx/CasUtils.cpp and <c>ScriptPreselectRandomPedestrians</c>.</remarks>
/// <param name="scripts">The game's lists of parts.</param>
/// <param name="level">The script that loads the level, by which a part says where it can be drawn.</param>
internal sealed class TownWardrobe(ThugSkaterScripts scripts, uint level)
{
    private static readonly uint Part = QbChecksum.HashLower("desc_id");
    private static readonly uint ByChance = QbChecksum.HashLower("randomized_desc_id");
    private static readonly uint ByNumber = QbChecksum.HashLower("random_index");
    private static readonly uint NeverByChance = QbChecksum.HashLower("no_random");

    private readonly Dictionary<(uint Slot, uint Part), int> _drawn = [];

    /// <summary>Reads what someone is made of.</summary>
    /// <param name="profile">The profile in the scripts.</param>
    /// <param name="draw">Gives the next lot, from zero up to one.</param>
    internal ThugSkaterAppearance Dress(Thps3ProQb.Value profile, Func<float> draw)
    {
        var fields = QbScriptStruct.Read(profile);
        var appearance = new ThugSkaterAppearance(fields);

        // Head, arms and legs need the same colour. The first part that has one decides.
        uint? colour = null;
        foreach (var slot in fields.Where(static field => field.Value is List<QbStructBuffer.Component>).Select(static field => field.NameChecksum))
        {
            var choice = appearance.Slot(slot)!;
            var part = choice.Value(ByNumber) is int number ? Count(slot, colour, number) : null;
            if (choice.Flags.Contains(ByChance))
            {
                part = Draw(slot, colour, draw);
            }

            if (part?.Name("desc_id") is not { } name)
            {
                continue;
            }

            colour = part.Name("random_set") ?? colour;
            var drawn = new QbScriptParameters();
            drawn.Set(Part, name);
            appearance.Set(slot, drawn);
        }

        return appearance;
    }

    // Nothing comes a second time before everything else has come once.
    private ThugSkaterOption? Draw(uint slot, uint? colour, Func<float> draw)
    {
        var options = Allowed(slot, colour);
        if (options.Count == 0)
        {
            return null;
        }

        var least = options.Min(option => Drawn(slot, option));
        var fresh = options.FindAll(option => Drawn(slot, option) == least);
        var drawn = fresh[(int)(draw() * fresh.Count)];
        _drawn[(slot, drawn.Name("desc_id") ?? 0)] = least + 1;
        return drawn;
    }

    private ThugSkaterOption? Count(uint slot, uint? colour, int number)
    {
        var options = Allowed(slot, colour);
        return options.Count == 0 ? null : options[number % options.Count];
    }

    private int Drawn(uint slot, ThugSkaterOption option) => _drawn.GetValueOrDefault((slot, option.Name("desc_id") ?? 0));

    private List<ThugSkaterOption> Allowed(uint slot, uint? colour) =>
    [
        .. scripts.Options(slot).Where(option => !option.Fields.Flags.Contains(NeverByChance) && IsForLevel(option) &&
            (colour is null || option.Name("random_set") is not { } own || own == colour))
    ];

    private bool IsForLevel(ThugSkaterOption option) =>
        Names(option, "level_specific")?.Contains(level) ?? Names(option, "exclude_from_levels")?.Contains(level) != true;

    private static IEnumerable<uint>? Names(ThugSkaterOption option, string field) =>
        (option.Fields.Value(field) as List<QbStructBuffer.Component>)?.Select(static name => name.Value).OfType<uint>();
}
