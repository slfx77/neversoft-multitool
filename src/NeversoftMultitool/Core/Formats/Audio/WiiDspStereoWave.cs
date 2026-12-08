using System.Buffers.Binary;
using NeversoftMultitool.Core.BinaryIO;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Writes one stereo pass from an original runtime-owned left and right DSP pair.</summary>
internal static class WiiDspStereoWave
{
    private const int FramesPerBlock = 1024;

    internal static WiiDspAudioProbeResult ReadChannelHeaders(Stream left, Stream right, CancellationToken token)
    {
        var leftHeader = WiiDspAudio.ReadProfileHeader(left, token);
        var rightHeader = WiiDspAudio.ReadProfileHeader(right, token);
        RequireMatchingChannels(leftHeader.SampleRate, leftHeader.SampleCount, rightHeader.SampleRate,
            rightHeader.SampleCount);
        return leftHeader;
    }

    /// <summary>Validates both seekable inputs before writing and leaves all three streams open.</summary>
    internal static void Write(Stream destination, Stream left, Stream right, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        if (ReferenceEquals(left, right) || ReferenceEquals(destination, left) || ReferenceEquals(destination, right))
        {
            throw new ArgumentException("Stereo DSP output requires independent input and destination cursors.");
        }

        var leftSource = new DspAudioSource(left, leaveOpen: true, cancellationToken: token);
        try
        {
            var rightSource = new DspAudioSource(right, leaveOpen: true, cancellationToken: token);
            try
            {
                var frames = leftSource.FrameCount!.Value;
                RequireMatchingChannels(leftSource.SampleRate, frames, rightSource.SampleRate, rightSource.FrameCount);

                token.ThrowIfCancellationRequested();
                WavWriter.WritePcm16Header(destination, leftSource.SampleRate, 2, frames);
                WriteSamples(destination, leftSource, rightSource, frames, token);
            }
            finally
            {
                rightSource.DisposeAsync().GetAwaiter().GetResult();
            }
        }
        finally
        {
            leftSource.DisposeAsync().GetAwaiter().GetResult();
        }
    }

    private static void RequireMatchingChannels(int leftRate, long leftFrames, int rightRate, long? rightFrames)
    {
        if (leftRate != rightRate || leftFrames != rightFrames)
        {
            throw new InvalidDataException("The original DSP channels disagree on sample rate or frame count.");
        }
    }

    private static void WriteSamples(Stream destination, DspAudioSource left, DspAudioSource right, long remaining,
        CancellationToken token)
    {
        var leftPcm = new float[FramesPerBlock];
        var rightPcm = new float[FramesPerBlock];
        Span<byte> block = stackalloc byte[FramesPerBlock * 2 * sizeof(short)];
        while (remaining > 0)
        {
            var count = (int)Math.Min(FramesPerBlock, remaining);
            var leftCount = left.ReadAsync(leftPcm.AsMemory(0, count), token).GetAwaiter().GetResult();
            var rightCount = right.ReadAsync(rightPcm.AsMemory(0, count), token).GetAwaiter().GetResult();
            if (leftCount != count || rightCount != count)
            {
                throw new EndOfStreamException("A DSP channel ended before the declared stereo extent.");
            }

            for (var frame = 0; frame < count; frame++)
            {
                var offset = frame * 2 * sizeof(short);
                // The mono cursor divides signed 16-bit PCM by 2^15 exactly.
                BinaryPrimitives.WriteInt16LittleEndian(block[offset..], (short)(leftPcm[frame] * 32768f));
                BinaryPrimitives.WriteInt16LittleEndian(block[(offset + sizeof(short))..],
                    (short)(rightPcm[frame] * 32768f));
            }

            token.ThrowIfCancellationRequested();
            destination.Write(block[..(count * 2 * sizeof(short))]);
            remaining -= count;
        }

        token.ThrowIfCancellationRequested();
    }
}
