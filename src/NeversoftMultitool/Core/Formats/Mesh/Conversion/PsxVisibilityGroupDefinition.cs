namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal sealed record PsxVisibilityGroupDefinition(
    string Id,
    string Label,
    bool DefaultEnabled,
    ModelVisibilityGroupSource Source,
    string SourceReference,
    string? ExclusiveSetId,
    IReadOnlySet<int> VisibleWhenEnabledObjectIndices,
    IReadOnlySet<int> VisibleWhenDisabledObjectIndices)
{
    /// <summary>
    ///     True when exactly one choice of the exclusive set is on; see
    ///     <see cref="ModelVisibilityGroup.ExclusiveSetNeedsOne" />.
    /// </summary>
    internal bool ExclusiveSetNeedsOne { get; init; }
}
