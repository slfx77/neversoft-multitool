namespace NeversoftMultitool.Core.Formats.Animation;

/// <summary>
///     Decompresses a single channel of PS1-era Neversoft character animation data.
///     Mechanical port of <c>DecompressStream</c> from the THPS2 PSX prototype
///     decompilation
///     (<c>\\wsl.localhost\Ubuntu\home\slfx77\thps2-psx-proto\src\DECOMP.cpp</c>,
///     lines 37–250). One stream produces <c>streamLength</c> 16-bit signed
///     samples scattered through the destination buffer with a writer-controlled
///     stride, so 6 channels × N bones can be filled into a single buffer by
///     consecutive calls at staggered start offsets.
///     Wire format (per stream):
///     <list type="bullet">
///         <item>1 header byte: high nibble = numSegments − 1, low nibble = mode (0..15).</item>
///         <item>Mode 0: 16-bit endpoints; segments linearly interpolated.</item>
///         <item>Modes 1..13: 16-bit start, then bit-packed deltas (bit width = mode + 1).</item>
///         <item>Mode 14: single 16-bit value repeated.</item>
///         <item>Mode 15: no payload (output = zeros).</item>
///     </list>
/// </summary>
internal static class PsxAnimDecompressor
{
    /// <summary>
    ///     Decompresses one channel into <paramref name="dst" />, writing
    ///     <paramref name="streamLength" /> samples at indices
    ///     <c>0, step, 2·step, …, (streamLength−1)·step</c>.
    /// </summary>
    /// <param name="src">Compressed bytes; reading begins at offset 0.</param>
    /// <param name="dst">Destination buffer in s16 elements (NOT bytes).</param>
    /// <param name="step">Stride in s16 elements between consecutive samples.</param>
    /// <param name="streamLength">Number of samples to emit (typically frame count).</param>
    /// <returns>Number of <paramref name="src" /> bytes consumed.</returns>
    public static int Decompress(ReadOnlySpan<byte> src, Span<short> dst, int step, int streamLength)
    {
        if (src.IsEmpty)
        {
            throw new InvalidDataException("PSX animation compressed stream is missing its header");
        }

        var srcIdx = 0;
        var header = src[srcIdx++];
        var numSegments = (header >> 4) + 1;
        var mode = header & 0xF;

        int segLength;
        int remainder;
        if (numSegments >= 2)
        {
            segLength = (streamLength - 1) / numSegments;
            remainder = streamLength - (segLength * numSegments + 1);
        }
        else
        {
            segLength = streamLength - 1;
            remainder = 0;
        }

        switch (mode)
        {
            case 0:
                srcIdx = ModeLinearInterp16(src, srcIdx, dst, step, numSegments, segLength, remainder);
                break;
            case 14:
                srcIdx = ModeRepeatConstant(src, srcIdx, dst, step, streamLength);
                break;
            case 15:
                EmitZeros(dst, step, streamLength);
                break;
            default:
                if (mode is >= 1 and <= 13)
                {
                    srcIdx = ModeBitPackedDelta(src, srcIdx, dst, step, mode + 1, numSegments, segLength, remainder);
                }

                break;
        }

        return srcIdx;
    }

    // Mode 15: every output sample is zero. No payload.
    private static void EmitZeros(Span<short> dst, int step, int streamLength)
    {
        var idx = 0;
        for (var i = 0; i < streamLength; i++)
        {
            dst[idx] = 0;
            idx += step;
        }
    }

    // Mode 0: pairs of u16 endpoints; segments linearly interpolated.
    // The engine writes (numSegments - 1) truncated interpolation steps and
    // then writes the endpoint exactly. That final exact endpoint matters when
    // delta is not evenly divisible by numSegments.
    private static int ModeLinearInterp16(
        ReadOnlySpan<byte> src, int srcIdx, Span<short> dst,
        int step, int numSegments, int segLength, int remainder)
    {
        var prev = ReadInt16Le(src, srcIdx);
        srcIdx += 2;
        var dstIdx = 0;
        dst[dstIdx] = (short)prev;
        dstIdx += step;

        for (var seg = 0; seg < segLength; seg++)
        {
            var endpoint = ReadInt16Le(src, srcIdx);
            srcIdx += 2;
            var delta = endpoint - prev;

            for (var k = 0; k < numSegments - 1; k++)
            {
                prev = (short)(prev + (short)(delta / numSegments));
                dst[dstIdx] = (short)prev;
                dstIdx += step;
            }

            prev = endpoint;
            dst[dstIdx] = (short)prev;
            dstIdx += step;
        }

        if (remainder > 0)
        {
            var endpoint = ReadInt16Le(src, srcIdx);
            srcIdx += 2;
            var delta = endpoint - prev;

            // Remainder writes (remainder - 1) interpolated + 1 endpoint =
            // `remainder` samples total. The endpoint sample IS written here
            // because there's no next iteration to absorb it.
            for (var k = 0; k < remainder - 1; k++)
            {
                prev = (short)(prev + (short)(delta / remainder));
                dst[dstIdx] = (short)prev;
                dstIdx += step;
            }

            dst[dstIdx] = (short)endpoint;
        }

        return srcIdx;
    }

    // Modes 1..13: 16-bit initial sample, then bit-packed signed deltas with
    // bitWidth = mode + 1. Like mode 0, each full segment writes
    // (numSegments - 1) interpolation steps and then the exact endpoint.
    private static int ModeBitPackedDelta(
        ReadOnlySpan<byte> src, int srcIdx, Span<short> dst,
        int step, int bitWidth, int numSegments, int segLength, int remainder)
    {
        var prev = ReadInt16Le(src, srcIdx);
        srcIdx += 2;
        var dstIdx = 0;
        dst[dstIdx] = (short)prev;
        dstIdx += step;

        var bitOff = 0; // bit offset within current byte (0..7)
        var byteIdx = srcIdx;

        for (var seg = 0; seg < segLength; seg++)
        {
            var delta = ReadSignedBits(src, ref byteIdx, ref bitOff, bitWidth);
            // Engine (DECOMP.cpp 0x80023B38) computes the segment endpoint from
            // the segment-START value BEFORE the interpolation writes, then
            // snaps to it: endpoint = start + delta, interp steps of
            // trunc(delta/numSegments) walk toward it. Adding delta to the
            // interp-accumulated value instead overshoots each segment by
            // ~(numSegments-1)/numSegments·delta and compounds across segments
            // (spidey.psx pelvis: 153° single-frame snap from one -1739 delta
            // at expansion factor 11).
            var stepValue = (short)(delta / numSegments);
            var endpoint = (short)(prev + delta);
            // The engine accumulates the interp value as a raw int (casting
            // only on write) and re-sign-extends via the endpoint assignment.
            for (var k = 0; k < numSegments - 1; k++)
            {
                prev += stepValue;
                dst[dstIdx] = (short)prev;
                dstIdx += step;
            }

            prev = endpoint;
            dst[dstIdx] = (short)prev;
            dstIdx += step;
        }

        if (remainder > 0)
        {
            var delta = ReadSignedBits(src, ref byteIdx, ref bitOff, bitWidth);
            var stepValue = (short)(delta / remainder);
            var endpoint = (short)(prev + delta);
            // Remainder writes (remainder - 1) interpolated + 1 endpoint = `remainder`
            // samples total. The endpoint IS written here (no next iter to absorb).
            for (var k = 0; k < remainder - 1; k++)
            {
                prev += stepValue;
                dst[dstIdx] = (short)prev;
                dstIdx += step;
            }

            dst[dstIdx] = endpoint;
        }

        // If we ended mid-byte, the next stream starts on the following byte.
        if (bitOff != 0)
        {
            byteIdx++;
        }

        return byteIdx;
    }

    // Mode 14: write a single u16 LE constant for every sample.
    private static int ModeRepeatConstant(
        ReadOnlySpan<byte> src, int srcIdx, Span<short> dst, int step, int streamLength)
    {
        var value = ReadInt16Le(src, srcIdx);
        srcIdx += 2;

        var dstIdx = 0;
        for (var i = 0; i < streamLength; i++)
        {
            dst[dstIdx] = (short)value;
            dstIdx += step;
        }

        return srcIdx;
    }

    /// <summary>
    ///     Read a signed bit-packed integer from a byte stream. Reads exactly
    ///     <paramref name="bitWidth" /> bits starting at <c>(byteIdx, bitOff)</c>,
    ///     advances both, and sign-extends the result from <paramref name="bitWidth" />
    ///     to 32 bits.
    /// </summary>
    private static int ReadSignedBits(ReadOnlySpan<byte> src, ref int byteIdx, ref int bitOff, int bitWidth)
    {
        // The engine extracts from a big-endian 24-bit CPU window. Bytes below the
        // field are immaterial and can belong to the *next* chunk on the disc.
        var required = (bitOff + bitWidth + 7) >> 3;
        if (byteIdx < 0 || byteIdx > src.Length - required)
        {
            throw new InvalidDataException(
                $"PSX animation compressed stream is truncated at byte {byteIdx}; need {required} bytes for the packed field.");
        }
        var window = (uint)src[byteIdx] << 16;
        if (required >= 2) window |= (uint)src[byteIdx + 1] << 8;
        if (required == 3) window |= src[byteIdx + 2];

        var shifted = (window << (bitOff + 8)) >> (32 - bitWidth);
        var value = (int)shifted;

        // Sign-extend from bitWidth.
        var signBit = 1 << (bitWidth - 1);
        if ((value & signBit) != 0)
        {
            value |= -1 << bitWidth;
        }

        var nextBit = bitOff + bitWidth;
        byteIdx += nextBit >> 3;
        bitOff = nextBit & 7;
        return value;
    }

    private static int ReadInt16Le(ReadOnlySpan<byte> src, int idx)
    {
        if (idx < 0 || idx > src.Length - 2)
        {
            throw new InvalidDataException(
                $"PSX animation compressed stream is truncated at byte {idx}; need 2 bytes");
        }

        return (short)(src[idx] | (src[idx + 1] << 8));
    }
}
