// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Tests.Core.Rendering;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     Checks the colour-pulse keys of untextured semi-transparent PS1 faces. M3d_PreprocessPulsingColours writes a
///     pulse's R, G and B into the RGBs table and M3dAsm_ProcessPolys hands that colour to the GPU unchanged, so the
///     viewer packet keys keep the hue and the blend equation does the rest; the portable keys keep the reduced
///     stand-in. Frame 0 of a pulse must be the picture of a corner that stores the same colour and does not pulse.
///     A PS1 packet channel is checked with the engine's byte rounding; a v6 channel, which has no packet, with the
///     display-domain lerp its consumers draw (Spider-Man PC lerps the key bytes, SpideyPC.exe 0x00476790), within
///     the one display-domain byte its stored colour can resolve.
/// </summary>
public sealed class PsxColourPulseChannelsTests
{
    private const byte PulsedIndex = 1;
    private const float Tolerance = 1e-6f;

    private static readonly PsxColourPulseKey Red = new(255, 0, 0, 4);
    private static readonly PsxColourPulseKey Blue = new(0, 0, 255, 4);

    // A three-frame interval: accumulator 1 gives IR0 = 1365, so blue floors to byte 84 where the lerp draws 85.
    private static readonly PsxColourPulseKey ThirdRed = new(255, 0, 0, 3);
    private static readonly PsxColourPulseKey ThirdBlue = new(0, 0, 255, 3);

    // Ten bytes apart on each channel: at IR0 = 1365 the bake is (196, 163, 116), under a byte below the
    // continuous (196.67, 163.33, 116.67), and the gamma curve adds little over so short a step.
    private static readonly PsxColourPulseKey NarrowFrom = new(200, 160, 120, 3);
    private static readonly PsxColourPulseKey NarrowTo = new(190, 170, 110, 3);

    /// <summary>A red-to-blue pulse keeps red and blue at every rate; only the carrier alpha differs.</summary>
    [Theory]
    [InlineData(0, 0.5f)]
    [InlineData(1, 1f)]
    [InlineData(2, 0f)]
    [InlineData(3, 0.25f)]
    public void RedToBluePulse_KeepsRedAndBlueInThePacketKeys(int blendRate, float carrierAlpha)
    {
        var file = PulsedFile([Red, Blue]);
        var stored = file.GouraudPalette![PulsedIndex];
        var channels = new PsxColourPulseChannels();

        Assert.Equal(1, Resolve(channels, file, UntexturedFace(blendRate)));

        var channel = Assert.Single(channels.Channels);
        Assert.Equal(new Vector4(1f, 0f, 0f, carrierAlpha), channel.PacketKeys[0]);
        Assert.Equal(new Vector4(0f, 0f, 1f, carrierAlpha), channel.PacketKeys[1]);
        Assert.Equal(StaticCorner(stored, blendRate).PsxGltfPacketColor, FrameZero(channel));
        Assert.Equal(PortableStandIn(blendRate, stored), channel.PortableKeys[0]);
        Assert.Equal(PortableStandIn(blendRate, new Vector4(0f, 0f, 1f, 1f)), channel.PortableKeys[1]);
    }

    /// <summary>
    ///     A pulse that starts inside an interval validates against the colour the bake stored. A key table of
    ///     stand-ins could not: interpolating max(R, G, B) is not max(R, G, B) of the interpolation.
    /// </summary>
    [Fact]
    public void MidIntervalStart_ValidatesAndKeepsTheHue()
    {
        // Accumulator 1 of 4 gives IR0 = 1024: red 255 + floor(-63.75) = 191, blue floor(63.75) = 63.
        var file = PulsedFile([Red, Blue], accumulator: 1);
        var stored = file.GouraudPalette![PulsedIndex];
        Assert.Equal(new Vector4(191f / 255f, 0f, 63f / 255f, 1f), stored);
        var channels = new PsxColourPulseChannels();

        Assert.Equal(1, Resolve(channels, file, UntexturedFace(1)));

        var frameZero = FrameZero(Assert.Single(channels.Channels));
        AssertNear(new Vector4(191f / 255f, 0f, 63f / 255f, 1f), frameZero);
        AssertNear(StaticCorner(stored, 1).PsxGltfPacketColor, frameZero);
    }

    /// <summary>
    ///     Green is as bright as red, so the reduced stand-ins agree; only the hue shows that the pulse is not the
    ///     colour the corner stores, and the corner stays static.
    /// </summary>
    [Fact]
    public void StoredColourOfAnotherHue_IsDeclined()
    {
        var file = PulsedFile([Red, Blue], stored: new Vector4(0f, 1f, 0f, 1f));
        var channels = new PsxColourPulseChannels();

        Assert.Equal(0, Resolve(channels, file, UntexturedFace(1)));
        Assert.False(channels.HasChannels);
    }

    /// <summary>
    ///     A face whose fourth RGBs index is past the palette has no supported packet, so the writer keeps its
    ///     stand-in packet; its channel keeps stand-in keys and does not share the hue-keeping channel.
    /// </summary>
    [Fact]
    public void FaceWithoutASupportedPacket_KeepsStandInKeysOnItsOwnChannel()
    {
        var file = PulsedFile([Red, Blue]);
        var unsupported = UntexturedFace(1, fourthIndex: 200);
        var channels = new PsxColourPulseChannels();
        Assert.Null(PsxGeometryHelpers.AuthoredUntexturedBlendRate(true, false, unsupported, file.GouraudPalette));

        Assert.Equal(1, Resolve(channels, file, UntexturedFace(1)));
        Assert.Equal(2, Resolve(channels, file, unsupported));

        var standIn = PsxGeometryHelpers.ApplyPsxUntexturedBlend(1, file.GouraudPalette![PulsedIndex]);
        var staticCorner = new ModelVertex(Vector3.Zero, Vector3.UnitZ, Vector4.One, Vector2.Zero)
        {
            PsxPacketColor = standIn
        };
        Assert.Equal(standIn, channels.Channels[1].PacketKeys[0]);
        Assert.Equal(staticCorner.PsxGltfPacketColor, FrameZero(channels.Channels[1]));
    }

    /// <summary>
    ///     M3d_PreprocessPulsingColours advances while t &gt;= Interval[current], so a zero-interval first key is
    ///     passed through at frame 0 and the corner shows the key after it.
    /// </summary>
    [Fact]
    public void ZeroIntervalFirstKey_IsPassedThroughAtFrameZero()
    {
        var file = PulsedFile([new PsxColourPulseKey(0, 255, 0, 0), Red, Blue]);
        Assert.Equal(new Vector4(1f, 0f, 0f, 1f), file.GouraudPalette![PulsedIndex]);
        var channels = new PsxColourPulseChannels();

        Assert.Equal(1, Resolve(channels, file, UntexturedFace(1)));

        var channel = Assert.Single(channels.Channels);
        var playhead = PsxColourPulseEvaluator.Locate(
            channel.Intervals, channel.InitialKeyIndex, channel.InitialAccumulator);
        Assert.Equal(1, playhead.KeyIndex);
        Assert.Equal(new Vector4(1f, 0f, 0f, 1f), FrameZero(channel));
    }

    /// <summary>
    ///     A v6 file emits no packet, so its packet keys are the linear portable keys, and every consumer draws them
    ///     in the display domain with a continuous lerp of Time / Interval. The corner stores the engine's byte
    ///     bake, linearized. Here that byte is under one display byte from the drawn lerp but more than 1e-3 from it
    ///     in linear values, which used to leave the corner static; the pulse binds.
    /// </summary>
    [Fact]
    public void V6MidIntervalStart_BindsWhenTheStoredByteIsWithinOneByteOfTheDrawnLerp()
    {
        var file = PulsedFile([NarrowFrom, NarrowTo], accumulator: 1, version: 6);
        var stored = file.GouraudPalette![PulsedIndex];
        Assert.Equal(new Vector4(196f / 255f, 163f / 255f, 116f / 255f, 1f), stored);
        var exported = Linear(stored);
        var drawn = ByteLerp(NarrowFrom, NarrowTo, 1f / 3f);
        Assert.True(MaxComponentGap(exported, drawn) > 2e-3f);
        Assert.True(MaxComponentGap(Display(exported), Display(drawn)) < 1f / 255f);
        var channels = new PsxColourPulseChannels();

        Assert.Equal(1, ResolveOpaque(channels, file, emitPacket: false, exported));

        var channel = Assert.Single(channels.Channels);
        Assert.True(channel.PortableDisplayInterpolation);
        Assert.True(channel.PacketKeys.SequenceEqual(channel.PortableKeys));
        AssertNear(drawn, DrawnFrameZero(channel), 1e-5f);
    }

    /// <summary>
    ///     Spider-Man PC lerps the key bytes to (170, 0, 85) at a third of the way from red to blue; the engine's
    ///     integer weight bakes (170, 0, 84). The consumers draw the byte lerp, so a corner storing either binds:
    ///     the colour the game computes and the byte below it. (Lerping the linear keys instead drew frame 0 about
    ///     43 and 72 display bytes brighter and left the corner static.)
    /// </summary>
    [Theory]
    [InlineData(84)]
    [InlineData(85)]
    public void V6StoredByte_BindsAtTheGamesByteLerp(byte storedBlue)
    {
        var stored = new Vector4(170f / 255f, 0f, storedBlue / 255f, 1f);
        var file = PulsedFile([ThirdRed, ThirdBlue], accumulator: 1, stored: stored, version: 6);
        Assert.Equal(new Vector3(170f, 0f, 84f), PsxColourPulseEvaluator.Evaluate([ThirdRed, ThirdBlue], 0, 1));
        var exported = Linear(stored);
        var drawn = ByteLerp(ThirdRed, ThirdBlue, 1f / 3f);
        Assert.True(MaxComponentGap(Display(drawn), new Vector4(170f / 255f, 0f, 85f / 255f, 1f)) < 1e-5f);
        var channels = new PsxColourPulseChannels();

        Assert.Equal(1, ResolveOpaque(channels, file, emitPacket: false, exported));

        AssertNear(drawn, DrawnFrameZero(Assert.Single(channels.Channels)), 1e-5f);
    }

    /// <summary>
    ///     A corner whose stored byte is two display bytes from the byte lerp is not the colour this pulse shows at
    ///     frame 0, and it stays static.
    /// </summary>
    [Fact]
    public void V6StoredByte_IsDeclinedWhenMoreThanOneDisplayByteFromTheByteLerp()
    {
        var stored = new Vector4(170f / 255f, 0f, 87f / 255f, 1f);
        var file = PulsedFile([ThirdRed, ThirdBlue], accumulator: 1, stored: stored, version: 6);
        var exported = Linear(stored);
        Assert.True(MaxComponentGap(Display(exported), Display(ByteLerp(ThirdRed, ThirdBlue, 1f / 3f))) > 1.9f / 255f);
        var channels = new PsxColourPulseChannels();

        Assert.Equal(0, ResolveOpaque(channels, file, emitPacket: false, exported));
        Assert.False(channels.HasChannels);
    }

    /// <summary>
    ///     A PS1 packet channel keeps the engine's byte rounding in the packet domain, untouched by the v6 rule: the
    ///     stored packet is the byte bake, one byte below the continuous lerp, and the channel binds; a packet two
    ///     bytes off does not.
    /// </summary>
    [Fact]
    public void Ps1OpaquePacket_StillValidatesWithTheByteRounding()
    {
        var file = PulsedFile([ThirdRed, ThirdBlue], accumulator: 1);
        var stored = file.GouraudPalette![PulsedIndex];
        Assert.Equal(new Vector4(170f / 255f, 0f, 84f / 255f, 1f), stored);
        var channels = new PsxColourPulseChannels();

        Assert.Equal(1, ResolveOpaque(channels, file, emitPacket: true, stored));

        var channel = Assert.Single(channels.Channels);
        Assert.False(channel.PortableDisplayInterpolation);
        AssertNear(stored, FrameZero(channel));
        Assert.True(MaxComponentGap(stored, ContinuousPacketLerp(channel)) > 2e-3f);
        var twoBytesOff = stored + new Vector4(0f, 0f, 2f / 255f, 0f);
        Assert.Equal(0, ResolveOpaque(new PsxColourPulseChannels(), file, emitPacket: true, twoBytesOff));
    }

    /// <summary>
    ///     With the carrier alpha, each viewer equation (mesh-viewer.html: source-alpha blending for ABR 0, additive
    ///     for ABR 1 and 3, reverse subtract for untextured ABR 2) is the PS1 GPU equation for that rate.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void ViewerBlendWithTheCarrierAlpha_IsTheGpuEquation(int blendRate)
    {
        var background = new Vector3(0.5f, 0.45f, 0.75f);
        var front = new Vector3(0.2f, 0.4f, 0.1f);
        var packet = PsxUntexturedBlendCarrier.ToViewerPacket(blendRate, new Vector4(front, 1f));
        var rgb = new Vector3(packet.X, packet.Y, packet.Z);
        var alpha = packet.W;

        var viewer = blendRate switch
        {
            0 => rgb * alpha + background * (1f - alpha),
            2 => background * (1f - alpha) - rgb,
            _ => background + rgb * alpha
        };
        var gpu = blendRate switch
        {
            0 => background * 0.5f + front * 0.5f,
            1 => background + front,
            2 => background - front,
            _ => background + front * 0.25f
        };

        Assert.True(Vector3.Distance(gpu, viewer) < Tolerance, $"ABR {blendRate}: viewer {viewer}, GPU {gpu}");
    }

    /// <summary>The black stand-in still darkens by its alpha under the reverse-subtract equation, as before.</summary>
    [Fact]
    public void SubtractiveStandIn_DrawsAsBefore()
    {
        var background = new Vector3(0.5f, 0.45f, 0.75f);
        var standIn = PsxGeometryHelpers.ApplyPsxUntexturedBlend(2, new Vector4(0.2f, 0.4f, 0.1f, 1f));
        var rgb = new Vector3(standIn.X, standIn.Y, standIn.Z);

        var reverseSubtract = background * (1f - standIn.W) - rgb;
        var sourceAlpha = rgb * standIn.W + background * (1f - standIn.W);

        Assert.Equal(sourceAlpha, reverseSubtract);
    }

    /// <summary>The viewer walks keys and weights them like the engine and the C# evaluator.</summary>
    [Fact]
    public void Viewer_WalksKeysWithTheEngineRule()
    {
        var sample = ViewerFunction("psxColourPulseSample");
        var interpolate = ViewerFunction("psxPulseInterpolate");

        Assert.Contains("if (time < interval) break;", sample);
        Assert.Contains("Math.floor(time * PSX_PULSE_WEIGHT_ONE / interval)", sample);
        Assert.Contains("Math.floor(wholeBytes * weight / PSX_PULSE_WEIGHT_ONE)", interpolate);
    }

    /// <summary>Untextured ABR 2 materials draw B·(1 - a) - F; textured ones keep their texels opaque.</summary>
    [Fact]
    public void Viewer_SubtractsTheHueOfUntexturedAbr2Faces()
    {
        var viewer = ReadViewer();
        var gate = viewer.IndexOf(
            "PSX_UNTEXTURED_SUBTRACTIVE.test(material.name || '') && !material.map",
            StringComparison.Ordinal);
        Assert.True(gate > 0, "The untextured ABR 2 material branch was not found.");

        var branch = viewer.Substring(gate, Math.Min(600, viewer.Length - gate));
        Assert.Contains("material.blendEquation = THREE.ReverseSubtractEquation", branch);
        Assert.Contains("material.blendSrc = THREE.OneFactor", branch);
        Assert.Contains("material.blendDst = THREE.OneMinusSrcAlphaFactor", branch);
    }

    private static PsxMeshFile PulsedFile(
        PsxColourPulseKey[] keys,
        byte accumulator = 0,
        Vector4? stored = null,
        ushort version = 4)
    {
        // The reader bakes the serialized playhead into the palette, as the game writes it into pColourTable.
        var frameZero = PsxColourPulseEvaluator.Evaluate(keys, 0, accumulator);
        var palette = stored ?? new Vector4(frameZero.X / 255f, frameZero.Y / 255f, frameZero.Z / 255f, 1f);
        return new PsxMeshFile
        {
            Version = version,
            Objects = [],
            Meshes = [],
            MeshNameHashes = [],
            TextureHashes = [],
            GouraudPalette = [new Vector4(0f, 0f, 0f, 1f), palette],
            ColourPulses =
            [
                new PsxColourPulse
                {
                    ColourIndex = PulsedIndex,
                    InitialKeyIndex = 0,
                    InitialTimeAccumulator = accumulator,
                    Keys = keys
                }
            ]
        };
    }

    /// <summary>An untextured semi-transparent Gouraud quad whose first three corners use the pulsed entry.</summary>
    private static PsxFace UntexturedFace(int blendRate, byte fourthIndex = PulsedIndex)
    {
        return new PsxFace
        {
            Flags = (ushort)(PsxFaceFlags.Gouraud | PsxFaceFlags.SemiTransparent | (blendRate << 7)),
            IsQuad = true,
            IsGouraud = true,
            IsSemiTransparent = true,
            R = PulsedIndex,
            G = PulsedIndex,
            B = PulsedIndex,
            Mode = fourthIndex
        };
    }

    /// <summary>
    ///     Resolves the first corner as the level writer does for an untextured PS1 face: display RGB, a PS1 packet,
    ///     no 128-neutral modulation, and the reduced stand-in of the stored colour as the validation value.
    /// </summary>
    private static int Resolve(PsxColourPulseChannels channels, PsxMeshFile file, PsxFace face)
    {
        var exported = PsxGeometryHelpers.ApplyPsxUntexturedBlend(face.BlendRate, file.GouraudPalette![PulsedIndex]);
        return channels.Resolve(
            file, face, PulsedIndex, usesDisplayRgb: true, emitPacket: true, ps1TexturedModulation: false,
            untexturedStandIn: true, exportedColor: exported);
    }

    /// <summary>An opaque untextured Gouraud quad whose four corners use the pulsed entry.</summary>
    private static PsxFace OpaqueFace()
    {
        return new PsxFace
        {
            Flags = PsxFaceFlags.Gouraud,
            IsQuad = true,
            IsGouraud = true,
            R = PulsedIndex,
            G = PulsedIndex,
            B = PulsedIndex,
            Mode = PulsedIndex
        };
    }

    /// <summary>
    ///     Resolves the first corner of <see cref="OpaqueFace" /> as the level writer does: display RGB, no
    ///     128-neutral modulation, no stand-in, and a PS1 packet only when <paramref name="emitPacket" /> is set.
    /// </summary>
    private static int ResolveOpaque(
        PsxColourPulseChannels channels,
        PsxMeshFile file,
        bool emitPacket,
        Vector4 exported)
    {
        return channels.Resolve(
            file, OpaqueFace(), PulsedIndex, usesDisplayRgb: true, emitPacket: emitPacket,
            ps1TexturedModulation: false, untexturedStandIn: false, exportedColor: exported);
    }

    /// <summary>
    ///     The game's colour <paramref name="amount" /> of the way between two keys before its gamma table: a lerp
    ///     of the key bytes (continuous here), linearized as the writer linearizes a stored byte.
    /// </summary>
    private static Vector4 ByteLerp(PsxColourPulseKey from, PsxColourPulseKey to, float amount)
    {
        var bytes = new Vector4(
            from.R + (to.R - from.R) * amount,
            from.G + (to.G - from.G) * amount,
            from.B + (to.B - from.B) * amount,
            255f);
        return Linear(bytes / 255f);
    }

    /// <summary>
    ///     The linear colour the level writer exports for a v6 corner whose palette entry is
    ///     <paramref name="display" />.
    /// </summary>
    private static Vector4 Linear(Vector4 display)
    {
        return PsxGeometryHelpers.DisplayRgbToLinear(display);
    }

    /// <summary>A linear colour back in the display domain (the sRGB encode); alpha stays as it is.</summary>
    private static Vector4 Display(Vector4 linear)
    {
        return new Vector4(DisplayChannel(linear.X), DisplayChannel(linear.Y), DisplayChannel(linear.Z), linear.W);
    }

    private static float DisplayChannel(float value)
    {
        return value <= 0.0031308f ? value * 12.92f : 1.055f * MathF.Pow(value, 1f / 2.4f) - 0.055f;
    }

    /// <summary>
    ///     The frame 0 a v6 consumer draws: the engine's key walk, then the portable keys encoded back to display
    ///     colours, a continuous lerp of Time / Interval there, and the result linearized.
    /// </summary>
    private static Vector4 DrawnFrameZero(ModelColourPulseChannel channel)
    {
        var playhead = PsxColourPulseEvaluator.Locate(
            channel.Intervals, channel.InitialKeyIndex, channel.InitialAccumulator);
        var fraction = playhead.Interval == 0 ? 0f : playhead.Time / (float)playhead.Interval;
        return Linear(Vector4.Lerp(
            Display(channel.PortableKeys[playhead.KeyIndex]),
            Display(channel.PortableKeys[playhead.NextKeyIndex]),
            fraction));
    }

    /// <summary>A continuous lerp of Time / Interval between the packet keys, without the engine's byte rounding.</summary>
    private static Vector4 ContinuousPacketLerp(ModelColourPulseChannel channel)
    {
        var playhead = PsxColourPulseEvaluator.Locate(
            channel.Intervals, channel.InitialKeyIndex, channel.InitialAccumulator);
        var fraction = playhead.Interval == 0 ? 0f : playhead.Time / (float)playhead.Interval;
        return Vector4.Lerp(
            channel.PacketKeys[playhead.KeyIndex],
            channel.PacketKeys[playhead.NextKeyIndex],
            fraction);
    }

    private static float MaxComponentGap(Vector4 a, Vector4 b)
    {
        var gap = Vector4.Abs(a - b);
        return MathF.Max(MathF.Max(gap.X, gap.Y), MathF.Max(gap.Z, gap.W));
    }

    private static ModelVertex StaticCorner(Vector4 packet, int blendRate)
    {
        return new ModelVertex(Vector3.Zero, Vector3.UnitZ, Vector4.One, Vector2.Zero)
        {
            PsxPacketColor = packet,
            PsxUntexturedBlendRate = (byte)blendRate
        };
    }

    private static Vector4 PortableStandIn(int blendRate, Vector4 colour)
    {
        return Vector4.Clamp(
            PsxGeometryHelpers.DisplayRgbToLinear(PsxGeometryHelpers.ApplyPsxUntexturedBlend(blendRate, colour)),
            Vector4.Zero,
            Vector4.One);
    }

    /// <summary>The viewer's frame 0: the engine's key walk and integer weight applied to the packet keys.</summary>
    private static Vector4 FrameZero(ModelColourPulseChannel channel)
    {
        var playhead = PsxColourPulseEvaluator.Locate(
            channel.Intervals, channel.InitialKeyIndex, channel.InitialAccumulator);
        return PsxColourPulseEvaluator.InterpolateNormalized(
            channel.PacketKeys[playhead.KeyIndex],
            channel.PacketKeys[playhead.NextKeyIndex],
            playhead.Weight);
    }

    private static void AssertNear(Vector4 expected, Vector4 actual, float tolerance = Tolerance)
    {
        Assert.True(
            Vector4.Distance(expected, actual) < tolerance,
            $"Expected {expected}, got {actual}.");
    }

    private static string ReadViewer()
    {
        return File.ReadAllText(
            Path.Combine(ViewerNodeHarness.FindRoot(), "src", "NeversoftMultitool", "Assets", "mesh-viewer.html"));
    }

    private static string ViewerFunction(string name)
    {
        var viewer = ReadViewer();
        var start = viewer.IndexOf("function " + name + "(", StringComparison.Ordinal);
        Assert.True(start >= 0, $"function {name} was not found.");
        var end = viewer.IndexOf("\n    }", start, StringComparison.Ordinal);
        Assert.True(end > start, $"The end of function {name} was not found.");
        return viewer[start..end];
    }
}
