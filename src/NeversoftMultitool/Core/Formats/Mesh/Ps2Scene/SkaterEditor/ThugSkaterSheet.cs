// SPDX-License-Identifier: 0BSD

using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>What a player chose for a skater, with the texts and files of the game.</summary>
/// <param name="Choices">One entry for each of the editor's lists that the skater has something in, in the game's order.</param>
/// <param name="Sizes">The groups of joints the player scaled.</param>
internal sealed record ThugSkaterSheet(IReadOnlyList<ThugSkaterSheet.Choice> Choices, IReadOnlyList<ThugSkaterSheet.Size> Sizes)
{
    /// <summary>A choice in one of the editor's lists.</summary>
    /// <param name="Slot">The list.</param>
    /// <param name="Name">The chosen entry, or null when the part only has a colour or a placement.</param>
    /// <param name="Description">The text the editor shows for it, or null.</param>
    /// <param name="Models">Its model files, as the scripts spell them.</param>
    /// <param name="Pictures">The pictures it puts in the place of others, with the part they go to.</param>
    /// <param name="Colour">Its colour, or null when it keeps the one of its pictures.</param>
    /// <param name="Placement">How the player moved its picture, or null.</param>
    internal sealed record Choice(uint Slot, uint? Name, string? Description, IReadOnlyList<string> Models,
        IReadOnlyList<(uint? Target, string Old, string New)> Pictures, ThugSkaterColour? Colour, ThugSkaterPlacement? Placement);

    /// <summary>A group of joints with a size of its own.</summary>
    /// <param name="Group">The group.</param>
    /// <param name="Percent">The size along each axis in percent.</param>
    internal sealed record Size(uint Group, Vector3 Percent);

    /// <summary>Looks up everything a skater is made of.</summary>
    /// <param name="scripts">The game's scripts.</param>
    /// <param name="appearance">The skater as it was saved, before the outfit rules change it.</param>
    internal static ThugSkaterSheet Create(ThugSkaterScripts scripts, ThugSkaterAppearance appearance)
    {
        var choices = new List<Choice>();
        foreach (var slot in scripts.Slots.Concat(scripts.Layers).Select(entry => entry.Name("part")).Distinct())
        {
            if (appearance.Slot(slot) is { } choice)
            {
                var option = scripts.Option(slot, appearance);
                choices.Add(new Choice(slot, choice.Value("desc_id") as uint?, option?.Text("frontend_desc"),
                    [.. option?.Meshes ?? []], [.. option?.Pictures ?? []], ThugSkaterColour.Of(choice, option),
                    ThugSkaterPlacement.Of(choice)));
            }
        }

        return new ThugSkaterSheet(choices, [.. Sized(scripts, appearance)]);
    }

    private static IEnumerable<Size> Sized(ThugSkaterScripts scripts, ThugSkaterAppearance appearance)
    {
        foreach (var group in scripts.Scales)
        {
            if (ThugSkaterScale.Chosen(appearance.Slot(group)) is { } factor)
            {
                yield return new Size(group, factor * 100);
            }
        }
    }
}
