using System.Globalization;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool;

/// <summary>
///     Sections the Display Settings visibility-group list so multi-object
///     level-area toggles, single-object props, alternate-geometry variants,
///     a menu's one-at-a-time models and the parts the game hides read as
///     separate subgroups. The first three are alphabetized; the menu models
///     and hidden parts keep the order the source lists them in.
/// </summary>
internal static class MeshConverterTabVisibilitySections
{
    private const int MenuModelSection = 3;
    private const int EnginePartMaskSection = 4;

    private static readonly string[] SectionHeaders =
    [
        "Level areas / room streaming",
        "Individual objects / props",
        "Alternate geometry",
        "Menu models",
        "Parts the game hides",
        "Other"
    ];

    /// <summary>
    ///     Partitions <paramref name="groups" /> into display sections, each
    ///     sorted alphabetically by label (ordinal, case-insensitive) except
    ///     the menu models and the parts the game hides, which keep their
    ///     definition order. Empty sections are omitted; sources this build
    ///     does not recognize land in a trailing "Other" section.
    /// </summary>
    internal static IReadOnlyList<(string Header, IReadOnlyList<ModelVisibilityGroup> Groups)>
        Build(IReadOnlyList<ModelVisibilityGroup> groups)
    {
        return groups
            .GroupBy(GetSectionIndex)
            .OrderBy(static section => section.Key)
            .Select(static section => (
                SectionHeaders[section.Key],
                (IReadOnlyList<ModelVisibilityGroup>)(section.Key is MenuModelSection or EnginePartMaskSection
                    ? section.ToArray()
                    : section
                        .OrderBy(static group => group.Label, StringComparer.OrdinalIgnoreCase)
                        .ToArray())))
            .ToArray();
    }

    /// <summary>
    ///     Applies the user's switch of one group to every box in
    ///     <paramref name="list" /> and to <paramref name="overrides" /> by
    ///     <see cref="ModelVisibilityChoice" />: checking a choice clears its
    ///     siblings, and the last choice of a set that needs one stays checked.
    /// </summary>
    /// <param name="list">The panel holding the group boxes; each box's tag is its group.</param>
    /// <param name="toggled">The group the user switched.</param>
    /// <param name="isChecked">The state the user asked for.</param>
    /// <param name="overrides">The tab's visibility overrides, updated in place.</param>
    /// <returns>Whether any group's state changed, so the preview needs a reload.</returns>
    internal static bool ApplyToggle(
        Panel list,
        ModelVisibilityGroup toggled,
        bool isChecked,
        Dictionary<string, bool> overrides)
    {
        var boxes = list.Children.OfType<CheckBox>().ToArray();
        var groups = boxes.Select(static box => box.Tag).OfType<ModelVisibilityGroup>().ToArray();
        var states = ModelVisibilityChoice.Apply(groups, toggled.Id, isChecked, overrides);
        var changed = false;
        foreach (var box in boxes)
        {
            if (box.Tag is not ModelVisibilityGroup group || !states.TryGetValue(group.Id, out var state))
            {
                continue;
            }

            box.IsChecked = state;
            changed |= !overrides.TryGetValue(group.Id, out var before) || before != state;
            overrides[group.Id] = state;
        }

        return changed;
    }

    private static int GetSectionIndex(ModelVisibilityGroup group)
    {
        // The source enum may grow (other sessions add members); anything this
        // build does not recognize files under "Other" instead of throwing.
        return group.Source switch
        {
            ModelVisibilityGroupSource.TriggerRange =>
                IsSingleObjectTriggerRange(group.SourceReference) ? 1 : 0,
            ModelVisibilityGroupSource.AlternateGeometry => 2,
            ModelVisibilityGroupSource.MenuModelChoice => MenuModelSection,
            ModelVisibilityGroupSource.EnginePartMask => EnginePartMaskSection,
            _ => SectionHeaders.Length - 1
        };
    }

    /// <summary>
    ///     A trigger range covering exactly one object suffix is an individual
    ///     prop toggle rather than a room-streaming area. The resolver formats
    ///     SourceReference as SetVisibilityByName("prefix", first, last), so
    ///     equal endpoints mean a single matched object; an unrecognized
    ///     reference conservatively stays in the level-area section.
    /// </summary>
    private static bool IsSingleObjectTriggerRange(string sourceReference)
    {
        if (!sourceReference.StartsWith("SetVisibilityByName(", StringComparison.Ordinal)
            || !sourceReference.EndsWith(')'))
        {
            return false;
        }

        var parts = sourceReference[..^1].Split(',');
        return parts.Length >= 3
               && int.TryParse(
                   parts[^2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var first)
               && int.TryParse(
                   parts[^1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var last)
               && first == last;
    }
}
