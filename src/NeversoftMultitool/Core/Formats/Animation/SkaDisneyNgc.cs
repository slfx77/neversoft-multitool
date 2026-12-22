// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Animation;

/// <summary>
///     The animations of Disney's Extreme Skate Adventure for the GameCube. They are those of the Xbox, with only the numbers at
///     the beginning and the sizes of the tracks in the byte order of the console. The paths of cameras are not compressed, and
///     have all their numbers in that order.
/// </summary>
internal static class SkaDisneyNgc
{
    private const uint Version = 1;
    private const int HeaderSize = 36;
    private const int PathHeaderSize = 28;
    private const int KeySize = 16;
    private const int BoneCountAt = 12;
    private const int MaximumBones = 255;

    /// <summary>Whether a file is such an animation.</summary>
    /// <param name="data">The file, or its beginning.</param>
    internal static bool IsAnimation(ReadOnlySpan<byte> data) =>
        data.Length >= HeaderSize && BinaryPrimitives.ReadUInt32BigEndian(data) == Version &&
        (BinaryPrimitives.ReadUInt32BigEndian(data[4..]) & (SkaFile.FlagUseCompressTable | SkaFile.FlagPlatform)) != 0 &&
        BinaryPrimitives.ReadUInt32BigEndian(data[BoneCountAt..]) is > 0 and <= MaximumBones;

    /// <summary>Writes the animation the way that the Xbox has it.</summary>
    /// <param name="data">The file.</param>
    /// <exception cref="InvalidDataException">The file ends before the sizes of its tracks do.</exception>
    internal static byte[] ToXbox(ReadOnlySpan<byte> data)
    {
        var bones = (int)BinaryPrimitives.ReadUInt32BigEndian(data[BoneCountAt..]);
        if ((BinaryPrimitives.ReadUInt32BigEndian(data[4..]) & SkaFile.FlagUseCompressTable) == 0)
        {
            return PathToXbox(data, bones);
        }

        var end = HeaderSize + bones * 4;
        if (end > data.Length)
        {
            throw new InvalidDataException($"The animation ends before the sizes of its {bones} tracks do.");
        }

        var copy = data.ToArray();
        for (var at = 0; at < HeaderSize; at += 4)
        {
            copy.AsSpan(at, 4).Reverse();
        }

        for (var at = HeaderSize; at < end; at += 2)
        {
            copy.AsSpan(at, 2).Reverse();
        }

        return copy;
    }

    // Numbers of keys for each bone, in two bytes or in one. Then the turns and the places, each with its time, and events.
    private static byte[] PathToXbox(ReadOnlySpan<byte> data, int bones)
    {
        var isWide = (BinaryPrimitives.ReadUInt32BigEndian(data[4..]) & SkaFile.FlagHiResFramePointers) != 0;
        var keys = PathHeaderSize + bones * (isWide ? 4 : 2);
        var events = keys + ((long)BinaryPrimitives.ReadUInt32BigEndian(data[16..]) + BinaryPrimitives.ReadUInt32BigEndian(data[20..])) * KeySize;
        if (events > data.Length || (data.Length - events) % 4 != 0)
        {
            throw new InvalidDataException($"The camera path has {data.Length} bytes, and its keys end at {events}.");
        }

        var copy = data.ToArray();
        Reverse(copy.AsSpan(0, PathHeaderSize), 4);
        if (isWide)
        {
            Reverse(copy.AsSpan(PathHeaderSize, keys - PathHeaderSize), 2);
        }

        for (var at = keys; at < events; at += KeySize)
        {
            Reverse(copy.AsSpan(at, 4), 2);
            Reverse(copy.AsSpan(at + 4, KeySize - 4), 4);
        }

        Reverse(copy.AsSpan((int)events), 4);
        return copy;
    }

    private static void Reverse(Span<byte> numbers, int size)
    {
        for (var at = 0; at < numbers.Length; at += size)
        {
            numbers.Slice(at, size).Reverse();
        }
    }
}
