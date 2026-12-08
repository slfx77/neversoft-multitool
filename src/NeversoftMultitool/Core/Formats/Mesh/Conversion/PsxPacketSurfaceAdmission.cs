// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Core.Settings;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Decides whether the PS1 packet route can draw a v3 or v4 document's colour pulses and texture wibbles as its
///     build runs them, and builds the table and corner streams it draws them from.
/// </summary>
/// <remarks>
///     <para>
///         The build must be one whose variant is known (<see cref="PsxEngineProfile.SurfaceEffectVariant" />), and
///         each kind of effect each drawn file holds one the build is known to run on that file's region, or known never
///         to run on it (<see cref="PsxSurfaceEffectRegions" />): a level's geometry, object bank, items and traffic are
///         decided apart (<see cref="PsxSurfaceEffectLoads" />). Otherwise the surfaces are not understood and the
///         reason says which part was not read.
///     </para>
///     <para>
///         A kind that never runs shows the file's stored state in the game. Wibbles that never run are drawn still at
///         the parsed coordinates, which are the stored ones when every textured wibbled face stored its record's base
///         texels as its own (<see cref="PsxFace.StoredCoordinatesMatchWibbleBase" />); their corners get no wibble
///         record, and the checks below are not made for them. Pulses that never run are refused, as the parse bakes
///         each pulse's serialized state over the stored colour table. A file on which nothing then animates (Spider-Man
///         final's expscorp) is admitted without a table and drawn still.
///     </para>
///     <para>
///         Each corner is checked against what it stores, as the writer checks its own channels: a pulsed corner's
///         packet colour must be its pulse's colour at the serialized state (through its stored light for an
///         engine-lit corner), and a wibbled corner's texture coordinate must be its record's base texel. A wibble
///         needs a face drawn through a texture window over a repeating texture of 8 to 256 texels a side, as the
///         routine writes raw texels the window then wraps. A wibble on an untextured face changes nothing that is
///         drawn and is not carried.
///     </para>
///     <para>
///         An engine-lit pulsed corner is drawn only where the executable's lit helper was read
///         (<see cref="PsxSurfaceEffectProfile.LightsColourTableEntries" />), and a build without the 16-step cap is
///         refused a wibbled face whose tile wrap could loop for good (<see cref="PsxTextureWibbleClock.MayNeverSettle" />),
///         where the game would hang.
///     </para>
/// </remarks>
internal static class PsxPacketSurfaceAdmission
{
    /// <summary>How far a stored packet colour may sit from the pulse's colour: one byte, and float noise.</summary>
    private const float FrameZeroTolerance = 1f / 255f + 1e-3f;

    /// <summary>How far a stored texture coordinate may sit from its base texel's centre.</summary>
    private const float CoordinateTolerance = 1e-6f;

    /// <summary>How far a normalized packet key may sit from a whole colour-table byte.</summary>
    private const double WholeByteTolerance = 1e-3;

    /// <summary>The most bytes the route uploads per frame for the animated primitives' corners.</summary>
    private const long MaximumFrameBytes = 16L * 1024 * 1024;

    /// <summary>Admits the surfaces of a document the packet route is about to adapt.</summary>
    /// <param name="source">The parser's document.</param>
    /// <param name="revision">The packet revision being adapted, or 6.</param>
    /// <param name="stillFrame">Whether one picture is asked for, which keeps every surface at its stored state.</param>
    /// <param name="surfaces">The table and streams of an interactive view, or null when nothing moves or for a still.</param>
    /// <param name="keepsSurfaces">Whether the scene may keep its pulse and wibble data, as stored or to animate.</param>
    /// <param name="reason">Why an interactive view cannot draw the surfaces, or null.</param>
    /// <param name="token">Cancels between primitives and corners.</param>
    /// <returns>False only when an interactive packet view's surfaces are not understood.</returns>
    internal static bool TryAdmit(ModelDocument source, ushort revision, bool stillFrame,
        out PsxPacketSurfaceEffects? surfaces, out bool keepsSurfaces, out string? reason, CancellationToken token)
    {
        surfaces = null;
        reason = null;
        keepsSurfaces = stillFrame;
        if (revision == 6 || stillFrame || source.NativeSource is not PsxNativeSource native || native.File.Version != revision)
        {
            return true;
        }

        keepsSurfaces = TryRead(source, native, out surfaces, out reason, token);
        return keepsSurfaces;
    }

    /// <summary>Reads the surfaces of a document the packet route is about to adapt for an interactive view.</summary>
    /// <param name="source">The parser's document.</param>
    /// <param name="native">Its PS1 source.</param>
    /// <param name="effects">The table and streams, or null when nothing on the document moves.</param>
    /// <param name="reason">Why the surfaces cannot be drawn, or null.</param>
    /// <param name="token">Cancels between primitives and corners.</param>
    /// <returns>
    ///     Whether every pulse and wibble of the document can be drawn as the build runs it, or still where the build
    ///     never runs it.
    /// </returns>
    internal static bool TryRead(ModelDocument source, PsxNativeSource native, out PsxPacketSurfaceEffects? effects,
        out string? reason, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(native);
        effects = null;
        reason = null;

        // Each file the document draws keeps its own region: a level's geometry, its banks, its items and its traffic.
        var loads = PsxSurfaceEffectLoads.Create(source, native);
        var wibblesRun = new HashSet<PsxSurfaceEffectLoad>(ReferenceEqualityComparer.Instance);
        var moves = false;
        foreach (var load in loads.All)
        {
            if (!TryDecide(source, native.EngineProfile, loads, load, out var loadMoves, out var loadWibblesRun, out reason))
            {
                return false;
            }

            moves |= loadMoves;
            if (loadWibblesRun)
            {
                wibblesRun.Add(load);
            }
        }

        if (!moves)
        {
            return true;
        }

        // The region rules above give an outcome other than not read only with surface-effect facts.
        var facts = native.EngineProfile.SurfaceEffects!;

        if (!TryReadChannels(source, out var channels, out reason))
        {
            return false;
        }

        var lit = new Dictionary<PsxColourPulse, int>(ReferenceEqualityComparer.Instance);
        var streams = new Dictionary<(int Mesh, int Primitive), byte[]>();
        var frameBytes = 0L;
        for (var meshIndex = 0; meshIndex < source.Meshes.Count; meshIndex++)
        {
            var mesh = source.Meshes[meshIndex];
            for (var primitiveIndex = 0; primitiveIndex < mesh.Primitives.Count; primitiveIndex++)
            {
                token.ThrowIfCancellationRequested();
                var primitive = mesh.Primitives[primitiveIndex];
                if (!TryReadPrimitive(source, primitive, facts, wibblesRun.Contains(loads.ForMesh(meshIndex)), channels,
                        lit, out var tuples, out reason, token))
                {
                    return false;
                }

                if (tuples is null)
                {
                    continue;
                }

                streams[(meshIndex, primitiveIndex)] = tuples;
                frameBytes += (long)primitive.Vertices.Length * PsxPacketSurfaceFrame.Stride;
            }
        }

        if (frameBytes > MaximumFrameBytes || channels.Count > PsxPacketSurfaceEffects.MaximumChannels)
        {
            reason = NeversoftStrings.Get("Psx.SurfaceEffects.Budget");
            return false;
        }

        if (streams.Count != 0)
        {
            effects = new PsxPacketSurfaceEffects(facts, channels, streams);
        }

        return true;
    }

    /// <summary>
    ///     Decides one loaded file's pulses and wibbles: false when either is not read, or when pulses never run (the
    ///     parse does not keep the stored colour table), or wibbles never run on faces that did not store their base
    ///     texels.
    /// </summary>
    private static bool TryDecide(ModelDocument source, PsxEngineProfile profile, PsxSurfaceEffectLoads loads,
        PsxSurfaceEffectLoad load, out bool moves, out bool wibblesRun, out string? reason)
    {
        moves = false;
        wibblesRun = false;
        reason = null;
        var file = load.File;
        var corners = loads.CornersOf(source, load);
        var pulsed = file.ColourPulses.Count != 0 ||
                     corners.Any(static vertex => vertex.ColourPulseChannel != 0 || vertex.PsxLitPulse is not null);
        var wibbled = corners.Any(static vertex => vertex.TextureWibble is not null) ||
                      file.Meshes.Any(static mesh => mesh.Faces.Concat(mesh.InvisibleFaces).Any(static face => face.TextureWibble is not null));
        if (!pulsed && !wibbled)
        {
            return true;
        }

        moves = true;
        if (pulsed && load.Pulses(profile, out reason) != PsxSurfaceEffectRun.Runs)
        {
            return false;
        }

        var wibbles = wibbled ? load.Wibbles(profile, out reason) : PsxSurfaceEffectRun.Runs;
        if (wibbles == PsxSurfaceEffectRun.NotRead ||
            (wibbles == PsxSurfaceEffectRun.NeverRuns && !KeepsStoredCoordinates(file)))
        {
            return false;
        }

        reason = null;

        // The engine walks every pulse of a region it runs, so one that cannot be walked hangs the game.
        if (file.ColourPulses.Any(static pulse => pulse.Keys.All(static key => key.Interval == 0)))
        {
            reason = NeversoftStrings.Get("Psx.SurfaceEffects.AllZeroIntervals");
            return false;
        }

        wibblesRun = wibbles == PsxSurfaceEffectRun.Runs;
        return true;
    }

    /// <summary>Takes the document's colour-pulse channels as whole colour-table bytes.</summary>
    private static bool TryReadChannels(ModelDocument source, out List<PsxPacketSurfaceChannel> channels, out string? reason)
    {
        channels = [];
        reason = null;
        var tables = source.NativeMetadata.OfType<PsxColourPulseTableMetadata>().ToArray();
        if (tables.Length > 1)
        {
            reason = NeversoftStrings.Get("Psx.SurfaceEffects.PulseTable");
            return false;
        }

        IReadOnlyList<ModelColourPulseChannel> sourceChannels = tables.Length == 0 ? [] : tables[0].Channels;
        foreach (var channel in sourceChannels)
        {
            if (channel.PacketKeys.Count != channel.Intervals.Count || channel.Intervals.Count == 0)
            {
                reason = NeversoftStrings.Get("Psx.SurfaceEffects.PulseTable");
                return false;
            }

            var keys = new PsxColourPulseKey[channel.Intervals.Count];
            for (var key = 0; key < keys.Length; key++)
            {
                var packet = channel.PacketKeys[key];
                if (!TryByte(packet.X, out var r) || !TryByte(packet.Y, out var g) || !TryByte(packet.Z, out var b))
                {
                    reason = NeversoftStrings.Get("Psx.SurfaceEffects.PulseKeys");
                    return false;
                }

                keys[key] = new PsxColourPulseKey(r, g, b, channel.Intervals[key]);
            }

            var copied = new PsxPacketSurfaceChannel(keys, channel.InitialKeyIndex, channel.InitialAccumulator);
            if (!copied.IsWalkable())
            {
                reason = NeversoftStrings.Get("Psx.SurfaceEffects.AllZeroIntervals");
                return false;
            }

            channels.Add(copied);
        }

        return true;
    }

    /// <summary>
    ///     Builds one primitive's corner tuples, or none when nothing on it moves; a corner keeps its stored texture
    ///     coordinate when the build never runs the file's wibbles.
    /// </summary>
    private static bool TryReadPrimitive(ModelDocument source, ModelPrimitive primitive, PsxSurfaceEffectProfile facts,
        bool wibblesRun, List<PsxPacketSurfaceChannel> channels, Dictionary<PsxColourPulse, int> lit, out byte[]? tuples,
        out string? reason, CancellationToken token)
    {
        tuples = null;
        reason = null;
        var textureIndex = (uint)primitive.MaterialIndex < (uint)source.Materials.Count
            ? source.Materials[primitive.MaterialIndex].TextureIndex
            : null;
        var buffer = new byte[checked(primitive.Vertices.Length * PsxPacketSurfaceCorner.ByteLength)];
        var animated = false;
        for (var index = 0; index < primitive.Vertices.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var vertex = primitive.Vertices[index];
            if (!TryReadPulse(vertex, facts, channels, lit, out var channel, out var light, out reason))
            {
                return false;
            }

            PsxTextureWibbleFace? wibble = null;
            int slot = 0, width = 0, height = 0;
            if (wibblesRun && vertex.TextureWibble is { } motion && textureIndex is { } image)
            {
                if (!motion.FaceTextureWindow || !PsxPacketSurfaceEffects.IsWindowSide(motion.TextureWidth) ||
                    !PsxPacketSurfaceEffects.IsWindowSide(motion.TextureHeight) || !RepeatsImage(source, image, motion))
                {
                    reason = NeversoftStrings.Get("Psx.SurfaceEffects.WibbleWindow");
                    return false;
                }

                (slot, width, height) = (motion.FaceSlot, motion.TextureWidth, motion.TextureHeight);
                var face = motion.ToFace();
                var expected = PsxPacketSurfaceFrame.TexelCoordinate(PsxTextureWibbleFace.Corner(face.UBases, slot),
                    PsxTextureWibbleFace.Corner(face.VBases, slot), width, height);
                if (Vector2.Distance(expected, vertex.TexCoord) > CoordinateTolerance)
                {
                    reason = NeversoftStrings.Get("Psx.SurfaceEffects.WibbleCoordinate");
                    return false;
                }

                if (!facts.CapsTileWrap && PsxTextureWibbleClock.MayNeverSettle(face))
                {
                    reason = NeversoftStrings.Get("Psx.SurfaceEffects.WibbleNeverSettles");
                    return false;
                }

                wibble = face;
            }

            var corner = new PsxPacketSurfaceCorner(channel, light, wibble, slot, width, height);
            if (corner.Animates)
            {
                corner.Write(buffer.AsSpan(index * PsxPacketSurfaceCorner.ByteLength));
                animated = true;
            }
        }

        if (animated && PsxSpriteCornerStreams.HasSources(primitive))
        {
            reason = NeversoftStrings.Get("Psx.SurfaceEffects.SpriteCorners");
            return false;
        }

        tuples = animated ? buffer : null;
        return true;
    }

    /// <summary>Resolves a corner's pulse channel, adding an engine-lit corner's pulse to the table once.</summary>
    private static bool TryReadPulse(ModelVertex vertex, PsxSurfaceEffectProfile facts, List<PsxPacketSurfaceChannel> channels,
        Dictionary<PsxColourPulse, int> lit, out int channel, out (int R, int G, int B)? light, out string? reason)
    {
        channel = vertex.ColourPulseChannel;
        light = null;
        reason = null;
        if (vertex.PsxLitPulse is { } litPulse)
        {
            if (!facts.LightsColourTableEntries)
            {
                reason = NeversoftStrings.Get("Psx.SurfaceEffects.LitPulseNotRead");
                return false;
            }

            if (channel != 0)
            {
                reason = NeversoftStrings.Get("Psx.SurfaceEffects.PulseTable");
                return false;
            }

            if (!lit.TryGetValue(litPulse.Pulse, out channel))
            {
                var added = new PsxPacketSurfaceChannel(litPulse.Pulse.Keys, litPulse.Pulse.InitialKeyIndex,
                    litPulse.Pulse.InitialTimeAccumulator);
                if (!added.IsWalkable())
                {
                    reason = NeversoftStrings.Get("Psx.SurfaceEffects.AllZeroIntervals");
                    return false;
                }

                channels.Add(added);
                channel = channels.Count;
                lit[litPulse.Pulse] = channel;
            }

            light = litPulse.Light;
        }

        if (channel < 0 || channel > channels.Count)
        {
            reason = NeversoftStrings.Get("Psx.SurfaceEffects.PulseTable");
            return false;
        }

        if (channel == 0)
        {
            return true;
        }

        var entry = channels[channel - 1].Evaluate(0);
        var expected = light is { } stored ? PsxPacketPulseClock.Lit(entry, stored) : PsxPacketPulseClock.Unlit(entry);
        if (vertex.PsxPacketColor is not { } packet || Math.Abs(expected.X - packet.X) > FrameZeroTolerance ||
            Math.Abs(expected.Y - packet.Y) > FrameZeroTolerance || Math.Abs(expected.Z - packet.Z) > FrameZeroTolerance)
        {
            reason = NeversoftStrings.Get("Psx.SurfaceEffects.PulseFrameZero");
            return false;
        }

        return true;
    }

    /// <summary>
    ///     Whether the parsed coordinates of every textured wibbled face are its stored ones, the coordinates a game
    ///     that never runs the wibbles shows; a wibble on an untextured face changes nothing that is drawn.
    /// </summary>
    private static bool KeepsStoredCoordinates(PsxMeshFile file) =>
        file.Meshes.All(static mesh => mesh.Faces.Concat(mesh.InvisibleFaces).All(static face =>
            face.TextureWibble is null || !face.IsTextured || face.StoredCoordinatesMatchWibbleBase));

    /// <summary>Whether the bound image repeats on both axes at the size the wibble's coordinates were mapped with.</summary>
    private static bool RepeatsImage(ModelDocument source, int image, ModelTextureWibble motion)
    {
        if ((uint)image >= (uint)source.Textures.Count)
        {
            return false;
        }

        var texture = source.Textures[image];
        return texture.WrapU == ModelTextureWrap.Repeat && texture.WrapV == ModelTextureWrap.Repeat &&
               texture.PngBytes is { Length: > 0 } png &&
               ModelDocumentGeometryAdapter.TryExtractPngDimensions(png) is { } size &&
               size.Width == motion.TextureWidth && size.Height == motion.TextureHeight;
    }

    private static bool TryByte(float normalized, out byte value)
    {
        var bytes = normalized * (double)byte.MaxValue;
        var whole = Math.Round(bytes);
        value = (byte)Math.Clamp(whole, 0, byte.MaxValue);
        return Math.Abs(bytes - whole) <= WholeByteTolerance && whole is >= 0 and <= byte.MaxValue;
    }
}
