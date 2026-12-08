// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     The packet colour and texture coordinate of every corner of an animated PS1 packet scene's animated
///     primitives as one render setup leaves them, laid out as the route's per-frame vertex stream.
/// </summary>
/// <remarks>
///     <para>
///         Each animated primitive takes <see cref="Stride" /> bytes per corner: the packet colour as four floats,
///         then the texture coordinate as two. A corner that does not move keeps its stored packet colour and
///         coordinate; a pulsed corner takes its pulse's colour-table bytes at the pulse time
///         (<see cref="PsxPacketPulseClock" />); a wibbled corner takes its record corner's whole texel at XblanksNow
///         (<see cref="PsxTextureWibbleClock" />) at the centre of that texel, as the writer maps a stored texel.
///         Both are taken at the last render setup (<see cref="PsxVblankClock.RenderSetupAt" />), so the stream
///         changes at most every second vertical blank, as the game's does.
///     </para>
///     <para>
///         Admission refuses an uncapped build's face whose tile wrap could never end
///         (<see cref="PsxTextureWibbleClock.MayNeverSettle" />); should one still not settle, the corner keeps the
///         coordinate it had.
///     </para>
/// </remarks>
internal sealed class PsxPacketSurfaceFrame
{
    /// <summary>The bytes of one corner of the per-frame stream: a float4 packet colour and a float2 coordinate.</summary>
    internal const int Stride = 24;

    private const int CoordinateOffset = 16;

    private readonly PsxPacketSurfaceEffects _effects;
    private readonly Dictionary<(int Mesh, int Primitive), (int Offset, int Length)> _ranges;
    private readonly (int Offset, PsxPacketSurfaceCorner Corner)[] _corners;
    private readonly (byte R, byte G, byte B)[] _entries;
    private long _evaluated = -1;

    private PsxPacketSurfaceFrame(PsxPacketSurfaceEffects effects,
        Dictionary<(int Mesh, int Primitive), (int Offset, int Length)> ranges,
        (int Offset, PsxPacketSurfaceCorner Corner)[] corners, byte[] bytes)
    {
        _effects = effects;
        _ranges = ranges;
        _corners = corners;
        Bytes = bytes;
        _entries = new (byte R, byte G, byte B)[effects.Channels.Count];
    }

    /// <summary>The build's vertical-blank clock.</summary>
    internal PsxVblankClock Clock => _effects.Clock;

    /// <summary>The stream, as last evaluated; its length never changes.</summary>
    internal byte[] Bytes { get; }

    /// <summary>Builds the stream of a validated animated packet scene.</summary>
    /// <param name="scene">The scene, already validated by the packet adapter.</param>
    /// <param name="token">Cancels between primitives.</param>
    /// <returns>The stream, or null when no primitive of the scene moves.</returns>
    internal static PsxPacketSurfaceFrame? TryCreate(SharedModelDocument scene, CancellationToken token = default)
    {
        if (PsxPacketSurfaceEffects.ReadScene(scene, token) is not { } effects)
        {
            return null;
        }

        var ranges = new Dictionary<(int Mesh, int Primitive), (int Offset, int Length)>();
        var length = 0;
        for (var mesh = 0; mesh < scene.Meshes.Count; mesh++)
        {
            for (var primitive = 0; primitive < scene.Meshes[mesh].Primitives.Count; primitive++)
            {
                var source = scene.Meshes[mesh].Primitives[primitive];
                if (!PsxPacketSurfaceEffects.IsDeclared(source))
                {
                    continue;
                }

                var bytes = checked(source.Vertices.Count * Stride);
                ranges[(mesh, primitive)] = (length, bytes);
                length = checked(length + bytes);
            }
        }

        if (ranges.Count == 0)
        {
            return null;
        }

        var stream = new byte[length];
        var corners = new List<(int Offset, PsxPacketSurfaceCorner Corner)>();
        foreach (var ((mesh, primitive), (offset, _)) in ranges)
        {
            token.ThrowIfCancellationRequested();
            var source = scene.Meshes[mesh].Primitives[primitive];
            effects.ValidateAttribute(source, token);
            var colours = source.Attributes[0];
            var tuples = source.Attributes[^1];
            for (var index = 0; index < source.Vertices.Count; index++)
            {
                var at = offset + index * Stride;
                colours.GetTupleBytes(index).CopyTo(stream.AsSpan(at, CoordinateOffset));
                WriteCoordinate(stream, at, source.Vertices[index].TexCoord);
                var corner = PsxPacketSurfaceCorner.Read(tuples.GetTupleBytes(index));
                if (corner.Animates)
                {
                    corners.Add((at, corner));
                }
            }
        }

        return new PsxPacketSurfaceFrame(effects, ranges, [.. corners], stream);
    }

    /// <summary>The coordinate at the centre of a whole texel, as the writer maps a stored texel.</summary>
    /// <param name="u">The texel column.</param>
    /// <param name="v">The texel row.</param>
    /// <param name="width">The texture's width in texels.</param>
    /// <param name="height">The texture's height in texels.</param>
    /// <returns>The texture coordinate.</returns>
    internal static Vector2 TexelCoordinate(int u, int v, int width, int height) =>
        new((u + 0.5f) / width, (v + 0.5f) / height);

    /// <summary>Whether a primitive is drawn from the per-frame stream.</summary>
    /// <param name="mesh">The scene mesh.</param>
    /// <param name="primitive">The primitive within it.</param>
    /// <returns>Whether it is.</returns>
    internal bool Draws(int mesh, int primitive) => _ranges.ContainsKey((mesh, primitive));

    /// <summary>Where a drawn primitive's corners sit in the stream.</summary>
    /// <param name="mesh">The scene mesh.</param>
    /// <param name="primitive">The primitive within it.</param>
    /// <returns>The byte offset and length.</returns>
    internal (int Offset, int Length) Range(int mesh, int primitive) => _ranges[(mesh, primitive)];

    /// <summary>Evaluates every animated corner as the last render setup at or before a vertical blank left it.</summary>
    /// <param name="vblanks">Vertical blanks since the view started.</param>
    internal void Evaluate(long vblanks)
    {
        var setup = PsxVblankClock.RenderSetupAt(vblanks);
        if (setup == _evaluated)
        {
            return;
        }

        var clock = _effects.Clock;
        var xblanks = clock.XblanksAt(setup);
        var pulseTime = clock.PulseTimeAt(setup);
        for (var channel = 0; channel < _entries.Length; channel++)
        {
            _entries[channel] = _effects.Channels[channel].Evaluate(pulseTime);
        }

        Span<int> u = stackalloc int[PsxTextureWibbleClock.CornerCount];
        Span<int> v = stackalloc int[PsxTextureWibbleClock.CornerCount];
        foreach (var (offset, corner) in _corners)
        {
            if (corner.Channel != 0)
            {
                var entry = _entries[corner.Channel - 1];
                WriteColour(Bytes, offset, corner.Light is { } light
                    ? PsxPacketPulseClock.Lit(entry, light)
                    : PsxPacketPulseClock.Unlit(entry));
            }

            if (corner.Wibble is { } face && PsxTextureWibbleClock.Evaluate(face, xblanks, _effects.CapsTileWrap, u, v))
            {
                WriteCoordinate(Bytes, offset, TexelCoordinate(u[corner.Slot], v[corner.Slot], corner.TextureWidth,
                    corner.TextureHeight));
            }
        }

        _evaluated = setup;
    }

    private static void WriteColour(byte[] stream, int at, Vector4 colour)
    {
        var target = stream.AsSpan(at, CoordinateOffset);
        BinaryPrimitives.WriteSingleLittleEndian(target, colour.X);
        BinaryPrimitives.WriteSingleLittleEndian(target[4..], colour.Y);
        BinaryPrimitives.WriteSingleLittleEndian(target[8..], colour.Z);
        BinaryPrimitives.WriteSingleLittleEndian(target[12..], colour.W);
    }

    private static void WriteCoordinate(byte[] stream, int at, Vector2 coordinate)
    {
        var target = stream.AsSpan(at + CoordinateOffset, Stride - CoordinateOffset);
        BinaryPrimitives.WriteSingleLittleEndian(target, coordinate.X);
        BinaryPrimitives.WriteSingleLittleEndian(target[4..], coordinate.Y);
    }
}
