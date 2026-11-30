// SPDX-License-Identifier: 0BSD
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>An external GE texture binding for a specific PRIM offset in its owning display list.</summary>
internal sealed record PspGeDrawTexture(PspGeMeshTextureMip Image, int PixelFormat, uint TextureMode,
    Vector4 UvTransform);
