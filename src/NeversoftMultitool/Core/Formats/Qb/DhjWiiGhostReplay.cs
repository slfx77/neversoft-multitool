// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Qb;

/// <summary>The stored key sequence of an original Downhill Jam Wii ghost.</summary>
internal sealed record DhjWiiGhostReplay(uint HeaderWord04, uint EndTick, uint HeaderWord10,
    IReadOnlyList<DhjWiiGhostKey> Keys)
{
    private const int HeaderSize = 20;
    private const int KeySize = 40;

    internal static DhjWiiGhostReplay Read(Stream source, DhjWiiGhostFile ghost, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (ghost.ReplayBytes < HeaderSize + KeySize)
        {
            throw new InvalidDataException("The Downhill Jam Wii replay has no complete key.");
        }

        Span<byte> header = stackalloc byte[HeaderSize];
        source.Position = ghost.ReplayOffset;
        source.ReadExactly(header);
        var id = Word(header);
        var keyCount = Word(header[8..]);
        var endTick = Word(header[12..]);
        if (id != ghost.Id || HeaderSize + (ulong)keyCount * KeySize != (uint)ghost.ReplayBytes)
        {
            throw new InvalidDataException("The Downhill Jam Wii replay ID or key count does not match its file.");
        }

        var keys = new DhjWiiGhostKey[(int)keyCount];
        Span<byte> row = stackalloc byte[KeySize];
        for (var i = 0; i < keys.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            source.ReadExactly(row);
            keys[i] = ReadKey(row, i);
            if (i > 0 && (keys[i].Tick <= keys[i - 1].Tick || keys[i].TimeSeconds < keys[i - 1].TimeSeconds))
            {
                throw new InvalidDataException($"The Downhill Jam Wii replay has unordered keys at index {i}.");
            }
        }
        if (endTick != (ulong)keys[^1].Tick + 1)
        {
            throw new InvalidDataException("The Downhill Jam Wii replay end does not follow its final key.");
        }

        return new(Word(header[4..]), endTick, Word(header[16..]), Array.AsReadOnly(keys));
    }

    private static DhjWiiGhostKey ReadKey(ReadOnlySpan<byte> row, int index)
    {
        var time = BinaryPrimitives.ReadSingleBigEndian(row[4..]);
        var distance = BinaryPrimitives.ReadSingleBigEndian(row[8..]);
        var position = ReadVector(row[16..]);
        var angles = ReadVector(row[28..]);
        if (!float.IsFinite(time) || !float.IsFinite(distance) || !IsFinite(position) || !IsFinite(angles))
        {
            throw new InvalidDataException($"The Downhill Jam Wii replay key {index} contains a non-finite value.");
        }

        return new(Word(row), time, distance, Word(row[12..]), position, angles);
    }

    private static uint Word(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt32BigEndian(bytes);

    private static Vector3 ReadVector(ReadOnlySpan<byte> bytes) => new(
        BinaryPrimitives.ReadSingleBigEndian(bytes), BinaryPrimitives.ReadSingleBigEndian(bytes[4..]),
        BinaryPrimitives.ReadSingleBigEndian(bytes[8..]));

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}

internal readonly record struct DhjWiiGhostKey(uint Tick, float TimeSeconds, float GhostDistance, uint AnimationChecksum,
    Vector3 Position, Vector3 AnglesRadians);
