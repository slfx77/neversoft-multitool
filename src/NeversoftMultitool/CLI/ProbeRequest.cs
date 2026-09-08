namespace NeversoftMultitool.CLI;

/// <summary>Which pixel of the rendered frame to shoot the diagnostic ray through.</summary>
internal readonly record struct ProbeRequest(int PixelX, int PixelY);
