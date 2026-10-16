namespace NeversoftMultitool.Core.BinaryIO;

/// <summary>
///     Decodes LZSS (Lempel-Ziv-Storer-Szymanski) compressed data.
///     Ported from Neversoft's THUG source: Core/compress.cpp and Sys/File/PRE.cpp.
///     Used in PRE v3 archives (THPS3 through THAW, 2001–2005).
/// </summary>
public static class LzssDecoder
{
    /// <summary>
    ///     Decompresses LZSS-encoded data.
    /// </summary>
    /// <param name="compressed">The compressed input bytes.</param>
    /// <param name="decompressedSize">Expected output size in bytes.</param>
    /// <returns>Decompressed byte array of exactly <paramref name="decompressedSize" /> bytes.</returns>
    public static byte[] Decode(ReadOnlySpan<byte> compressed, int decompressedSize)
    {
        return Decode(compressed, decompressedSize, out _);
    }

    /// <summary>
    ///     Decompresses LZSS-encoded data and reports how many input bytes the
    ///     decoder consumed, so a caller can check that a stream closes on its
    ///     payload rather than trusting a length.
    /// </summary>
    public static byte[] Decode(ReadOnlySpan<byte> compressed, int decompressedSize, out int consumed)
    {
        var output = new byte[decompressedSize];
        var state = new LzssDecodeState(compressed, output);
        state.Decode(decompressedSize);
        consumed = checked((int)state.Consumed);
        return output;
    }

    /// <summary>Decodes an exact-size LZSS payload into a borrowed stream with fixed-size I/O and history buffers.</summary>
    /// <param name="compressed">Readable borrowed input positioned at the encoded payload.</param>
    /// <param name="output">Writable borrowed destination; failure may leave partial decoded content.</param>
    /// <param name="decompressedSize">The exact nonnegative decoded byte count.</param>
    /// <returns>Logical encoded bytes consumed, excluding up to one bounded input buffer of lookahead.</returns>
    /// <exception cref="ArgumentNullException">Either borrowed stream is null.</exception>
    /// <exception cref="ArgumentException">The input cannot read or the output cannot write.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The decoded byte count is negative.</exception>
    /// <exception cref="InvalidDataException">The encoded grammar ends before the declared output size.</exception>
    /// <remarks>
    ///     Neither stream is disposed, rewound or flushed. A zero target performs no reads or writes.
    ///     Decoding stops at the target, including inside a match, without rejecting trailing encoded bytes.
    ///     Physical lookahead advances the input beyond the logical consumed count; callers that require the
    ///     complete stored extent must separately drain their bounded encoded range before publication.
    /// </remarks>
    public static long DecodeTo(Stream compressed, Stream output, int decompressedSize)
    {
        ArgumentNullException.ThrowIfNull(compressed);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentOutOfRangeException.ThrowIfNegative(decompressedSize);
        if (!compressed.CanRead)
        {
            throw new ArgumentException("The compressed input must be readable.", nameof(compressed));
        }
        if (!output.CanWrite)
        {
            throw new ArgumentException("The decoded output must be writable.", nameof(output));
        }
        var state = new LzssDecodeState(compressed, output);
        state.Decode(decompressedSize);
        return state.Consumed;
    }

    /// <summary>
    ///     Decompresses a headerless LZSS stream until the input is exhausted.
    ///     Xbox 360 THAW ships whole-file LZSS-wrapped .pak.xen/.pab.xen with no
    ///     declared output size, so the decoder runs to end-of-input instead of
    ///     to a target length. Same ring-buffer semantics as
    ///     <see cref="Decode(ReadOnlySpan{byte}, int)" />.
    /// </summary>
    /// <param name="compressed">The complete borrowed headerless encoded bytes.</param>
    /// <returns>All decoded complete tokens before EOF; an incomplete final token is ignored.</returns>
    public static byte[] DecodeToEnd(ReadOnlySpan<byte> compressed)
    {
        using var output = new MemoryStream(compressed.Length * 2);
        var state = new LzssDecodeState(compressed, output);
        state.DecodeToEnd();
        return output.ToArray();
    }

    /// <summary>Decodes a headerless LZSS payload to EOF using fixed-size input, output and history buffers.</summary>
    /// <param name="compressed">Readable borrowed input positioned at the complete encoded payload.</param>
    /// <param name="output">Writable borrowed destination; failure may leave a decoded prefix.</param>
    /// <param name="cancellationToken">Cancels before decoding and between bounded input/output operations.</param>
    /// <returns>The number of decoded bytes written to the destination.</returns>
    /// <exception cref="ArgumentNullException">Either borrowed stream is null.</exception>
    /// <exception cref="ArgumentException">The input cannot read or the output cannot write.</exception>
    /// <exception cref="OperationCanceledException">The caller cancels decoding.</exception>
    /// <exception cref="IOException">Reading or writing the borrowed streams fails.</exception>
    /// <exception cref="OverflowException">The decoded byte count exceeds the supported signed 64-bit range.</exception>
    /// <remarks>
    ///     A trailing flag, missing literal or incomplete match returns the decoded prefix, matching the
    ///     existing headerless array API. Successful decoding consumes the input through EOF. Neither
    ///     stream is disposed, rewound or flushed; input and output need not support seeking or lengths.
    ///     The exact-size overloads retain their strict truncation behavior.
    /// </remarks>
    public static long DecodeToEnd(Stream compressed, Stream output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(compressed);
        ArgumentNullException.ThrowIfNull(output);
        cancellationToken.ThrowIfCancellationRequested();
        if (!compressed.CanRead)
        {
            throw new ArgumentException("The compressed input must be readable.", nameof(compressed));
        }
        if (!output.CanWrite)
        {
            throw new ArgumentException("The decoded output must be writable.", nameof(output));
        }
        var state = new LzssDecodeState(compressed, output, cancellationToken);
        return state.DecodeToEnd();
    }
}
