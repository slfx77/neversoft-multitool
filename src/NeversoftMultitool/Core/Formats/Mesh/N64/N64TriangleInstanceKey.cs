namespace NeversoftMultitool.Core.Formats.Mesh.N64;

/// <summary>Identifies one triangle instance: the placing object plus its index within the node.</summary>
internal readonly record struct N64TriangleInstanceKey(int ObjectIndex, int TriangleIndex);
