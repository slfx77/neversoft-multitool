// SPDX-License-Identifier: 0BSD

using System.Text.Json;
using System.Text.Json.Nodes;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Slfx77.Multitool.Core.Models;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     The colour pulses, clock and per-corner surface-effect streams with which the PS1 packet route animates a
///     v3 or v4 scene as its build runs it.
/// </summary>
/// <remarks>
///     <para>
///         The table travels in the scene's extras (<see cref="ExtrasKey" />): the build's clock facts, whether the
///         tile wrap is capped, and one channel per pulse with its key bytes, intervals and serialized state. The
///         document's colour-pulse channels come first, in their own order, so a corner's existing one-based code
///         names its channel; the pulses of engine-lit corners follow. Each primitive with an animated corner carries
///         one more attribute, last, of <see cref="PsxPacketSurfaceCorner" /> tuples (<see cref="Semantic" />).
///     </para>
///     <para>
///         The scene also carries a presentation-only clock, so that the native host keeps drawing while the view
///         runs; it adds no transform tracks. A still picture is adapted without any of this and keeps each surface
///         at its stored state.
///     </para>
/// </remarks>
internal sealed class PsxPacketSurfaceEffects
{
    /// <summary>The scene extras property holding the table.</summary>
    internal const string ExtrasKey = "neversoftPsxPacketSurfaceEffects";

    /// <summary>The semantic of the per-corner surface-effect stream.</summary>
    internal const string Semantic = "neversoft.psx.packet-surface-effect";

    /// <summary>The most channels a table holds, the most a corner's 16-bit code can name.</summary>
    internal const int MaximumChannels = ushort.MaxValue;

    /// <summary>The most keys of one pulse, the most its byte-sized list length can count.</summary>
    internal const int MaximumKeys = byte.MaxValue;

    private const int Version = 1;
    private const string ClockMetadata = "{\"neversoftSurfaceClock\":{\"version\":1,\"kind\":\"psx-packet-surface\"}}";

    private readonly Dictionary<(int Mesh, int Primitive), byte[]> _streams;

    /// <summary>Creates a table.</summary>
    /// <param name="facts">The build's surface-effect facts, of which the clock and the cap are kept.</param>
    /// <param name="channels">The pulses in channel order.</param>
    /// <param name="streams">The corner tuples of each animated primitive, by source mesh and primitive.</param>
    internal PsxPacketSurfaceEffects(PsxSurfaceEffectProfile facts, IReadOnlyList<PsxPacketSurfaceChannel> channels,
        Dictionary<(int Mesh, int Primitive), byte[]> streams)
    {
        ArgumentNullException.ThrowIfNull(facts);
        Clock = facts.Clock;
        PalVideo = facts.PalVideo;
        CapsTileWrap = facts.CapsTileWrap;
        Channels = channels;
        _streams = streams;
    }

    /// <summary>The build's vertical-blank clock.</summary>
    internal PsxVblankClock Clock { get; }

    /// <summary>Whether the clock runs at the 50 Hz of the PAL display the build's code sets.</summary>
    internal bool PalVideo { get; }

    /// <summary>Whether the build stops each tile-wrap loop after 16 additions.</summary>
    internal bool CapsTileWrap { get; }

    /// <summary>The pulses in channel order; a corner's code names channel <c>code - 1</c>.</summary>
    internal IReadOnlyList<PsxPacketSurfaceChannel> Channels { get; }

    /// <summary>The presentation-only clock that keeps the native host drawing an animated packet scene.</summary>
    /// <returns>A looping clip without tracks, as long as the v6 surface clock.</returns>
    internal static SceneAnimation CreatePresentationClock() => new("Surface effects", [], ClockMetadata,
        durationSeconds: PsxNativeColourPulse.PresentationDurationSeconds,
        clock: new SceneAnimationClock(1, 0, 0, PsxNativeColourPulse.PresentationDurationSeconds, SceneAnimationCycle.Loop));

    /// <summary>Admits only the exact presentation clock of an animated packet scene.</summary>
    /// <param name="scene">The scene.</param>
    /// <exception cref="InvalidDataException">The clock is missing, changed or carries tracks.</exception>
    internal static void ValidatePresentationClock(SharedModelDocument scene)
    {
        if (scene.Animations.Count != 1)
        {
            throw new InvalidDataException("An animated PS1 packet scene requires exactly one surface clock.");
        }

        var clip = scene.Animations[0];
        if (clip.ExtrasJson != ClockMetadata || clip.DurationSeconds != PsxNativeColourPulse.PresentationDurationSeconds ||
            clip.Clock is not { Frequency: 1, PhaseSeconds: 0, StartSeconds: 0, Cycle: SceneAnimationCycle.Loop } clock ||
            clock.StopSeconds != PsxNativeColourPulse.PresentationDurationSeconds || clip.Timing is not null ||
            clip.SourcePolicy is not null || clip.Events.Count != 0 || clip.TransformTracks.Count != 0 ||
            clip.MatrixTracks.Count != 0 || clip.EulerRotationTracks.Count != 0 || clip.TransformBases.Count != 0 ||
            clip.MorphTracks.Count != 0 || clip.MorphTargetTracks.Count != 0 || clip.PropertyTracks.Count != 0)
        {
            throw new InvalidDataException("Only the PS1 surface clock is admitted on an animated packet scene.");
        }
    }

    /// <summary>Whether a primitive carries the surface-effect stream as its last attribute.</summary>
    /// <param name="primitive">A scene primitive.</param>
    /// <returns>Whether it does.</returns>
    internal static bool IsDeclared(ScenePrimitive primitive) =>
        primitive.Attributes.Count != 0 && primitive.Attributes[^1].Semantic == Semantic;

    /// <summary>The surface-effect stream of one source primitive, or none when nothing on it moves.</summary>
    /// <param name="effects">The table, or null for a scene that is not animated.</param>
    /// <param name="mesh">The source mesh.</param>
    /// <param name="primitive">The primitive within it.</param>
    /// <returns>No stream, or one.</returns>
    internal static SceneAttributeStream[] CopyAttributes(PsxPacketSurfaceEffects? effects, int mesh, int primitive)
    {
        if (effects is null || !effects._streams.TryGetValue((mesh, primitive), out var tuples))
        {
            return [];
        }

        return
        [
            new SceneAttributeStream("surface-effect", Semantic, SceneAttributeDomain.Vertex,
                SceneAttributeComponentType.UInt32, PsxPacketSurfaceCorner.Components,
                tuples.Length / PsxPacketSurfaceCorner.ByteLength, tuples)
        ];
    }

    /// <summary>Checks a primitive's surface-effect stream before any GPU access.</summary>
    /// <param name="primitive">A primitive that declares the stream.</param>
    /// <param name="token">Cancels between corners.</param>
    /// <exception cref="InvalidDataException">The stream's shape, a channel code or a record is outside the table.</exception>
    internal void ValidateAttribute(ScenePrimitive primitive, CancellationToken token)
    {
        var stream = primitive.Attributes[^1];
        if (stream.Semantic != Semantic || stream.Domain != SceneAttributeDomain.Vertex ||
            stream.ComponentType != SceneAttributeComponentType.UInt32 || stream.Components != PsxPacketSurfaceCorner.Components ||
            stream.Normalized || stream.ByteStride != PsxPacketSurfaceCorner.ByteLength || stream.Count != primitive.Vertices.Count ||
            stream.ColorSpace != SceneColorSpace.Unknown || stream.ColorSpaceProvenance != SceneValueProvenance.Unknown ||
            stream.ColorSpaceEvidence is not null)
        {
            throw new InvalidDataException("The PS1 surface-effect stream must be a complete ten-word corner domain.");
        }

        for (var index = 0; index < stream.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var corner = PsxPacketSurfaceCorner.Read(stream.GetTupleBytes(index));
            if (corner.Channel > Channels.Count || (corner.Light is not null && corner.Channel == 0) ||
                (corner.Wibble is not null && !(IsWindowSide(corner.TextureWidth) && IsWindowSide(corner.TextureHeight))))
            {
                throw new InvalidDataException("A PS1 surface-effect corner names an absent channel or an unwindowed texture.");
            }
        }
    }

    /// <summary>Whether a texture side is one a texture window can repeat: a power of two from 8 to 256 texels.</summary>
    /// <param name="side">The side in texels.</param>
    /// <returns>Whether it is.</returns>
    internal static bool IsWindowSide(int side) => side is 8 or 16 or 32 or 64 or 128 or 256;

    /// <summary>Serializes the table for the scene's extras.</summary>
    /// <returns>The table.</returns>
    internal JsonObject ToJson()
    {
        var channels = new JsonArray();
        foreach (var channel in Channels)
        {
            var keys = new JsonArray();
            foreach (var key in channel.Keys)
            {
                keys.Add(new JsonArray(JsonValue.Create(key.R), JsonValue.Create(key.G), JsonValue.Create(key.B),
                    JsonValue.Create(key.Interval)));
            }

            channels.Add(new JsonObject
            {
                ["keys"] = keys,
                ["keyIndex"] = JsonValue.Create(channel.KeyIndex),
                ["accumulator"] = JsonValue.Create(channel.Accumulator)
            });
        }

        return new JsonObject
        {
            ["version"] = JsonValue.Create(Version),
            ["palVideo"] = JsonValue.Create(PalVideo),
            ["xblankStep"] = JsonValue.Create(Clock.XblankStep),
            ["accumulates"] = JsonValue.Create(Clock.Accumulates),
            ["capsTileWrap"] = JsonValue.Create(CapsTileWrap),
            ["channels"] = channels
        };
    }

    /// <summary>Reads the table an animated packet scene carries.</summary>
    /// <param name="scene">The immutable scene.</param>
    /// <param name="token">Cancels between channels.</param>
    /// <returns>The table, or null for a scene that carries none.</returns>
    /// <exception cref="InvalidDataException">The table is malformed.</exception>
    internal static PsxPacketSurfaceEffects? ReadScene(SharedModelDocument scene, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (scene.ExtrasJson is null)
        {
            return null;
        }

        using var json = JsonDocument.Parse(scene.ExtrasJson);
        if (!json.RootElement.TryGetProperty(ExtrasKey, out var table))
        {
            return null;
        }

        try
        {
            if (table.GetProperty("version").GetInt32() != Version)
            {
                throw new InvalidDataException("The PS1 surface-effect table has an unsupported version.");
            }

            var pal = table.GetProperty("palVideo").GetBoolean();
            var step = table.GetProperty("xblankStep").GetInt32();
            var accumulates = table.GetProperty("accumulates").GetBoolean();
            if (step is not (PsxSurfaceEffectProfile.WholeXblank or PsxSurfaceEffectProfile.PalXblankStep) ||
                (!accumulates && step != PsxSurfaceEffectProfile.WholeXblank))
            {
                throw new InvalidDataException("The PS1 surface-effect table has an unknown clock.");
            }

            var source = table.GetProperty("channels");
            if (source.GetArrayLength() > MaximumChannels)
            {
                throw new InvalidDataException("The PS1 surface-effect table has too many channels.");
            }

            var channels = new List<PsxPacketSurfaceChannel>(source.GetArrayLength());
            foreach (var channel in source.EnumerateArray())
            {
                token.ThrowIfCancellationRequested();
                var keys = channel.GetProperty("keys");
                if (keys.GetArrayLength() is < 1 or > MaximumKeys)
                {
                    throw new InvalidDataException("A PS1 surface-effect channel has an invalid key count.");
                }

                var copied = new PsxColourPulseKey[keys.GetArrayLength()];
                for (var index = 0; index < copied.Length; index++)
                {
                    var key = keys[index];
                    if (key.GetArrayLength() != 4)
                    {
                        throw new InvalidDataException("A PS1 surface-effect key needs red, green, blue and an interval.");
                    }

                    copied[index] = new PsxColourPulseKey(key[0].GetByte(), key[1].GetByte(), key[2].GetByte(),
                        key[3].GetByte());
                }

                channels.Add(new PsxPacketSurfaceChannel(copied, channel.GetProperty("keyIndex").GetByte(),
                    channel.GetProperty("accumulator").GetByte()));
            }

            var facts = new PsxSurfaceEffectProfile(table.GetProperty("capsTileWrap").GetBoolean(), false, step, accumulates,
                pal, false, false, false);
            return new PsxPacketSurfaceEffects(facts, PsxPacketSurfaceChannel.Validate(channels), []);
        }
        catch (Exception exception) when (exception is KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new InvalidDataException("The retained PS1 surface-effect table is malformed.", exception);
        }
    }
}
