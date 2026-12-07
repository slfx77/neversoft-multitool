// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     The rule a visibility list follows when the user switches one group: checking a choice of an exclusive set
///     clears its siblings, and the last checked choice of a set that needs one cannot be cleared. An ordinary
///     exclusive set can still be all off.
/// </summary>
internal static class ModelVisibilityChoice
{
    /// <summary>Returns every group's state after the user sets one group, starting from the groups' own states.</summary>
    /// <param name="groups">The groups the list shows.</param>
    /// <param name="toggledId">The identifier of the group the user switched.</param>
    /// <param name="isChecked">The state the user asked for.</param>
    /// <returns>The state of every group by identifier, usable as visibility overrides.</returns>
    internal static IReadOnlyDictionary<string, bool> Apply(
        IReadOnlyList<ModelVisibilityGroup> groups,
        string toggledId,
        bool isChecked) =>
        Apply(groups, toggledId, isChecked, null);

    /// <summary>Returns every group's state after the user sets one group.</summary>
    /// <param name="groups">The groups the list shows.</param>
    /// <param name="toggledId">The identifier of the group the user switched.</param>
    /// <param name="isChecked">The state the user asked for.</param>
    /// <param name="current">The states before the switch; a group missing here keeps its own state.</param>
    /// <returns>The state of every group by identifier, usable as visibility overrides.</returns>
    internal static IReadOnlyDictionary<string, bool> Apply(
        IReadOnlyList<ModelVisibilityGroup> groups,
        string toggledId,
        bool isChecked,
        IReadOnlyDictionary<string, bool>? current)
    {
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(toggledId);
        var states = new Dictionary<string, bool>(groups.Count, StringComparer.Ordinal);
        ModelVisibilityGroup? toggled = null;
        foreach (var group in groups)
        {
            states[group.Id] = current is not null && current.TryGetValue(group.Id, out var state)
                ? state
                : group.IsEnabled;
            if (string.Equals(group.Id, toggledId, StringComparison.Ordinal))
            {
                toggled = group;
            }
        }

        if (toggled is null)
        {
            return states;
        }

        var setId = toggled.ExclusiveSetId;
        if (isChecked)
        {
            foreach (var sibling in groups)
            {
                if (setId is not null && string.Equals(sibling.ExclusiveSetId, setId, StringComparison.Ordinal))
                {
                    states[sibling.Id] = false;
                }
            }

            states[toggled.Id] = true;
            return states;
        }

        // The source never shows none of such a set, so its last checked choice stays on.
        var keepsTheLastChoice = toggled.ExclusiveSetNeedsOne && setId is not null &&
                                 !groups.Any(sibling =>
                                     !string.Equals(sibling.Id, toggledId, StringComparison.Ordinal) &&
                                     string.Equals(sibling.ExclusiveSetId, setId, StringComparison.Ordinal) &&
                                     states[sibling.Id]);
        states[toggled.Id] = keepsTheLastChoice;
        return states;
    }
}
