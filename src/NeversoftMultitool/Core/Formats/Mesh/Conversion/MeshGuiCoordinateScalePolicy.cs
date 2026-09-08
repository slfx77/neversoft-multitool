namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     GUI conversion policy: the scale textbox belongs only to PS2
///     worldzones. It must not leak into another checked entry and silently
///     disable that entry's explicit Xbox/PC/GameCube skin.
/// </summary>
internal static class MeshGuiCoordinateScalePolicy
{
    public static float Resolve(bool isPakWorldzone, float requestedScale)
    {
        return isPakWorldzone ? requestedScale : 1f;
    }
}
