using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>An immutable PNG canvas and camera measured from the exact indexed presented geometry.</summary>
/// <param name="Width">The original aspect-derived width, from one through the selected long edge.</param>
/// <param name="Height">The original aspect-derived height, from one through the selected long edge.</param>
/// <param name="Camera">The shared orthographic frame with the original tight crop and a containing depth interval.</param>
internal sealed record MeshNativePngCapturePlanResult(int Width, int Height, CameraFrame Camera);
