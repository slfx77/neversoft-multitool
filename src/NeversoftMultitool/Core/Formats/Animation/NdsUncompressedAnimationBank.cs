// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;

namespace NeversoftMultitool.Core.Formats.Animation;

/// <summary>Reads the frame-major animation banks used by the later Nintendo DS skaters.</summary>
internal static class NdsUncompressedAnimationBank
{
    private const uint Magic = 0x756E636F;
    private const int HeaderSize = 0x1C;
    private const int RotationSize = 8;
    private const int VectorSize = 12;

    internal sealed record Channel(byte JointId, NdsAnimationKey[] Samples);

    internal sealed record Clip(int FrameCount, Channel[] Rotations, Channel[] Translations, Channel[] Scales);

    /// <summary>Detached bank metadata; reading it never decodes frame samples or owns the source stream.</summary>
    internal sealed class BankIndex(int frameSize, int payloadOffset, int[] frameEnds,
        int[] frameCounts, byte[] rotations, byte[] translations, byte[] scales)
    {
        internal int FrameSize { get; } = frameSize;
        internal int PayloadOffset { get; } = payloadOffset;
        internal IReadOnlyList<int> FrameEnds { get; } = Array.AsReadOnly(frameEnds);
        internal IReadOnlyList<int> FrameCounts { get; } = Array.AsReadOnly(frameCounts);
        internal IReadOnlyList<byte> RotationJointIds { get; } = Array.AsReadOnly(rotations);
        internal IReadOnlyList<byte> TranslationJointIds { get; } = Array.AsReadOnly(translations);
        internal IReadOnlyList<byte> ScaleJointIds { get; } = Array.AsReadOnly(scales);
    }

    /// <summary>Reads the complete physical interval table and per-kind joint IDs, without sampling any clip.</summary>
    /// <remarks>
    ///     The original tables end when their cumulative frame count consumes the payload exactly.
    ///     Zero words between that endpoint and the aligned payload are padding, not additional clips.
    ///     Playback sample counts and time remain external to this bank.
    /// </remarks>
    internal static bool TryReadIndex(Stream input, [NotNullWhen(true)] out BankIndex? index,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        token.ThrowIfCancellationRequested();
        index = null;
        if (!input.CanRead || !input.CanSeek || input.Length < HeaderSize)
        {
            return false;
        }

        Span<byte> header = stackalloc byte[HeaderSize];
        input.Position = 0;
        input.ReadExactly(header);
        if (BinaryPrimitives.ReadUInt32LittleEndian(header) != Magic)
        {
            return false;
        }

        var rotations = Word(header, 4);
        var translations = Word(header, 8);
        var scales = Word(header, 12);
        if (!ValidChannelCount(rotations) || !ValidChannelCount(translations) || !ValidChannelCount(scales))
        {
            return false;
        }

        var jointCount = rotations + translations + scales;
        var frameSize = Word(header, 16);
        var table = Word(header, 20);
        var payload = Word(header, 24);
        if (jointCount == 0 || frameSize != rotations * RotationSize + (translations + scales) * VectorSize ||
            table < HeaderSize + jointCount || payload > input.Length || payload <= table ||
            (payload - table) % sizeof(int) != 0)
        {
            return false;
        }

        var payloadSize = input.Length - payload;
        if (payloadSize % frameSize != 0 || payloadSize / frameSize is <= 0 or > int.MaxValue)
        {
            return false;
        }

        var ids = new byte[jointCount];
        input.Position = HeaderSize;
        input.ReadExactly(ids);
        input.Position = table;
        var totalFrames = (int)(payloadSize / frameSize);
        var ends = new List<int>();
        var counts = new List<int>();
        var previous = 0;
        Span<byte> word = stackalloc byte[sizeof(int)];
        while (input.Position < payload)
        {
            token.ThrowIfCancellationRequested();
            input.ReadExactly(word);
            var end = Word(word, 0);
            if (previous == totalFrames)
            {
                if (end != 0)
                {
                    return false;
                }
                continue;
            }
            if (end < previous || end > totalFrames)
            {
                return false;
            }
            ends.Add(end);
            counts.Add(end - previous);
            previous = end;
        }
        if (previous != totalFrames)
        {
            return false;
        }

        token.ThrowIfCancellationRequested();
        index = new BankIndex(frameSize, payload, [.. ends], [.. counts], ids[..rotations],
            ids[rotations..(rotations + translations)], ids[(rotations + translations)..]);
        return true;
    }

    /// <summary>Reads only the requested physical clip and keeps its original per-kind joint IDs.</summary>
    /// <remarks>The menu's playback clock is external and can hold the last stored frame.</remarks>
    internal static bool TryReadClip(Stream input, int index, [NotNullWhen(true)] out Clip? clip,
        CancellationToken token = default)
    {
        clip = null;
        if (!TryReadIndex(input, out var bank, token) || (uint)index >= (uint)bank.FrameCounts.Count ||
            bank.FrameCounts[index] == 0)
        {
            return false;
        }

        var frames = bank.FrameCounts[index];
        var firstFrame = index == 0 ? 0 : bank.FrameEnds[index - 1];
        var rotationChannels = CreateChannels(bank.RotationJointIds, frames);
        var translationChannels = CreateChannels(bank.TranslationJointIds, frames);
        var scaleChannels = CreateChannels(bank.ScaleJointIds, frames);

        var sample = new byte[bank.FrameSize];
        input.Position = bank.PayloadOffset + (long)firstFrame * bank.FrameSize;
        for (var frame = 0; frame < frames; frame++)
        {
            token.ThrowIfCancellationRequested();
            input.ReadExactly(sample);
            var at = 0;
            foreach (var channel in rotationChannels)
            {
                channel.Samples[frame] = new NdsAnimationKey(frame, 0,
                    BinaryPrimitives.ReadInt16LittleEndian(sample.AsSpan(at)),
                    BinaryPrimitives.ReadInt16LittleEndian(sample.AsSpan(at + 2)),
                    BinaryPrimitives.ReadInt16LittleEndian(sample.AsSpan(at + 4)),
                    BinaryPrimitives.ReadInt16LittleEndian(sample.AsSpan(at + 6)));
                at += RotationSize;
            }
            ReadVectors(translationChannels, sample, frame, ref at);
            ReadVectors(scaleChannels, sample, frame, ref at);
        }

        clip = new Clip(frames, rotationChannels, translationChannels, scaleChannels);
        return true;
    }

    private static bool ValidChannelCount(int count) => (uint)count <= byte.MaxValue + 1u;

    private static int Word(ReadOnlySpan<byte> source, int offset) =>
        BinaryPrimitives.ReadInt32LittleEndian(source[offset..]);

    private static Channel[] CreateChannels(IReadOnlyList<byte> ids, int frames)
    {
        var channels = new Channel[ids.Count];
        for (var index = 0; index < ids.Count; index++)
        {
            channels[index] = new Channel(ids[index], new NdsAnimationKey[frames]);
        }
        return channels;
    }

    private static void ReadVectors(Channel[] channels, ReadOnlySpan<byte> sample, int frame, ref int offset)
    {
        foreach (var channel in channels)
        {
            channel.Samples[frame] = new NdsAnimationKey(frame, 0, Word(sample, offset), Word(sample, offset + 4),
                Word(sample, offset + 8), 0);
            offset += VectorSize;
        }
    }
}
