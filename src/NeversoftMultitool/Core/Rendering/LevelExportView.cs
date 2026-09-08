namespace NeversoftMultitool.Core.Rendering;

/// <summary>One named camera direction and the angles that produce it.</summary>
public readonly record struct LevelExportView(string Label, string StemSuffix, float Azimuth, float Elevation);
