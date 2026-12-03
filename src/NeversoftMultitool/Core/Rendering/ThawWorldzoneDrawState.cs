// SPDX-License-Identifier: 0BSD

using System.Runtime.InteropServices;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;

namespace NeversoftMultitool.Core.Rendering;

/// <summary>The effective state of an original prepared draw in both renderers.</summary>
internal readonly record struct ThawWorldzoneDrawState(Ps2GsRenderMetadata Registers,
    bool Textured, bool Blended, bool Gouraud, bool DepthWrite)
{
    internal ulong Tex0 => Registers.Tex0 ?? 0;
    internal ulong Tex1 => Registers.Tex1 ?? 0;
    internal ulong Clamp => Registers.Clamp ?? 0;
    internal ulong Alpha => Registers.Alpha ?? 0;
    internal ulong Test => Registers.Test ?? 0x50000;
    internal ulong Frame => Registers.Frame ?? 0;

    internal ThawWorldzoneFramebufferState MakeFramebuffer() =>
        ThawWorldzoneFramebufferState.FromRegisters(Alpha, Test, Frame, Blended, DepthWrite,
            Registers.Fba ?? 0, Registers.Dimx.HasValue ? Registers.Dthe ?? 0 : 0, Registers.Dimx ?? 0);

    internal static ThawWorldzoneDrawState FromDraw(Ps2WorldzonePreparedDraw draw)
    {
        var state = draw.State;
        var attributes = state.Prmodecont is { } mode && (mode & 1) == 0 ? state.Prmode : state.Prim;
        // A level stream can omit state supplied by the game's render loop.
        var textured = attributes is { } primitive ? (primitive & 16) != 0 :
            draw.Texture is not null || state.Tex0.HasValue || state.TextureChecksum is > 0;
        var blended = attributes is { } blend ? (blend & 64) != 0 : state.Alpha.HasValue;
        return new ThawWorldzoneDrawState(state, textured, blended,
            attributes is not { } shading || (shading & 8) != 0,
            ((state.Zbuf ?? 0) & (1UL << 32)) == 0);
    }

    internal static Ps2WorldzoneVertexColour ResolveTint(Ps2WorldzonePreparedDraw draw, uint? skyColour) =>
        (skyColour ?? draw.SectorColour) is { } rgb
            ? Ps2WorldzoneVertexColour.FromSector(rgb)
            : Ps2WorldzoneVertexColour.FromNode((draw.NodeFlags & 16) != 0 ? draw.NodeColour : 0x80808080u,
                draw.Billboard is { HasRetailDispatch: true });
}

/// <summary>Six framebuffer words followed by eight texture and shading words for each original draw.</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct ThawWorldzoneGpuDraw(ThawWorldzoneFramebufferState Framebuffer,
    uint Tex0High, uint Tex1Low, uint Tex1High, uint ClampLow, uint ClampHigh,
    uint TextureOffset, uint FogRgb, uint ShadingFlags)
{
    internal static ThawWorldzoneGpuDraw Create(ThawWorldzoneDrawState state, uint textureOffset, uint? fog)
    {
        var framebuffer = state.MakeFramebuffer();
        var flags = (state.Textured ? 1u : 0u) | (fog.HasValue ? 2u : 0u);
        return new ThawWorldzoneGpuDraw(framebuffer, (uint)(state.Tex0 >> 32), unchecked((uint)state.Tex1),
            (uint)(state.Tex1 >> 32), unchecked((uint)state.Clamp), (uint)(state.Clamp >> 32),
            textureOffset, fog.GetValueOrDefault(), flags);
    }
}
