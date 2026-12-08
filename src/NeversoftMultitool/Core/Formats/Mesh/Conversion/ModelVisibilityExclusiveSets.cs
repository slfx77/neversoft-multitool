// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     The one rule that decides each visibility group's state inside its exclusive set. The parse
///     (<see cref="PsxVisibilityResolver" />) and the writers' membership (<see cref="ModelVisibilityMembership" />)
///     both call it, so the two cannot disagree.
/// </summary>
/// <remarks>
///     Within an exclusive set a choice the caller turns on wins over a choice that is on only by fallback, and among
///     several the first authored one wins: a malformed or non-UI caller can submit more than one. A set that needs
///     one choice and is left with none gets its default choice, or its first choice when none is a default.
/// </remarks>
internal static class ModelVisibilityExclusiveSets
{
    /// <summary>Decides every group's state, in the groups' authored order.</summary>
    /// <param name="slots">One entry per group, in authored order.</param>
    /// <returns>Each group's state, parallel to <paramref name="slots" />.</returns>
    internal static bool[] Select(IReadOnlyList<Slot> slots)
    {
        ArgumentNullException.ThrowIfNull(slots);
        var enabled = new bool[slots.Count];
        var takenSets = new HashSet<string>(StringComparer.Ordinal);
        TakeChoices(slots, enabled, takenSets, requested: true);
        TakeChoices(slots, enabled, takenSets, requested: false);
        FillNeedsOneSets(slots, enabled, takenSets, defaultsOnly: true);
        FillNeedsOneSets(slots, enabled, takenSets, defaultsOnly: false);
        return enabled;
    }

    private static void TakeChoices(
        IReadOnlyList<Slot> slots,
        bool[] enabled,
        HashSet<string> takenSets,
        bool requested)
    {
        for (var index = 0; index < slots.Count; index++)
        {
            var slot = slots[index];
            if (slot.Requested.HasValue != requested)
            {
                continue;
            }

            var wanted = slot.Requested ?? slot.Fallback;
            enabled[index] = wanted &&
                             (slot.ExclusiveSetId is not { } exclusiveSetId ||
                              takenSets.Add(exclusiveSetId));
        }
    }

    private static void FillNeedsOneSets(
        IReadOnlyList<Slot> slots,
        bool[] enabled,
        HashSet<string> takenSets,
        bool defaultsOnly)
    {
        for (var index = 0; index < slots.Count; index++)
        {
            var slot = slots[index];
            if (slot is { ExclusiveSetNeedsOne: true, ExclusiveSetId: { } exclusiveSetId } &&
                (slot.DefaultEnabled || !defaultsOnly) &&
                takenSets.Add(exclusiveSetId))
            {
                enabled[index] = true;
            }
        }
    }

    /// <summary>One group as the exclusive-set rule sees it.</summary>
    /// <param name="ExclusiveSetId">The set the group belongs to, or null for an independent group.</param>
    /// <param name="ExclusiveSetNeedsOne">Whether the set always shows exactly one choice.</param>
    /// <param name="DefaultEnabled">
    ///     The authored initial state; it picks the stand-in choice of a set that needs one and was left empty.
    /// </param>
    /// <param name="Requested">The state the caller asked for, or null when the caller named no state.</param>
    /// <param name="Fallback">The state used when <paramref name="Requested" /> is null.</param>
    internal readonly record struct Slot(
        string? ExclusiveSetId,
        bool ExclusiveSetNeedsOne,
        bool DefaultEnabled,
        bool? Requested,
        bool Fallback);
}
