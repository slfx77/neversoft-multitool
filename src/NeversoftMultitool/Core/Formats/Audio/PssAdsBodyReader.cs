// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Reads bounded original ADS body windows and virtual ADPCM lanes without copying whole channels or PCM.</summary>
/// <remarks>The existing snapshot remains owned by PssAudioExtractor. Access is synchronous and serialized.
/// Channel caches cover physical body windows; arbitrary interleave boundaries do not reset predictor history.</remarks>
internal sealed class PssAdsBodyReader
{
    private const int WindowBytes = 64 * 1024;
    private const int BodyOffset = 0x28;
    private readonly Stream _input;
    private readonly int _channels;
    private readonly int _interleave;
    private readonly (byte[] Bytes, long Offset, int Count)[] _windows;

    /// <summary>Borrows the validated selected ADS snapshot with one fixed-size cache per admitted channel.</summary>
    /// <param name="input">The original seekable ADS snapshot cursor; this reader never closes it.</param>
    /// <param name="length">The declared body clamped to the available positive extent.</param>
    /// <param name="channels">The validated original channel count, at most eight.</param>
    /// <param name="interleave">The validated multichannel interleave or unchanged mono value.</param>
    internal PssAdsBodyReader(Stream input, int length, int channels, int interleave)
    {
        _input = input;
        Length = length;
        _channels = channels;
        _interleave = interleave;
        _windows = new (byte[], long, int)[channels];
        for (var channel = 0; channel < channels; channel++)
        {
            _windows[channel] = (new byte[Math.Min(WindowBytes, length)], -1, 0);
        }
    }

    /// <summary>Gets the original positive body extent, excluding all selected trailing bytes beyond its declaration.</summary>
    internal int Length { get; }

    /// <summary>Counts the exact legacy PCM pair extent from layout alone without rereading or iterating over the body.</summary>
    /// <param name="cancellationToken">Cancels metadata/preflight admission before the at-most-eight-channel arithmetic.</param>
    /// <returns>The original interleaved sample count, including odd-interleave overlaps and unavailable-tail omissions.</returns>
    /// <remarks>Each full group contributes Channels * ceil(Interleave/2) pairs. For odd interleave, the last lane's
    /// final pair borrows the next group's first byte, so exactly one pair is missing only when a full group ends at EOF.
    /// A partial group's lane contributes clamp(floor((remainder-laneOffset)/2), 0, ceil(Interleave/2)).</remarks>
    internal long CountPcmSamples(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_channels == 1 || _interleave <= 0)
        {
            return Length / sizeof(short);
        }
        var groupBytes = (long)_channels * _interleave;
        var completeGroups = Length / groupBytes;
        var remainder = Length % groupBytes;
        var pairsPerLane = ((long)_interleave + 1) / sizeof(short);
        var samples = completeGroups * _channels * pairsPerLane;
        for (var channel = 0; channel < _channels; channel++)
        {
            var available = remainder - (long)channel * _interleave;
            samples += Math.Clamp(available / sizeof(short), 0, pairsPerLane);
        }
        if ((_interleave & 1) != 0 && remainder == 0 && completeGroups > 0)
        {
            samples--;
        }
        return samples;
    }

    /// <summary>Counts the same complete blocks through each lane's first end-marked block without decoding PCM.</summary>
    /// <param name="cancellationToken">Checked around every bounded range read and block.</param>
    /// <returns>Decoded frame counts per channel; incomplete final blocks remain excluded.</returns>
    internal long[] CountAdpcmFrames(CancellationToken cancellationToken)
    {
        var frames = new long[_channels];
        Span<byte> block = stackalloc byte[SpuAdpcm.BlockSize];
        for (var channel = 0; channel < _channels; channel++)
        {
            var blocks = GetChannelLength(channel) / SpuAdpcm.BlockSize;
            for (long index = 0; index < blocks; index++)
            {
                ReadChannel(channel, index * SpuAdpcm.BlockSize, block, cancellationToken);
                frames[channel] += SpuAdpcm.SamplesPerBlock;
                if ((block[1] & SpuAdpcm.FlagEnd) != 0)
                {
                    break;
                }
            }
        }
        return frames;
    }

    /// <summary>Emits original PCM16 pair order, retaining odd-interleave cross-boundary samples and skipped missing lanes.</summary>
    /// <param name="output">The borrowed destination after its already validated shared WAV header.</param>
    /// <param name="cancellationToken">Checked around every bounded read/write and source frame.</param>
    internal void WritePcm16(Stream output, CancellationToken cancellationToken)
    {
        var bytes = new byte[WindowBytes];
        var written = 0;
        Span<byte> sample = stackalloc byte[sizeof(short)];
        var frameSize = _channels == 1 || _interleave <= 0 ? Length : (long)_channels * _interleave;
        var channelInterleave = _channels == 1 || _interleave <= 0 ? Length : _interleave;
        for (long frameBase = 0; frameBase < Length; frameBase += frameSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (long sampleOffset = 0; sampleOffset < channelInterleave; sampleOffset += sizeof(short))
            {
                var wroteSample = false;
                for (var channel = 0; channel < _channels; channel++)
                {
                    var position = frameBase + (long)channel * channelInterleave + sampleOffset;
                    if (position + 1 >= Length)
                    {
                        continue;
                    }
                    ReadBody(channel, position, sample, cancellationToken);
                    sample.CopyTo(bytes.AsSpan(written, sizeof(short)));
                    written += sizeof(short);
                    wroteSample = true;
                    if (written == bytes.Length)
                    {
                        Flush(output, bytes, ref written, cancellationToken);
                    }
                }
                if (!wroteSample)
                {
                    break;
                }
            }
        }
        Flush(output, bytes, ref written, cancellationToken);
    }

    /// <summary>Uses existing SPU block math with lane histories and pads shorter channels to the original longest timeline.</summary>
    /// <param name="output">The borrowed destination following its shared WAV header.</param>
    /// <param name="frames">Each lane's validated first-end frame count.</param>
    /// <param name="cancellationToken">Checked around bounded reads, decoding and output writes.</param>
    internal void WriteAdpcm(Stream output, long[] frames, CancellationToken cancellationToken)
    {
        var maximum = frames.Max();
        var previous1 = new int[_channels];
        var previous2 = new int[_channels];
        var decoded = new short[_channels * SpuAdpcm.SamplesPerBlock];
        var bytes = new byte[WindowBytes];
        var written = 0;
        Span<byte> block = stackalloc byte[SpuAdpcm.BlockSize];
        for (long frame = 0; frame < maximum; frame += SpuAdpcm.SamplesPerBlock)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (var channel = 0; channel < _channels; channel++)
            {
                var samples = decoded.AsSpan(channel * SpuAdpcm.SamplesPerBlock, SpuAdpcm.SamplesPerBlock);
                if (frame >= frames[channel])
                {
                    samples.Clear();
                    continue;
                }
                ReadChannel(channel, frame / SpuAdpcm.SamplesPerBlock * SpuAdpcm.BlockSize, block, cancellationToken);
                SpuAdpcm.DecodeBlock(block, ref previous1[channel], ref previous2[channel], samples);
            }
            for (var sample = 0; sample < SpuAdpcm.SamplesPerBlock; sample++)
            {
                for (var channel = 0; channel < _channels; channel++)
                {
                    BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(written, sizeof(short)),
                        decoded[channel * SpuAdpcm.SamplesPerBlock + sample]);
                    written += sizeof(short);
                    if (written == bytes.Length)
                    {
                        Flush(output, bytes, ref written, cancellationToken);
                    }
                }
            }
        }
        Flush(output, bytes, ref written, cancellationToken);
    }

    /// <summary>Gets the exact virtual lane extent, including its final partial interleave chunk.</summary>
    /// <param name="channel">A validated lane index.</param>
    /// <returns>Bytes supplied to the original lane decoder before its incomplete-block truncation.</returns>
    private long GetChannelLength(int channel)
    {
        if (_channels == 1 || _interleave <= 0)
        {
            return Length;
        }
        var frameSize = (long)_channels * _interleave;
        return Length / frameSize * _interleave
            + Math.Clamp(Length % frameSize - (long)channel * _interleave, 0, _interleave);
    }

    /// <summary>Stitches a virtual ADPCM block across arbitrary physical interleave boundaries.</summary>
    /// <param name="channel">The original channel index whose predictor state remains with the caller.</param>
    /// <param name="offset">The complete block's virtual lane offset.</param>
    /// <param name="destination">The borrowed exact block window.</param>
    /// <param name="cancellationToken">The original conversion or probe token.</param>
    private void ReadChannel(int channel, long offset, Span<byte> destination, CancellationToken cancellationToken)
    {
        while (!destination.IsEmpty)
        {
            var chunkOffset = _channels == 1 || _interleave <= 0 ? offset : offset % _interleave;
            var physical = _channels == 1 || _interleave <= 0 ? offset
                : offset / _interleave * ((long)_channels * _interleave) + (long)channel * _interleave + chunkOffset;
            var count = _channels == 1 || _interleave <= 0 ? destination.Length
                : (int)Math.Min(destination.Length, _interleave - chunkOffset);
            ReadBody(channel, physical, destination[..count], cancellationToken);
            offset += count;
            destination = destination[count..];
        }
    }

    /// <summary>Reads an exact physical body window through a bounded cache, explicitly positioning each serialized refill.</summary>
    /// <param name="channel">The cache lane, independently retained while accesses remain serialized.</param>
    /// <param name="offset">The validated zero-based byte position in the clamped body.</param>
    /// <param name="destination">The borrowed sample/block window, including allowed PCM interleave overlaps.</param>
    /// <param name="cancellationToken">Checked before/after snapshot access.</param>
    private void ReadBody(int channel, long offset, Span<byte> destination, CancellationToken cancellationToken)
    {
        ref var window = ref _windows[channel];
        while (!destination.IsEmpty)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (offset < window.Offset || offset >= window.Offset + window.Count)
            {
                window.Offset = offset / WindowBytes * WindowBytes;
                var windowCount = (int)Math.Min(window.Bytes.Length, Length - window.Offset);
                window.Count = 0; // A failed/canceled refill never publishes partial cached bytes to another attempt.
                _input.Position = BodyOffset + window.Offset;
                _input.ReadExactly(window.Bytes.AsSpan(0, windowCount));
                cancellationToken.ThrowIfCancellationRequested();
                window.Count = windowCount;
            }
            var inside = (int)(offset - window.Offset);
            var count = Math.Min(destination.Length, window.Count - inside);
            window.Bytes.AsSpan(inside, count).CopyTo(destination);
            offset += count;
            destination = destination[count..];
        }
    }

    /// <summary>Writes only completed bounded PCM bytes, leaving direct partial-output policy with the existing caller.</summary>
    /// <param name="output">The caller-owned WAV file.</param>
    /// <param name="bytes">The reusable PCM serialization buffer.</param>
    /// <param name="written">The valid prefix, reset only after a successful write.</param>
    /// <param name="cancellationToken">The original token checked before/after writing.</param>
    private static void Flush(Stream output, byte[] bytes, ref int written, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (written != 0)
        {
            output.Write(bytes.AsSpan(0, written));
            written = 0;
        }
        cancellationToken.ThrowIfCancellationRequested();
    }
}
