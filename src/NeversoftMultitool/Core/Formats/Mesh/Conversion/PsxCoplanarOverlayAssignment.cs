namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     A detected overlay face's per-plane group id plus its draw rank within
///     the group (1 = the first-painted overlay layer; a face stacks one rank
///     above the highest-ranked flagged face it overlaps). The writer emits one
///     mesh per (group, rank) so mutually overlapping overlays get distinct
///     DrawIndex values and stacked separation offsets.
/// </summary>
internal readonly record struct PsxCoplanarOverlayAssignment(int GroupId, int DrawRank);
