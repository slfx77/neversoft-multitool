// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Retains the prepared v6 opaque color-pulse domain without changing source geometry or material policy.</summary>
/// <remarks>
/// Keys are lerped in the display domain, as every consumer draws a v6 channel
/// (<see cref="ModelColourPulseChannel.InterpolatePortable" />); this is not a claim of original engine raster
/// equivalence. Channel zero leaves the original color unchanged. The source table and one-based corner codes remain independent
/// of material indices. The native table is immutable after upload; only the presentation frame is a draw constant.
/// </remarks>
internal sealed class PsxNativeColourPulse
{
    internal const string ExtrasKey = "neversoftPsxV6ColourPulses";
    internal const string Semantic = "neversoft.psx.v6.colour-pulse";
    internal const int MaximumChannels = 255;
    internal const int MaximumKeys = 256;
    internal const int MaximumBufferBytes = 2 * 1024 * 1024;
    internal const uint FramePeriod = 0x100000;
    internal const float PresentationDurationSeconds = FramePeriod / 60f;
    private const string ClockMetadata = "{\"neversoftSurfaceClock\":{\"version\":1,\"kind\":\"psx-v6-colour-pulse\"}}";
    private const int RecordBytes = 20;
    private readonly ModelColourPulseChannel[] _channels;

    private PsxNativeColourPulse(ModelColourPulseChannel[] channels) => _channels = channels;

    internal int ChannelCount => _channels.Length;

    /// <summary>Supplies transport for the native surface effect, without adding authored geometry channels.</summary>
    /// <returns>A native-only clock carrying no source frame-rate assertion or transform tracks.</returns>
    /// <remarks>
    /// The native host supplies continuous presentation time independently of this rounded Float32 transport
    /// interval. Pulse sampling therefore retains the exact existing 2^20-frame viewer wrap. The structural
    /// conversion and original ModelDocument used by exporters never receive this presentation-only clip.
    /// </remarks>
    internal static SceneAnimation CreatePresentationClock() => new("Surface colors", [], ClockMetadata,
        durationSeconds: PresentationDurationSeconds,
        clock: new SceneAnimationClock(1, 0, 0, PresentationDurationSeconds, SceneAnimationCycle.Loop));

    /// <summary>Admits only the exact native surface transport; genuine animation remains outside this rigid route.</summary>
    /// <param name="scene">The independently owned native presentation.</param>
    /// <exception cref="InvalidDataException">The clock is missing, changed or contains additional behavior.</exception>
    internal static void ValidatePresentationClock(SharedModelDocument scene)
    {
        if (scene.Animations.Count != 1)
            throw new InvalidDataException("Color pulses require exactly one native surface-color clock.");
        var clip = scene.Animations[0];
        if (clip.ExtrasJson != ClockMetadata || clip.DurationSeconds != PresentationDurationSeconds ||
            clip.Clock is not { Frequency: 1, PhaseSeconds: 0, StartSeconds: 0, Cycle: SceneAnimationCycle.Loop } clock ||
            clock.StopSeconds != PresentationDurationSeconds || clip.Timing is not null || clip.SourcePolicy is not null ||
            clip.Events.Count != 0 || clip.TransformTracks.Count != 0 || clip.MatrixTracks.Count != 0 ||
            clip.EulerRotationTracks.Count != 0 || clip.TransformBases.Count != 0 || clip.MorphTracks.Count != 0 ||
            clip.MorphTargetTracks.Count != 0 || clip.PropertyTracks.Count != 0)
            throw new InvalidDataException("Only the native surface-color clock is admitted; authored animation is unchanged.");
    }

    /// <summary>Identifies the exact native-only surface clock without accepting an unrelated animation clip.</summary>
    /// <param name="scene">An already structurally admitted immutable scene.</param>
    /// <returns>
    ///     True only when the complete v6 pulse table, or an animated PS1 packet scene's surface table
    ///     (<see cref="PsxPacketSurfaceEffects" />), and its exact presentation clock are retained.
    /// </returns>
    /// <exception cref="InvalidDataException">Retained pulse metadata or the presentation clock is malformed.</exception>
    internal static bool HasPresentationClock(SharedModelDocument scene)
    {
        if (PsxPacketSurfaceEffects.ReadScene(scene) is not null)
        {
            PsxPacketSurfaceEffects.ValidatePresentationClock(scene);
            return true;
        }

        if (ReadScene(scene) is null) return false;
        ValidatePresentationClock(scene);
        return true;
    }

    /// <summary>Keeps still capture limited to rest or the validated surface effect's acknowledged time.</summary>
    /// <param name="scene">The same admitted document used by the native draw route.</param>
    /// <param name="state">The immutable captured selection, without playback intent.</param>
    /// <returns>True for rest or one exact pulse clock, never an authored geometry animation or layered selection.</returns>
    internal static bool CanCapture(SharedModelDocument scene, SceneCaptureState state)
    {
        if (state.AnimationLayers is { Count: > 0 }) return false;
        if (scene.Animations.Count == 0) return state.ClipIndex is null;
        return HasPresentationClock(scene) && state.ClipIndex is null or 0;
    }

    /// <summary>Checks complete source bindings and owns copies before a structural adapter publishes them.</summary>
    internal static bool TryReadSource(ModelDocument source, out PsxNativeColourPulse? pulses,
        out string? reason, CancellationToken token)
    {
        pulses = null;
        reason = null;
        token.ThrowIfCancellationRequested();
        var tables = source.NativeMetadata.OfType<PsxColourPulseTableMetadata>().ToArray();
        var hasCodes = source.Meshes.SelectMany(static mesh => mesh.Primitives)
            .Any(static primitive => primitive.NativeMetadata.OfType<PsxColourPulseMetadata>().Any() ||
                                     primitive.Vertices.Any(static vertex => vertex.ColourPulseChannel != 0));
        var hasOriginalPulses = source.NativeSource is PsxNativeSource native && native.File.ColourPulses.Count != 0;
        if (tables.Length == 0 && !hasCodes && !hasOriginalPulses) return true;
        try
        {
            if (tables.Length != 1 || !hasCodes)
                throw new InvalidDataException("Native color pulses require one complete table and explicit corner bindings.");
            pulses = Copy(tables[0].Channels, token);
            foreach (var mesh in source.Meshes)
            foreach (var primitive in mesh.Primitives)
            {
                token.ThrowIfCancellationRequested();
                var count = 0;
                foreach (var vertex in primitive.Vertices)
                {
                    token.ThrowIfCancellationRequested();
                    if (vertex.ColourPulseChannel < 0 || vertex.ColourPulseChannel > pulses.ChannelCount)
                        throw new InvalidDataException("A color-pulse corner refers to an absent channel.");
                    if (vertex.ColourPulseChannel != 0) count++;
                }
                var markers = primitive.NativeMetadata.OfType<PsxColourPulseMetadata>().ToArray();
                // Despite the historical property name, the writer records the number of bound corners.
                if (count == 0 ? markers.Length != 0 : markers.Length != 1 || markers[0].ChannelCount != count)
                    throw new InvalidDataException("The color-pulse primitive marker must count its exact bound corners.");
            }
            return true;
        }
        catch (InvalidDataException exception)
        {
            pulses = null;
            reason = exception.Message;
            return false;
        }
    }

    /// <summary>
    /// Copies bounded finite opaque v6 keys; distinct packet-domain keys require a separate profile, and a channel
    /// that other consumers lerp in the linear domain would disagree with this route's display-domain lerp.
    /// </summary>
    private static PsxNativeColourPulse Copy(IReadOnlyList<ModelColourPulseChannel> channels, CancellationToken token)
    {
        if (channels is null || channels.Count is < 1 or > MaximumChannels)
            throw new InvalidDataException("The native color-pulse table must contain 1 through 255 channels.");
        var owned = new ModelColourPulseChannel[channels.Count];
        for (var index = 0; index < owned.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var channel = channels[index];
            if (channel?.PortableKeys is not { Count: >= 1 and <= MaximumKeys } keys ||
                channel.PacketKeys is null || channel.Intervals is null ||
                keys.Count != channel.PacketKeys.Count || keys.Count != channel.Intervals.Count)
                throw new InvalidDataException("Color-pulse keys and intervals must have equal bounded lengths.");
            if (!channel.PortableDisplayInterpolation)
            {
                throw new InvalidDataException("Native v6 pulses require keys marked for display-domain interpolation.");
            }
            var copiedKeys = new Vector4[keys.Count];
            var intervals = new byte[keys.Count];
            for (var key = 0; key < keys.Count; key++)
            {
                token.ThrowIfCancellationRequested();
                var value = keys[key];
                if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || !float.IsFinite(value.Z) ||
                    value.X is < 0 or > 1 || value.Y is < 0 or > 1 || value.Z is < 0 or > 1 || value.W != 1 ||
                    value != channel.PacketKeys[key])
                    throw new InvalidDataException("Native v6 pulses require identical finite opaque portable and packet keys.");
                copiedKeys[key] = value;
                intervals[key] = channel.Intervals[key];
            }
            owned[index] = new ModelColourPulseChannel(copiedKeys, copiedKeys, intervals,
                channel.InitialKeyIndex, channel.InitialAccumulator, PortableDisplayInterpolation: true);
        }
        return new PsxNativeColourPulse(owned);
    }

    /// <summary>Serializes the copied source table alongside the existing v6 classification.</summary>
    internal JsonObject ToJson()
    {
        var channels = new JsonArray();
        foreach (var channel in _channels)
        {
            var keys = new JsonArray();
            var intervals = new JsonArray();
            for (var index = 0; index < channel.PortableKeys.Count; index++)
            {
                var value = channel.PortableKeys[index];
                keys.Add(new JsonArray(JsonValue.Create(value.X), JsonValue.Create(value.Y),
                    JsonValue.Create(value.Z), JsonValue.Create(value.W)));
                intervals.Add(JsonValue.Create(channel.Intervals[index]));
            }
            channels.Add(new JsonObject
            {
                ["keys"] = keys, ["intervals"] = intervals,
                ["keyIndex"] = JsonValue.Create(channel.InitialKeyIndex),
                ["accumulator"] = JsonValue.Create(channel.InitialAccumulator)
            });
        }
        return new JsonObject
        {
            ["version"] = JsonValue.Create(1), ["clock"] = JsonValue.Create("viewer-60hz-wrap-1048576"),
            ["channels"] = channels
        };
    }

    /// <summary>Revalidates the immutable scene table before native resource preparation.</summary>
    internal static PsxNativeColourPulse? ReadScene(SharedModelDocument scene, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (scene.ExtrasJson is null) return null;
        using var json = JsonDocument.Parse(scene.ExtrasJson);
        if (!json.RootElement.TryGetProperty(ExtrasKey, out var table)) return null;
        try
        {
            if (table.GetProperty("version").GetInt32() != 1 ||
                table.GetProperty("clock").GetString() != "viewer-60hz-wrap-1048576")
                throw new InvalidDataException("The color-pulse table has an unsupported version or clock.");
            var sourceChannels = table.GetProperty("channels");
            if (sourceChannels.GetArrayLength() is < 1 or > MaximumChannels)
                throw new InvalidDataException("The color-pulse table has an invalid channel count.");
            var channels = new List<ModelColourPulseChannel>(sourceChannels.GetArrayLength());
            foreach (var channel in sourceChannels.EnumerateArray())
            {
                token.ThrowIfCancellationRequested();
                var sourceKeys = channel.GetProperty("keys");
                var sourceIntervals = channel.GetProperty("intervals");
                if (sourceKeys.GetArrayLength() is < 1 or > MaximumKeys ||
                    sourceKeys.GetArrayLength() != sourceIntervals.GetArrayLength())
                    throw new InvalidDataException("Color-pulse keys and intervals have invalid extents.");
                var keys = new Vector4[sourceKeys.GetArrayLength()];
                var intervals = new byte[keys.Length];
                for (var key = 0; key < keys.Length; key++)
                {
                    token.ThrowIfCancellationRequested();
                    var value = sourceKeys[key];
                    if (value.GetArrayLength() != 4) throw new InvalidDataException("A color-pulse key needs four components.");
                    keys[key] = new Vector4(value[0].GetSingle(), value[1].GetSingle(), value[2].GetSingle(), value[3].GetSingle());
                    intervals[key] = sourceIntervals[key].GetByte();
                }
                // The table holds only v6 channels, which Copy admitted as display-interpolated.
                channels.Add(new ModelColourPulseChannel(keys, keys, intervals,
                    channel.GetProperty("keyIndex").GetByte(), channel.GetProperty("accumulator").GetByte(),
                    PortableDisplayInterpolation: true));
            }
            return Copy(channels, token);
        }
        catch (Exception exception) when (exception is KeyNotFoundException or InvalidOperationException or FormatException or OverflowException)
        {
            throw new InvalidDataException("The retained color-pulse table is malformed.", exception);
        }
    }

    /// <summary>Copies one-based channel codes without coalescing vertices or placements.</summary>
    internal static SceneAttributeStream CopyAttribute(ModelPrimitive primitive, CancellationToken token)
    {
        var bytes = new byte[primitive.Vertices.Length];
        for (var index = 0; index < bytes.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            bytes[index] = checked((byte)primitive.Vertices[index].ColourPulseChannel);
        }
        return new SceneAttributeStream("colour-pulse", Semantic, SceneAttributeDomain.Vertex,
            SceneAttributeComponentType.UInt8, 1, bytes.Length, bytes);
    }

    /// <summary>Checks the exact stream shape and every channel code before GPU access.</summary>
    internal void ValidateAttribute(ScenePrimitive primitive, int attributeIndex, CancellationToken token)
    {
        var stream = primitive.Attributes[attributeIndex];
        if (stream.Semantic != Semantic || stream.Domain != SceneAttributeDomain.Vertex ||
            stream.ComponentType != SceneAttributeComponentType.UInt8 || stream.Components != 1 ||
            stream.Normalized || stream.ByteStride != 1 || stream.Count != primitive.Vertices.Count ||
            stream.ColorSpace != SceneColorSpace.Unknown || stream.ColorSpaceProvenance != SceneValueProvenance.Unknown ||
            stream.ColorSpaceEvidence is not null)
            throw new InvalidDataException("The native color-pulse stream must be a complete scalar UInt8 corner domain.");
        for (var index = 0; index < stream.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            if (stream.GetTupleBytes(index)[0] > ChannelCount)
                throw new InvalidDataException("A retained color-pulse corner refers to an absent channel.");
        }
    }

    /// <summary>Converts absolute presentation seconds to the existing viewer's bounded 60 Hz surface frame.</summary>
    internal static uint FrameAtTime(double seconds)
    {
        var frames = seconds * 60;
        if (!double.IsFinite(frames) || seconds < 0) throw new ArgumentOutOfRangeException(nameof(seconds));
        return (uint)Math.Floor(frames % FramePeriod);
    }

    /// <summary>Evaluates a prepared opaque channel for independent timing and GPU readback comparisons.</summary>
    /// <remarks>
    /// The key walk is the engine's (<see cref="PsxColourPulseEvaluator.Locate" />): a zero-interval key is passed
    /// through and never held, and only an all-zero channel holds its initial key. The blend is a continuous lerp of
    /// <c>Time / Interval</c> in the display domain (<see cref="ModelColourPulseChannel.InterpolatePortable" />):
    /// SpideyPC.exe 0x00476790 lerps the key bytes, truncating <c>(c1 - c0) * t / Interval</c> toward zero, and then
    /// passes the byte through its gamma table at 0x005F6910. Neither the truncation nor that table is reproduced
    /// here, so a mid-interval colour is within one display byte of the game's byte before the table.
    /// </remarks>
    internal Vector4 Sample(byte code, double seconds, Vector4 original)
    {
        var frame = FrameAtTime(seconds);
        return code == 0 ? original : SampleChannelAtFrame(code - 1, frame);
    }

    /// <summary>Evaluates one zero-based channel at the already resolved presentation frame.</summary>
    internal Vector4 SampleChannelAtFrame(int index, uint frame)
    {
        if ((uint)index >= (uint)ChannelCount) throw new ArgumentOutOfRangeException(nameof(index));
        var channel = _channels[index];
        var playhead = PsxColourPulseEvaluator.Locate(channel.Intervals, channel.InitialKeyIndex,
            (long)channel.InitialAccumulator + frame);
        if (playhead.Interval == 0)
        {
            return channel.PortableKeys[playhead.KeyIndex];
        }

        var amount = playhead.Time / (float)playhead.Interval;
        return channel.InterpolatePortable(playhead.KeyIndex, playhead.NextKeyIndex, amount);
    }

    /// <summary>Packs five-word channel headers followed by five-word keys for one immutable root-SRV allocation.</summary>
    internal byte[] CreateBuffer(CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var length = checked((_channels.Length + _channels.Sum(static channel => channel.PortableKeys.Count)) * RecordBytes);
        if (length > MaximumBufferBytes) throw new InvalidDataException("The native color-pulse table exceeds its byte budget.");
        var bytes = new byte[length];
        var offset = _channels.Length * RecordBytes;
        for (var index = 0; index < _channels.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var channel = _channels[index];
            var header = bytes.AsSpan(index * RecordBytes, RecordBytes);
            BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)offset);
            BinaryPrimitives.WriteUInt32LittleEndian(header[4..], (uint)channel.PortableKeys.Count);
            BinaryPrimitives.WriteUInt32LittleEndian(header[8..], channel.InitialKeyIndex);
            BinaryPrimitives.WriteUInt32LittleEndian(header[12..], channel.InitialAccumulator);
            BinaryPrimitives.WriteUInt32LittleEndian(header[16..], (uint)channel.Intervals.Sum(static interval => (int)interval));
            for (var key = 0; key < channel.PortableKeys.Count; key++, offset += RecordBytes)
            {
                token.ThrowIfCancellationRequested();
                var value = channel.PortableKeys[key];
                var target = bytes.AsSpan(offset, RecordBytes);
                BinaryPrimitives.WriteSingleLittleEndian(target, value.X);
                BinaryPrimitives.WriteSingleLittleEndian(target[4..], value.Y);
                BinaryPrimitives.WriteSingleLittleEndian(target[8..], value.Z);
                BinaryPrimitives.WriteSingleLittleEndian(target[12..], value.W);
                BinaryPrimitives.WriteUInt32LittleEndian(target[16..], channel.Intervals[key]);
            }
        }
        return bytes;
    }
}
