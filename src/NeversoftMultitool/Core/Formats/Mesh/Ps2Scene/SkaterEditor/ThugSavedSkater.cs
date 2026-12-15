// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Saves;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>A skater in a save.</summary>
/// <param name="Mode">The mode American Wasteland keeps the skater for, or null in the other games, which keep one skater.</param>
/// <param name="Appearance">What it is made of, with its player's graphic.</param>
internal sealed record ThugSavedSkater(ThugSavedSkater.GameMode? Mode, ThugSkaterAppearance Appearance)
{
    private const string SkatersField = "customskater";
    private const string AppearanceField = "appearance";
    private const string DetailsField = "info";
    private const string GraphicField = "cag_info";

    private static readonly (string Field, GameMode? Mode)[] Places =
        [("custom", null), ("custom_classic", GameMode.Classic), ("custom_story", GameMode.Story)];

    /// <summary>A mode of American Wasteland.</summary>
    internal enum GameMode
    {
        Classic,
        Story
    }

    /// <summary>Reads the skaters a save holds.</summary>
    /// <param name="data">The save's data.</param>
    internal static IReadOnlyList<ThugSavedSkater> Read(IReadOnlyList<QbStructBuffer.Component> data)
    {
        var skaters = new List<ThugSavedSkater>();
        foreach (var (field, mode) in Places)
        {
            if (Struct(Struct(data, SkatersField), field) is { } skater && Struct(skater, AppearanceField) is { } appearance)
            {
                // Underground 2 keeps one graphic for the whole save, American Wasteland one for each skater.
                var graphic = CreatedGraphic.TryRead(data) ?? CreatedGraphic.TryRead(Struct(skater, DetailsField) ?? [], GraphicField);
                skaters.Add(new ThugSavedSkater(mode, new ThugSkaterAppearance(appearance) { Graphic = graphic }));
            }
        }

        return skaters;
    }

    private static List<QbStructBuffer.Component>? Struct(IReadOnlyList<QbStructBuffer.Component>? fields, string name) =>
        fields?.Value<List<QbStructBuffer.Component>>(name);
}
