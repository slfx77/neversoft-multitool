using JetBrains.Annotations;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Builds the document's colour-pulse channel table and resolves which
///     channel (if any) feeds a given face corner.
///     <para>
///         A pulse targets a palette index, but the exported colour depends on
///         the FACE as well: whether it is textured, whether it is
///         semi-transparent, and at which ABR blend rate. The portable keys of
///         an untextured additive or subtractive face move the animation out of
///         RGB and into alpha, exactly as its static <c>COLOR_0</c> stand-in does
///         (<see cref="PsxGeometryHelpers.ApplyPsxUntexturedBlend(int, Vector4)" />),
///         while its packet keys keep the pulse's RGB for the viewer's blend
///         equation (<see cref="PsxUntexturedBlendCarrier" />), as the console
///         does. So a channel is keyed by (pulse x transform class), not by
///         pulse alone — a key that omitted the blend rate would apply a fire's
///         alpha ramp as an opaque surface's RGB ramp, which is silent, wrong,
///         and still looks like a plausible animation.
///     </para>
/// </summary>
public sealed class PsxColourPulseChannels
{
    /// <summary>
    ///     PS1 packet keys are a linear normalization of the 0..255 byte domain and
    ///     the static bake is the engine's integer byte, so a transformed key
    ///     pair (a quarter-rate additive alpha, for one) is reproduced within
    ///     one byte. Portable endpoint transforms can be nonlinear and are not
    ///     the invariant checked here. A genuinely mis-bound packet channel is
    ///     out by 0.1-0.7.
    /// </summary>
    private const float FrameZeroTolerance = 1f / 255f + 1e-3f;

    /// <summary>
    ///     A channel without a PS1 packet (v6) carries its linear portable keys
    ///     as packet keys, and every consumer draws them with a continuous lerp
    ///     of <c>Time / Interval</c>. The corner's static colour is coarser than
    ///     that: the bake writes a whole byte of the display-domain colour table
    ///     (<see cref="PsxColourPulseEvaluator.Evaluate" />) and the writer only
    ///     linearizes it, while the GLB, .blend and native carriers hold the
    ///     linear value finer than a byte. So the drawn frame 0 can be the stored
    ///     colour only to within one byte of the display domain, and the check is
    ///     made there (<see cref="LinearToDisplay(Vector4)" />); 1e-3 more covers
    ///     float noise and the viewer's integer weight. One linear tolerance
    ///     cannot stand for that byte, which is 3e-4 wide near black and 9e-3
    ///     near white: 1e-3 declines pulses that differ only by the byte, and
    ///     1/255 accepts frame-0 jumps of a dozen display bytes near black.
    /// </summary>
    private const float PortableFrameZeroTolerance = 1f / 255f + 1e-3f;

    private readonly List<ModelColourPulseChannel> _channels = [];
    private readonly Dictionary<ChannelKey, int> _index = [];
    private readonly Dictionary<PsxMeshFile, Dictionary<byte, PsxColourPulse>> _pulsesByFile = [];

    /// <summary>The document-scoped table, in channel-index order (index 0 is channel 1).</summary>
    public IReadOnlyList<ModelColourPulseChannel> Channels => _channels;

    public bool HasChannels => _channels.Count > 0;

    internal int Count => _channels.Count;

    /// <summary>
    ///     Restores a writer transaction to an earlier channel count. Pulse
    ///     source caches are immutable lookup data and may remain; only channel
    ///     bindings created after the checkpoint must be removed.
    /// </summary>
    internal void Truncate(int count)
    {
        if (count < 0 || count > _channels.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(count));
        }

        if (count == _channels.Count)
        {
            return;
        }

        _channels.RemoveRange(count, _channels.Count - count);
        foreach (var key in _index
                     .Where(pair => pair.Value > count)
                     .Select(static pair => pair.Key)
                     .ToArray())
        {
            _index.Remove(key);
        }
    }

    /// <summary>
    ///     The 1-based channel for one face corner, or 0 when that corner's
    ///     colour is static.
    /// </summary>
    /// <param name="exportedColor">
    ///     The value in the writer's validation domain: the emitted PS1 packet
    ///     when present, otherwise the portable colour. For an untextured
    ///     semi-transparent face this is the reduced stand-in
    ///     (<see cref="PsxGeometryHelpers.ApplyPsxUntexturedBlend(int, Vector4)" />),
    ///     even when the corner keeps its packet RGB for the viewer. The channel
    ///     is only handed out when its packet-key table reproduces this
    ///     frame-zero value.
    /// </param>
    /// <param name="untexturedStandIn">
    ///     Whether the writer drew this semi-transparent face without a bound
    ///     texture, which is the case when no image resolves for its identifier.
    /// </param>
    public int Resolve(
        PsxMeshFile? file,
        PsxFace face,
        byte paletteIndex,
        bool usesDisplayRgb,
        bool emitPacket,
        bool ps1TexturedModulation,
        bool untexturedStandIn,
        Vector4 exportedColor)
    {
        if (file == null || file.ColourPulses.Count == 0 || !face.IsGouraud)
        {
            return 0;
        }

        var pulses = GetPulseMap(file);
        if (!pulses.TryGetValue(paletteIndex, out var pulse) || pulse.Keys.Length == 0)
        {
            return 0;
        }

        // The writer's own rule for keeping an untextured semi-transparent
        // packet's RGB. The level writer emits the PS1 packet exactly for PS1
        // files, and an engine-lit face never reaches this point, so the light
        // is never baked here.
        var keepsPacketRgb = PsxGeometryHelpers.AuthoredUntexturedBlendRate(
            emitPacket, false, face, file.GouraudPalette) is not null;
        var key = new ChannelKey(
            file,
            paletteIndex,
            usesDisplayRgb,
            emitPacket,
            ps1TexturedModulation,
            untexturedStandIn,
            face.BlendRate,
            keepsPacketRgb);

        if (_index.TryGetValue(key, out var existing))
        {
            return ReproducesExportedColor(_channels[existing - 1], key, exportedColor) ? existing : 0;
        }

        var channel = BuildChannel(pulse, key);
        if (!ReproducesExportedColor(channel, key, exportedColor))
        {
            return 0;
        }

        _channels.Add(channel);
        var oneBased = _channels.Count;
        _index[key] = oneBased;
        return oneBased;
    }

    /// <summary>
    ///     Validate the binding in the emitted packet domain. This catches a
    ///     wrong pulse/context key without assuming that endpoint-transformed
    ///     portable keys commute with a mid-interval nonlinear colour transform.
    ///     A channel without a packet (v6) is validated with the continuous lerp
    ///     its consumers draw (<see cref="EvaluatePortableFrameZero" />), not
    ///     the engine's byte rounding, compared in the display domain within the
    ///     one byte the stored colour can resolve
    ///     (<see cref="PortableFrameZeroTolerance" />). A corner whose value
    ///     cannot be reproduced remains static.
    /// </summary>
    private static bool ReproducesExportedColor(
        ModelColourPulseChannel channel,
        ChannelKey key,
        Vector4 exportedColor)
    {
        if (!key.EmitPacket)
        {
            return IsNear(
                LinearToDisplay(EvaluatePortableFrameZero(channel)),
                LinearToDisplay(exportedColor),
                PortableFrameZeroTolerance);
        }

        var frameZero = EvaluateFrameZero(channel);
        if (!key.KeepsPacketRgb)
        {
            return IsNear(frameZero, exportedColor, FrameZeroTolerance);
        }

        // The writer hands over the reduced stand-in (white or black with
        // alpha max(R, G, B) for rates 1 to 3), which any colour of the same
        // brightness reproduces. So check the stand-in and also the RGB itself
        // against the palette entry the corner stores. A pulse key is opaque
        // (M3d_PreprocessPulsingColours writes R, G and B with a zero top
        // byte), so restoring alpha 1 undoes the carrier's blend weight.
        var packet = frameZero with { W = 1f };
        var standIn = PsxGeometryHelpers.ApplyPsxUntexturedBlend(key.BlendRate, packet);
        return IsNear(standIn, exportedColor, FrameZeroTolerance)
               && key.File.GouraudPalette is { } palette
               && key.PaletteIndex < palette.Length
               && IsNear(packet, palette[key.PaletteIndex], FrameZeroTolerance);
    }

    private static bool IsNear(Vector4 actual, Vector4 expected, float tolerance)
    {
        return Math.Abs(actual.X - expected.X) <= tolerance
               && Math.Abs(actual.Y - expected.Y) <= tolerance
               && Math.Abs(actual.Z - expected.Z) <= tolerance
               && Math.Abs(actual.W - expected.W) <= tolerance;
    }

    /// <summary>
    ///     Frame 0 as a channel without a PS1 packet is drawn: the engine's key
    ///     walk, then a continuous lerp of <c>Time / Interval</c> between the
    ///     linear keys, as the viewer, <see cref="PsxNativeColourPulse" /> and
    ///     the native shader evaluate it. A held pulse (interval 0) shows its
    ///     current key.
    /// </summary>
    private static Vector4 EvaluatePortableFrameZero(ModelColourPulseChannel channel)
    {
        var playhead = PsxColourPulseEvaluator.Locate(
            channel.Intervals, channel.InitialKeyIndex, channel.InitialAccumulator);
        var fraction = playhead.Interval == 0 ? 0f : playhead.Time / (float)playhead.Interval;
        return Vector4.Lerp(
            channel.PacketKeys[playhead.KeyIndex],
            channel.PacketKeys[playhead.NextKeyIndex],
            fraction);
    }

    /// <summary>
    ///     A v6 linear colour back in the display domain its byte came from: the
    ///     sRGB encode that undoes
    ///     <see cref="PsxGeometryHelpers.DisplayRgbToLinear(Vector4, bool)" />
    ///     for a colour outside the PS1 128-neutral modulation, which a corner
    ///     without a packet never uses. Alpha is coverage and stays as it is.
    /// </summary>
    private static Vector4 LinearToDisplay(Vector4 linear)
    {
        return new Vector4(
            LinearToDisplay(linear.X),
            LinearToDisplay(linear.Y),
            LinearToDisplay(linear.Z),
            linear.W);
    }

    private static float LinearToDisplay(float value)
    {
        value = Math.Max(value, 0f);
        return value <= 0.0031308f
            ? value * 12.92f
            : 1.055f * MathF.Pow(value, 1f / 2.4f) - 0.055f;
    }

    /// <summary>
    ///     The packet value before any tick, with the engine's key walk (a
    ///     zero-interval key is passed through) and its integer GTE weight and
    ///     rounding — how the static palette bake evaluates the same playhead.
    /// </summary>
    private static Vector4 EvaluateFrameZero(ModelColourPulseChannel channel)
    {
        var playhead = PsxColourPulseEvaluator.Locate(
            channel.Intervals, channel.InitialKeyIndex, channel.InitialAccumulator);
        return PsxColourPulseEvaluator.InterpolateNormalized(
            channel.PacketKeys[playhead.KeyIndex],
            channel.PacketKeys[playhead.NextKeyIndex],
            playhead.Weight);
    }

    private Dictionary<byte, PsxColourPulse> GetPulseMap(PsxMeshFile file)
    {
        if (_pulsesByFile.TryGetValue(file, out var existing))
        {
            return existing;
        }

        var map = new Dictionary<byte, PsxColourPulse>();
        foreach (var pulse in file.ColourPulses)
        {
            map[pulse.ColourIndex] = pulse;
        }

        _pulsesByFile[file] = map;
        return map;
    }

    /// <summary>
    ///     Runs every endpoint through the same transform helpers the exporters
    ///     use. Packet interpolation remains frame-zero comparable to the native
    ///     byte bake; portable interpolation is intentionally performed after
    ///     endpoint transformation and can differ at a mid-interval playhead.
    /// </summary>
    private static ModelColourPulseChannel BuildChannel(PsxColourPulse pulse, ChannelKey key)
    {
        var packet = new Vector4[pulse.Keys.Length];
        var portable = new Vector4[pulse.Keys.Length];
        var intervals = new byte[pulse.Keys.Length];

        for (var i = 0; i < pulse.Keys.Length; i++)
        {
            var k = pulse.Keys[i];
            intervals[i] = k.Interval;

            // 1. Palette entry, in the same 0..1 domain PsxLibrary stores.
            var palette = new Vector4(k.R / 255f, k.G / 255f, k.B / 255f, 1f);

            // 2. ResolvePaletteColor: textured PS1 primitives modulate around
            //    128, untextured ones use ordinary display RGB.
            var resolved = key.UsesDisplayRgb
                ? palette
                : new Vector4(
                    palette.X * (255f / 128f),
                    palette.Y * (255f / 128f),
                    palette.Z * (255f / 128f),
                    palette.W);

            // 3. The untextured semi-transparent stand-in, which is what moves
            //    the PORTABLE additive/subtractive animation into alpha.
            var blended = key.IsUntexturedSemiTransparent
                ? PsxGeometryHelpers.ApplyPsxUntexturedBlend(key.BlendRate, resolved)
                : resolved;

            // Clamped exactly as the STATIC colour is on its way into the same
            // carrier (PsxOverbrightVertexColor1Texture1 clamps `vertex.Color`).
            // A PS1 textured modulation is relative to a 128-neutral texel, so
            // its linear form legitimately exceeds 1 — items.psx reaches 4.41 —
            // but COLOR_0 is a NORMALIZED unsigned-short attribute, and the
            // consumer that writes an animated key into it scales by 65535
            // without clamping, so anything above 1 wraps to an unrelated
            // colour. Publishing the clamped value keeps an animated frame in
            // the same domain as the frame-0 bake it has to agree with.
            portable[i] = Vector4.Clamp(
                PsxGeometryHelpers.DisplayRgbToLinear(blended, key.Ps1TexturedModulation),
                Vector4.Zero,
                Vector4.One);

            // _PSX_COLOR_0 is written as ModelVertex.PsxGltfPacketColor: the
            // packet RGB for a corner that kept it (the pulse's hue survives
            // into the viewer's blend equation, as it does on the GPU), else
            // "PsxPacketColor ?? Color", so a file that emits no PS1 packet
            // (v6) stores the LINEAR colour there, not the display-domain one.
            // Matching that is what makes frame 0 equal the bake on DC/PC files
            // as well as PS1 ones.
            packet[i] = key.KeepsPacketRgb
                ? PsxUntexturedBlendCarrier.ToViewerPacket(key.BlendRate, resolved)
                : key.EmitPacket
                    ? PsxGeometryHelpers.ToPsxPacketColor(blended, key.Ps1TexturedModulation)
                    : portable[i];
        }

        return new ModelColourPulseChannel(
            packet,
            portable,
            intervals,
            pulse.InitialKeyIndex,
            pulse.InitialTimeAccumulator);
    }

    /// <summary>
    ///     The dedup key. Every field changes the exported colour, so all of them
    ///     have to participate — see the class remarks.
    /// </summary>
    /// <param name="KeepsPacketRgb">
    ///     Whether the corner's viewer packet keeps the untextured
    ///     semi-transparent face's RGB (<see cref="ModelVertex.PsxUntexturedBlendRate" />
    ///     is set), so the packet keys must keep it too.
    /// </param>
    // Generated equality and hashing read every component of this dictionary key.
    [UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.Members)]
    private readonly record struct ChannelKey(
        PsxMeshFile File,
        byte PaletteIndex,
        bool UsesDisplayRgb,
        bool EmitPacket,
        bool Ps1TexturedModulation,
        bool IsUntexturedSemiTransparent,
        int BlendRate,
        bool KeepsPacketRgb);
}
