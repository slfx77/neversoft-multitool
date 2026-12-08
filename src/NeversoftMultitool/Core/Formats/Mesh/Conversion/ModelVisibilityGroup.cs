namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Describes a source-authored geometry choice which can be applied when
///     rebuilding a <see cref="ModelDocument" />. The descriptor is a value
///     snapshot; callers keep their own override dictionary rather than
///     mutating the generated document.
/// </summary>
public sealed record ModelVisibilityGroup
{
    /// <summary>
    ///     Stable identifier used as the key in
    ///     <see cref="MeshImportRequest.VisibilityOverrides" />.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>A concise source-derived name suitable for display.</summary>
    public required string Label { get; init; }

    /// <summary>The visibility state authored for the initial runtime state.</summary>
    public required bool DefaultEnabled { get; init; }

    /// <summary>The state used to generate this document.</summary>
    public required bool IsEnabled { get; init; }

    /// <summary>How the source asset expressed this choice.</summary>
    public required ModelVisibilityGroupSource Source { get; init; }

    /// <summary>
    ///     Source-level detail useful for diagnostics and richer UI text, such
    ///     as a TRG command range or the paired PSX object indices.
    /// </summary>
    public required string SourceReference { get; init; }

    /// <summary>
    ///     Stable identifier shared by choices which cannot be enabled at the
    ///     same time. Null means this Boolean group is independent. The
    ///     default geometry is represented by every choice in a set being off,
    ///     unless <see cref="ExclusiveSetNeedsOne" /> is set.
    /// </summary>
    public string? ExclusiveSetId { get; init; }

    /// <summary>
    ///     True when exactly one choice of this group's exclusive set is on:
    ///     the source never shows none, so turning every choice off is not a
    ///     state and the set's default choice stands in.
    /// </summary>
    public bool ExclusiveSetNeedsOne { get; init; }

    /// <summary>
    ///     The indices into <see cref="ModelDocument.Nodes" /> this group shows, when the document holds the group's
    ///     content whatever its state and the writers leave hidden nodes out
    ///     (<see cref="ModelVisibilityMembership" />). Null means the group is still a parse option: the document
    ///     already holds only the selected state.
    /// </summary>
    public IReadOnlyList<int>? MemberNodeIndices { get; init; }

    /// <summary>
    ///     The <see cref="Id" /> of the group this one sits inside: this group's content is shown only while that
    ///     group is on too. Null for a top-level group.
    /// </summary>
    public string? ParentGroupId { get; init; }

    /// <summary>
    ///     The <see cref="Id" />s of the groups whose shared content this group lists (a cell): its content is shown
    ///     only while every one of those groups is on, as the parse hides an object when any group that holds it is
    ///     off. Member lists stay disjoint, so a node two groups share is listed by their cell alone. Null for a group
    ///     that is not a cell.
    /// </summary>
    public IReadOnlyList<string>? CellGroupIds { get; init; }
}
