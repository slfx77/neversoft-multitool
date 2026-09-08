namespace NeversoftMultitool.Core.Formats.Mesh.N64;

/// <summary>A flagged triangle's per-plane group and its draw rank within that group.</summary>
internal readonly record struct N64CoplanarOverlayAssignment(int GroupId, int DrawRank);
