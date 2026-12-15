using JetBrains.Annotations;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;

/// <summary>
///     Per-mesh attribute flags from THUG source mesh.h.
/// </summary>
[Flags]
public enum Ps2MeshFlags : uint
{
    Texture = 1 << 0,
    Colours = 1 << 1,
    Normals = 1 << 2,
    // Preserved when the stored mesh flag word is cast to Ps2MeshFlags.
    [UsedImplicitly(ImplicitUseKindFlags.Access)]
    St16 = 1 << 3,
    Skinned = 1 << 4,

    /// <summary>The colours a player picks do not reach this mesh.</summary>
    ColorLocked = 1 << 18
}
