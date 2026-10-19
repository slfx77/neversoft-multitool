using System.Buffers.Binary;
using System.IO.Compression;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.IO;

namespace NeversoftMultitool.Core.Formats.Gob;

/// <summary>
///     Per-chunk compression for the DS GOB container. The codec byte is an ASCII
///     character: <c>'0'</c> stores the chunk verbatim and <c>'z'</c> compresses it.
///     The <c>'z'</c> framing looks like zlib and is not: a <c>78 9C</c> header and a
///     deflate body, but the 4-byte big-endian trailer is an Adler-32 **seeded with
///     0 instead of 1**. A stock <see cref="ZLibStream" /> therefore inflates the body
///     correctly and then fails its trailing check — which is why an earlier pass at
///     this format concluded the stored length must be padded or chained. It is not;
///     the length is exact and only the seed differs. Verified on all 11,595 compressed
///     chunks in the three carts.
///     The same seed-0 Adler is used for the index's per-chunk checksum array, there
///     over the STORED (still-compressed) bytes — 41,643/41,643 exact — so every read
///     gets an integrity check for free.
/// </summary>
internal static class GobCodec
{
    /// <summary>Chunk is stored verbatim.</summary>
    public const byte Stored = (byte)'0';

    /// <summary>Chunk is `78 9C` + raw deflate + seed-0 Adler-32 trailer.</summary>
    public const byte Zlib = (byte)'z';

    private const int ZlibOverhead = 6; // 2-byte header + 4-byte trailer
    private const int CopyBufferSize = 64 * 1024;

    public static bool IsKnownCodec(byte codec)
    {
        return codec is Stored or Zlib;
    }

    /// <summary>
    ///     Decodes one chunk's stored bytes, verifying the index checksum first and,
    ///     for a compressed chunk, the decompressed trailer afterwards.
    ///     <paramref name="maxLength" /> bounds the output (the owning file's declared
    ///     size), so a malformed stream cannot inflate without limit.
    /// </summary>
    public static byte[] Decode(in GobChunk chunk, byte[] stored, long maxLength, string what)
    {
        // This compatibility API deliberately returns a complete owned array; production copy and sniff paths do not.
        var capturedChunk = chunk with { Offset = 0, StoredSize = (uint)stored.Length };
        return WithDecoded(capturedChunk, GobArchive.CreateReader(stored), maxLength, what, source =>
        {
            using var output = new MemoryStream();
            CopyTo(source, output, CancellationToken.None);
            return output.ToArray();
        }, CancellationToken.None);
    }

    /// <summary>Copies one completely validated chunk without retaining encoded or decoded chunk arrays.</summary>
    /// <param name="chunk">The original validated chunk record, including its stored extent and checksum.</param>
    /// <param name="read">A borrowed exact-range reader, retained and unchanged until copying completes.</param>
    /// <param name="maxLength">The remaining declared logical-file length.</param>
    /// <param name="what">The original chunk diagnostic identity.</param>
    /// <param name="destination">A borrowed writable destination that remains open on success or failure.</param>
    /// <param name="cancellationToken">Cancels each bounded read, decode, write and final admission boundary.</param>
    /// <returns>The validated number of decoded bytes copied.</returns>
    /// <remarks>Stored and decoded snapshots use bounded memory and delete-on-close private storage. Integrity
    /// checks finish before the first destination write. A later write or cancellation may leave a partial destination;
    /// marked snapshot-retirement failures retain retryable ownership through the existing archive convention.</remarks>
    internal static long CopyDecoded(GobChunk chunk, GobDataReader read, long maxLength, string what,
        Stream destination, CancellationToken cancellationToken)
        => WithDecoded(chunk, read, maxLength, what, source =>
        {
            CopyTo(source, destination, cancellationToken);
            return source.Length;
        }, cancellationToken);

    /// <summary>Reads only a bounded decoded prefix after validating the complete original chunk.</summary>
    /// <param name="chunk">The original stored extent and integrity declaration.</param>
    /// <param name="read">The borrowed exact-range source, never disposed here.</param>
    /// <param name="maxLength">The original owning file's declared decoded limit.</param>
    /// <param name="what">The original sniff diagnostic identity.</param>
    /// <param name="cancellationToken">Cancels capture, decompression and final prefix reads.</param>
    /// <returns>At most 256 owned bytes, sufficient for all existing GOB content rules.</returns>
    /// <remarks>Later chunk corruption cannot be hidden by an already recognizable prefix. Full required decoded
    /// image surfaces remain the responsibility of their existing consumers.</remarks>
    internal static byte[] ReadPrefix(GobChunk chunk, GobDataReader read, long maxLength, string what,
        CancellationToken cancellationToken = default)
        => WithDecoded(chunk, read, maxLength, what, source =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var prefix = new byte[(int)Math.Min(256, source.Length)];
            source.ReadExactly(prefix);
            cancellationToken.ThrowIfCancellationRequested();
            return prefix;
        }, cancellationToken);

    /// <summary>Retains private bounded captures until a synchronous borrowed decoded-stream consumer finishes.</summary>
    /// <typeparam name="TResult">The non-owning consumer result, which cannot retain the borrowed cursor.</typeparam>
    /// <param name="chunk">The original exact stored range.</param><param name="read">The caller's retained reader.</param>
    /// <param name="maxLength">The declared decoded limit.</param><param name="what">The original diagnostic identity.</param>
    /// <param name="consume">Synchronous work that finishes all reads before returning.</param>
    /// <param name="cancellationToken">The caller's original cancellation token.</param>
    /// <returns>The consumer result after ordered snapshot retirement succeeds.</returns>
    private static TResult WithDecoded<TResult>(GobChunk chunk, GobDataReader read, long maxLength, string what,
        Func<Stream, TResult> consume, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var stored = CaptureStored(chunk, read, what, cancellationToken);
        return ArchiveSnapshotPreparation.RunOwned(new ExploreArchiveOwner(stored), () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (chunk.Codec == Stored)
            {
                if (stored.Length > maxLength)
                {
                    throw new InvalidDataException(
                        $"{what}: stored chunk of {stored.Length} bytes exceeds the {maxLength} bytes left in the file.");
                }
                return consume(stored.Stream);
            }
            var decoded = Inflate(stored.Stream, maxLength, what, cancellationToken);
            return ArchiveSnapshotPreparation.RunOwned(new ExploreArchiveOwner(decoded),
                () => consume(decoded.Stream), "GobCodec.DecodedRetirement");
        }, "GobCodec.StoredRetirement");
    }

    /// <summary>Captures exact source ranges and validates the original stored checksum using fixed working memory.</summary>
    /// <param name="chunk">The original range and stored checksum.</param><param name="read">The borrowed exact reader.</param>
    /// <param name="what">The original chunk identity.</param><param name="cancellationToken">The caller's token.</param>
    /// <returns>The owning immutable capture after every stored byte and checksum validate.</returns>
    private static SeekableInputSnapshot CaptureStored(GobChunk chunk, GobDataReader read, string what,
        CancellationToken cancellationToken)
        => SeekableInputSnapshot.CreateGenerated((output, token) =>
        {
            var buffer = new byte[CopyBufferSize];
            long position = 0;
            uint checksum = 0;
            while (position < chunk.StoredSize)
            {
                token.ThrowIfCancellationRequested();
                var count = (int)Math.Min(buffer.Length, chunk.StoredSize - position);
                read(chunk.Offset + position, buffer.AsSpan(0, count));
                token.ThrowIfCancellationRequested();
                checksum = AppendAdler0(checksum, buffer.AsSpan(0, count));
                output.Write(buffer, 0, count);
                position += count;
            }
            token.ThrowIfCancellationRequested();
            if (checksum != chunk.Checksum)
            {
                throw new InvalidDataException(
                    $"{what}: stored checksum mismatch (index says 0x{chunk.Checksum:X8}).");
            }
        }, chunk.StoredSize, cancellationToken);

    /// <summary>Inflates a captured chunk into bounded private storage and verifies its original seed-zero trailer.</summary>
    /// <param name="stored">The borrowed immutable captured range, retained until completion.</param>
    /// <param name="maxLength">The owning file's remaining decoded extent.</param>
    /// <param name="what">The original diagnostic identity.</param><param name="cancellationToken">The caller's token.</param>
    /// <returns>The complete validated decoded snapshot; malformed bytes never reach the caller's destination.</returns>
    private static SeekableInputSnapshot Inflate(Stream stored, long maxLength, string what,
        CancellationToken cancellationToken)
    {
        if (stored.Length < ZlibOverhead)
        {
            throw new InvalidDataException($"{what}: compressed chunk is only {stored.Length} bytes.");
        }
        cancellationToken.ThrowIfCancellationRequested();
        Span<byte> header = stackalloc byte[2];
        stored.ReadExactly(header);
        var cmf = header[0];
        var flg = header[1];
        if ((cmf & 0x0F) != 8 || ((cmf << 8) | flg) % 31 != 0 || (flg & 0x20) != 0)
        {
            throw new InvalidDataException($"{what}: bad zlib header {cmf:X2} {flg:X2}.");
        }
        stored.Position = stored.Length - 4;
        Span<byte> trailerBytes = stackalloc byte[4];
        stored.ReadExactly(trailerBytes);
        var trailer = BinaryPrimitives.ReadUInt32BigEndian(trailerBytes);
        cancellationToken.ThrowIfCancellationRequested();
        using var input = new BorrowedReadOnlyRangeStream(stored, 2, stored.Length - ZlibOverhead);
        using var deflate = new DeflateStream(input, CompressionMode.Decompress);
        return SeekableInputSnapshot.CreateGenerated((output, token) =>
        {
            var buffer = new byte[CopyBufferSize];
            long length = 0;
            uint checksum = 0;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var count = deflate.Read(buffer, 0, buffer.Length);
                token.ThrowIfCancellationRequested();
                if (count == 0)
                {
                    break;
                }
                if (length + count > maxLength)
                {
                    throw new InvalidDataException(
                        $"{what}: decompressed output exceeds the {maxLength} bytes left in the file.");
                }
                checksum = AppendAdler0(checksum, buffer.AsSpan(0, count));
                output.Write(buffer, 0, count);
                length += count;
            }
            if (checksum != trailer)
            {
                throw new InvalidDataException(
                    $"{what}: decompressed checksum mismatch (stream trailer is 0x{trailer:X8}).");
            }
        }, maxLength, cancellationToken);
    }

    /// <summary>Copies an already verified private cursor with bounded reads and original cancellation boundaries.</summary>
    /// <param name="source">The borrowed validated cursor.</param><param name="destination">The borrowed output.</param>
    /// <param name="cancellationToken">The original caller token, never replaced by a transport token.</param>
    private static void CopyTo(Stream source, Stream destination, CancellationToken cancellationToken)
    {
        var buffer = new byte[CopyBufferSize];
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = source.Read(buffer, 0, buffer.Length);
            cancellationToken.ThrowIfCancellationRequested();
            if (count == 0)
            {
                break;
            }
            destination.Write(buffer, 0, count);
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    /// <summary>
    ///     Adler-32 seeded with 0 rather than the standard 1. NMAX is the usual 5552,
    ///     the largest run for which the 32-bit accumulators cannot overflow.
    /// </summary>
    public static uint Adler0(ReadOnlySpan<byte> data) => AppendAdler0(0, data);

    /// <summary>Extends an existing seed-zero Adler state across a bounded source or decoded buffer.</summary>
    /// <param name="checksum">The preceding reduced Adler state, initially zero.</param>
    /// <param name="data">The next contiguous bytes.</param><returns>The reduced state after those bytes.</returns>
    private static uint AppendAdler0(uint checksum, ReadOnlySpan<byte> data)
    {
        const uint modulus = 65521;
        const int nmax = 5552;

        var s1 = checksum & 0xFFFF;
        var s2 = checksum >> 16;
        var position = 0;
        while (position < data.Length)
        {
            var run = Math.Min(nmax, data.Length - position);
            foreach (var b in data.Slice(position, run))
            {
                s1 += b;
                s2 += s1;
            }

            s1 %= modulus;
            s2 %= modulus;
            position += run;
        }

        return (s2 << 16) | s1;
    }
}
