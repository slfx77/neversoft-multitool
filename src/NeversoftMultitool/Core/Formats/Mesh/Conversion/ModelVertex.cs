using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

public readonly record struct ModelVertex(
    Vector3 Position,
    Vector3 Normal,
    Vector4 Color,
    Vector2 TexCoord)
{
    /// <summary>
    /// Gets the owning PSX v6 mesh's source lighting mode for this emitted corner.
    /// Null means the source mode was not attributed, including other formats and generated geometry.
    /// This is independent of the portable color, material and attachment-normal source.
    /// </summary>
    internal bool? PsxDynamicLighting { get; init; }

    /// <summary>
    ///     Optional raw PS1 GPU packet colour, normalized from byte RGB to
    ///     0..1 without a transfer-function conversion. <see cref="Color" />
    ///     remains the linear, portable glTF fallback; the live viewer uses
    ///     this value to reproduce display-domain Gouraud interpolation and
    ///     128-neutral texture modulation.
    /// </summary>
    public Vector4? PsxPacketColor { get; init; }

    /// <summary>
    /// Original PS1 ABR selector when the untextured packet color is retained before
    /// conversion to a portable alpha blend. Null for corners without that original state.
    /// </summary>
    public byte? PsxUntexturedBlendRate { get; init; }

    /// <summary>
    ///     The value written to the GLB's <c>_PSX_COLOR_0</c>. A corner that retained its untextured
    ///     semi-transparent packet keeps the packet RGB, so the viewer's blend equation adds or subtracts the hue
    ///     the console does (<see cref="PsxUntexturedBlendCarrier" />); <see cref="Color" /> keeps the portable
    ///     stand-in. A pulsed corner's packet keys use the same form, so frame 0 of the pulse is this value.
    /// </summary>
    internal Vector4 PsxGltfPacketColor => PsxPacketColor is { } packet && PsxUntexturedBlendRate is { } rate
        ? PsxUntexturedBlendCarrier.ToViewerPacket(rate, packet)
        : PsxPacketColor ?? Color;

    /// <summary>
    ///     Per-primitive PS1 colour flags transported with
    ///     <see cref="PsxPacketColor" />. X marks authored textured geometry,
    ///     Y marks Gouraud shading, and Z marks packet data as valid. The zero
    ///     default deliberately keeps synthetic and non-PS1 vertices on the
    ///     portable <see cref="Color" /> path.
    /// </summary>
    public Vector3 PsxPrimitiveFlags { get; init; }

    /// <summary>
    ///     Optional PS1 UV-scroll/sine parameters. <see cref="TexCoord" /> is
    ///     always the portable frame-zero fallback used by consumers that do
    ///     not understand this application-specific animation metadata.
    /// </summary>
    public ModelTextureWibble? TextureWibble { get; init; }

    /// <summary>
    ///     1-based index into the document's colour-pulse channel table, or 0
    ///     when this corner's colour is static. <see cref="Color" /> and
    ///     <see cref="PsxPacketColor" /> always hold the frame-zero value, so a
    ///     consumer that ignores this renders exactly what it renders today.
    ///     At the GLB boundary the channel uses <c>COLOR_1.W</c>: zero is
    ///     static and the 1-based channel is encoded as one of the exact
    ///     byte-code values n/255. The RGB lanes independently preserve the
    ///     textured, Gouraud, and packet-valid flags.
    /// </summary>
    public int ColourPulseChannel { get; init; }

    /// <summary>
    ///     The pulse that rewrites this engine-lit corner's colour-table entry, and the light the engine stored for its
    ///     normal, or null. The game multiplies the pulsed entry by that light every frame, so the PS1 packet route
    ///     pulses the corner through it (<see cref="PsxPacketPulseClock.Lit" />). <see cref="ColourPulseChannel" />
    ///     stays 0 for such a corner, because the GLB and .blend channel tables carry no light, so those writers keep
    ///     the frame-zero colour they always wrote.
    /// </summary>
    internal PsxLitColourPulse? PsxLitPulse { get; init; }
}
