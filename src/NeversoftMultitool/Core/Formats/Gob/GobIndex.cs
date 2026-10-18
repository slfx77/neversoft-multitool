using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Gob;

/// <summary>
///     The Vicarious Visions <c>.gfc</c> index that describes a companion <c>.gob</c>
///     blob — the container holding essentially all content in the three Tony Hawk
///     Nintendo DS carts (American Sk8land, Downhill Jam, Proving Ground).
///     Every field is BIG-endian, and the layout consumes the file exactly:
///     <code>
///     u32 magic = 0x00008008
///     u32 gobLength                       // equals the .gob's length exactly
///     u32 chunkCount
///     u32 fileCount
///     chunkCount x { u32 storedSize, u32 offset, u16 =0, u16 nextChunk,
///                    u8 codec, u8 =0, u16 =0 }
///     chunkCount x   u32 checksum         // adler32(stored bytes) SEEDED WITH 0
///     fileCount  x { u32 nameCrc, u32 uncompressedSize, u32 firstChunk }
///     </code>
///     Transcribed from the ARM9 loader, which is uncompressed in all three carts:
///     it reads four byte-swapped u32s into its context (<c>+0x10C/+0x110/+0x114</c>,
///     Sk8land <c>0x020B87EC</c>-<c>0x020B88E0</c>), seeks past
///     <c>chunkCount &lt;&lt; 4</c> (<c>0x020B8968</c>), then reads the
///     <c>chunkCount * 4</c> checksum array (<c>0x020B899C</c>) and the
///     <c>fileCount * 0xC</c> file array (<c>0x020B8A68</c>). A further
///     <c>fileCount * 0x108</c> debug array (a 256-byte name plus two u32s) is read
///     only when its pointer is non-null. Retail builds always use a null pointer,
///     so the tail is <c>4*chunkCount + 12*fileCount</c> and nothing more.
///     Parsing is strict: unknown codecs, non-zero reserved fields, out-of-range
///     offsets, and chains that revisit a chunk are all rejected rather than
///     garbage-parsed, so a look-alike file errors with a reason instead of
///     producing plausible nonsense.
/// </summary>
public sealed class GobIndex
{
    /// <summary>Header magic, big-endian.</summary>
    public const uint Magic = 0x8008;

    /// <summary>Terminates a chunk chain.</summary>
    public const ushort ChainEnd = 0x7FFF;

    /// <summary><see cref="GobFile.FirstChunk" /> value for a file with no chunks.</summary>
    public const uint NoChunk = 0xFFFFFFFF;

    public const int HeaderSize = 16;
    private const int ChunkRecordSize = 16;
    private const int FileRecordSize = 12;

    private GobIndex(long gobLength, GobChunk[] chunks, GobFile[] files)
    {
        GobLength = gobLength;
        Chunks = chunks;
        Files = files;
    }

    /// <summary>Length the index declares for its companion <c>.gob</c>.</summary>
    public long GobLength { get; }

    public IReadOnlyList<GobChunk> Chunks { get; }
    public IReadOnlyList<GobFile> Files { get; }

    /// <summary>
    ///     Expected <c>.gfc</c> length for the counts in an already-read header, or
    ///     -1 when the header is not a GOB index or the counts overflow. Lets
    ///     detection settle the format from 16 bytes plus two file lengths, with no
    ///     record walk.
    /// </summary>
    public static long GetExpectedIndexLength(ReadOnlySpan<byte> header, out long gobLength)
    {
        gobLength = -1;
        if (header.Length < HeaderSize)
        {
            return -1;
        }

        if (BinaryPrimitives.ReadUInt32BigEndian(header) != Magic)
        {
            return -1;
        }

        gobLength = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
        long chunkCount = BinaryPrimitives.ReadUInt32BigEndian(header[8..]);
        long fileCount = BinaryPrimitives.ReadUInt32BigEndian(header[12..]);
        return HeaderSize + chunkCount * (ChunkRecordSize + 4) + fileCount * FileRecordSize;
    }

    /// <summary>Parses exact index bytes with the original ordered header, field and chain validation.</summary>
    /// <param name="data">The complete encoded index with no leading or trailing bytes.</param>
    /// <returns>The original parsed chunk and file tables.</returns>
    /// <exception cref="InvalidDataException">Any original header, extent, record or chain admission fails.</exception>
    public static GobIndex Parse(ReadOnlySpan<byte> data)
    {
        var expected = GetExpectedIndexLength(data, out var gobLength);
        if (expected < 0)
        {
            throw new InvalidDataException("Not a GOB index (.gfc): magic 0x00008008 not found.");
        }

        if (expected != data.Length)
        {
            throw new InvalidDataException(
                $"GOB index length mismatch: header describes {expected} bytes, file is {data.Length}.");
        }

        var chunkCount = (int)BinaryPrimitives.ReadUInt32BigEndian(data[8..]);
        var fileCount = (int)BinaryPrimitives.ReadUInt32BigEndian(data[12..]);

        ValidateChunkCount((uint)chunkCount);

        var checksumBase = HeaderSize + chunkCount * ChunkRecordSize;
        var fileBase = checksumBase + chunkCount * 4;

        var chunks = new GobChunk[chunkCount];
        for (var i = 0; i < chunkCount; i++)
        {
            var record = data.Slice(HeaderSize + i * ChunkRecordSize, ChunkRecordSize);
            chunks[i] = ReadChunk(record,
                BinaryPrimitives.ReadUInt32BigEndian(data[(checksumBase + i * 4)..]), i, chunkCount, gobLength);
        }

        var files = new GobFile[fileCount];
        for (var i = 0; i < fileCount; i++)
        {
            var record = data.Slice(fileBase + i * FileRecordSize, FileRecordSize);
            files[i] = ReadFileRecord(record, i, chunkCount);
        }

        ValidateChains(chunks, files);
        return new GobIndex(gobLength, chunks, files);
    }

    /// <summary>Parses the complete remaining extent of a borrowed readable, seekable index stream.</summary>
    /// <param name="source">The caller-owned stream, positioned at the first index byte.</param>
    /// <param name="cancellationToken">Cancels bounded reads, table parsing and chain validation.</param>
    /// <returns>The same strict index tables as the span parser, leaving the source at the index end.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="ArgumentException">The source cannot read and seek.</exception>
    /// <exception cref="InvalidDataException">The header, complete extent, records or chains are invalid.</exception>
    /// <exception cref="IOException">The original encoded-index limit of int.MaxValue bytes is exceeded, or source I/O fails.</exception>
    /// <exception cref="EndOfStreamException">The source changes or truncates during the second pass.</exception>
    /// <exception cref="OperationCanceledException">The original caller token is canceled.</exception>
    /// <remarks>A fixed 4 KiB first pass verifies every reported byte and actual EOF before count-sized
    /// allocations. The second pass retains only parsed chunk/file tables and the original chunk-owner map.
    /// The source stays borrowed on success or failure; concurrent source mutation is not an atomic snapshot.</remarks>
    public static GobIndex Parse(Stream source, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(source);
        if (!source.CanRead || !source.CanSeek)
        {
            throw new ArgumentException("GOB index source must be readable and seekable.", nameof(source));
        }

        var start = source.Position;
        var originalLength = source.Length;
        if (start < 0 || start > originalLength)
        {
            throw new InvalidDataException("GOB index source position is outside its reported extent.");
        }
        var length = originalLength - start;
        if (length > int.MaxValue)
        {
            throw new IOException("GOB index exceeds the original 2 GB encoded-index limit.");
        }
        Span<byte> record = stackalloc byte[HeaderSize];
        var headerRead = ReadAvailable(source, record, cancellationToken);
        var expected = GetExpectedIndexLength(record[..headerRead], out var gobLength);
        if (expected < 0)
        {
            throw new InvalidDataException("Not a GOB index (.gfc): magic 0x00008008 not found.");
        }
        if (expected != length)
        {
            throw new InvalidDataException(
                $"GOB index length mismatch: header describes {expected} bytes, file is {length}.");
        }

        VerifyExtent(source, length, originalLength, cancellationToken);
        var chunkCount = ValidateChunkCount(BinaryPrimitives.ReadUInt32BigEndian(record[8..]));
        // Exact admitted extent <= int.MaxValue makes this unsigned count fit in int.
        var fileCount = (int)BinaryPrimitives.ReadUInt32BigEndian(record[12..]);
        cancellationToken.ThrowIfCancellationRequested();
        source.Position = start + HeaderSize;
        cancellationToken.ThrowIfCancellationRequested();
        var chunks = new GobChunk[chunkCount];
        for (var i = 0; i < chunkCount; i++)
        {
            ReadRecord(source, record, cancellationToken);
            chunks[i] = ReadChunk(record, 0, i, chunkCount, gobLength);
        }
        for (var i = 0; i < chunkCount; i++)
        {
            ReadRecord(source, record[..4], cancellationToken);
            chunks[i] = chunks[i] with { Checksum = BinaryPrimitives.ReadUInt32BigEndian(record) };
        }
        cancellationToken.ThrowIfCancellationRequested();
        var files = new GobFile[fileCount];
        for (var i = 0; i < fileCount; i++)
        {
            ReadRecord(source, record[..FileRecordSize], cancellationToken);
            files[i] = ReadFileRecord(record, i, chunkCount);
        }
        ValidateChains(chunks, files, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return new GobIndex(gobLength, chunks, files);
    }

    /// <summary>Reads until a fixed destination fills or actual EOF, preserving original I/O failures.</summary>
    /// <param name="source">The borrowed source at its current position.</param>
    /// <param name="destination">A fixed-size header or record buffer.</param>
    /// <param name="cancellationToken">The original token checked before and after each read.</param>
    /// <returns>The actual number of bytes copied into the destination.</returns>
    private static int ReadAvailable(Stream source, Span<byte> destination, CancellationToken cancellationToken)
    {
        var total = 0;
        while (total < destination.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = source.Read(destination[total..]);
            cancellationToken.ThrowIfCancellationRequested();
            if (read == 0)
            {
                break;
            }
            total += read;
        }
        return total;
    }

    /// <summary>Reads one already-admitted record; a later truncation cannot produce partial fields.</summary>
    /// <param name="source">The borrowed source during the second pass.</param>
    /// <param name="record">The complete fixed-size record destination.</param>
    /// <param name="cancellationToken">The original caller token.</param>
    /// <exception cref="EndOfStreamException">The previously verified source now ends inside a record.</exception>
    private static void ReadRecord(Stream source, Span<byte> record, CancellationToken cancellationToken)
    {
        if (ReadAvailable(source, record, cancellationToken) != record.Length)
        {
            throw new EndOfStreamException("Unexpected end of GOB index (.gfc).");
        }
    }

    /// <summary>Verifies the remaining reported bytes and actual EOF before any count-sized allocation.</summary>
    /// <param name="source">The borrowed source just after its complete header.</param>
    /// <param name="length">The admitted index extent including its header.</param>
    /// <param name="originalLength">The original absolute stream length, including any preceding prefix.</param>
    /// <param name="cancellationToken">Cancels before and after every bounded read.</param>
    /// <exception cref="InvalidDataException">Actual bytes or current length disagree with the header's extent.</exception>
    private static void VerifyExtent(Stream source, long length, long originalLength, CancellationToken cancellationToken)
    {
        Span<byte> buffer = stackalloc byte[4096];
        var actual = (long)HeaderSize;
        while (actual < length)
        {
            var requested = (int)Math.Min(buffer.Length, length - actual);
            var read = ReadAvailable(source, buffer[..requested], cancellationToken);
            actual += read;
            if (read != requested)
            {
                throw new InvalidDataException(
                    $"GOB index length mismatch: header describes {length} bytes, file is {actual}.");
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (source.Read(buffer[..1]) != 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidDataException($"GOB index length mismatch: data continues past the {length}-byte reported extent.");
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (source.Length != originalLength || source.Position != originalLength)
        {
            throw new InvalidDataException("GOB index source extent changed during validation.");
        }
    }

    /// <summary>Rejects a chunk ordinal that would collide with the format's chain terminator.</summary>
    /// <param name="chunkCount">The header's original unsigned chunk count.</param>
    /// <returns>The admitted array count, at most 0x7FFF.</returns>
    /// <exception cref="InvalidDataException">A valid chunk ordinal would equal the chain terminator.</exception>
    private static int ValidateChunkCount(uint chunkCount)
    {
        if (chunkCount > ChainEnd)
        {
            throw new InvalidDataException(
                $"GOB index declares {chunkCount} chunks, which collides with the 0x7FFF chain terminator.");
        }
        return (int)chunkCount;
    }

    /// <summary>Applies the original ordered reserved/codec/range/link validation to either input representation.</summary>
    /// <param name="record">The exact 16-byte big-endian chunk record.</param>
    /// <param name="checksum">The chunk's unmodified checksum word.</param>
    /// <param name="index">The original chunk ordinal used in diagnostics.</param>
    /// <param name="chunkCount">The admitted chunk-table length.</param>
    /// <param name="gobLength">The header's declared companion data length.</param>
    /// <returns>The strictly validated chunk record.</returns>
    /// <exception cref="InvalidDataException">An original chunk-field admission fails.</exception>
    private static GobChunk ReadChunk(ReadOnlySpan<byte> record, uint checksum, int index, int chunkCount, long gobLength)
    {
        var storedSize = BinaryPrimitives.ReadUInt32BigEndian(record);
        var offset = BinaryPrimitives.ReadUInt32BigEndian(record[4..]);
        var reserved0 = BinaryPrimitives.ReadUInt16BigEndian(record[8..]);
        var next = BinaryPrimitives.ReadUInt16BigEndian(record[10..]);
        var codec = record[12];
        var reserved1 = record[13];
        var reserved2 = BinaryPrimitives.ReadUInt16BigEndian(record[14..]);
        if (reserved0 != 0 || reserved1 != 0 || reserved2 != 0)
        {
            throw new InvalidDataException(
                $"GOB chunk {index}: reserved fields are not zero ({reserved0}, {reserved1}, {reserved2}).");
        }
        if (!GobCodec.IsKnownCodec(codec))
        {
            throw new InvalidDataException(
                $"GOB chunk {index}: unknown codec 0x{codec:X2}; only '0' (stored) and 'z' (zlib) are known.");
        }
        if (offset + (long)storedSize > gobLength)
        {
            throw new InvalidDataException(
                $"GOB chunk {index}: range [{offset}, {offset + (long)storedSize}) runs past the " +
                $"{gobLength}-byte data file.");
        }
        if (next != ChainEnd && next >= chunkCount)
        {
            throw new InvalidDataException($"GOB chunk {index}: next-chunk index {next} is out of range.");
        }
        return new GobChunk(storedSize, offset, next, codec, checksum);
    }

    /// <summary>Applies the original first-chunk admission to a big-endian logical-file record.</summary>
    /// <param name="record">The exact 12-byte file record.</param>
    /// <param name="index">The original file ordinal used in diagnostics.</param>
    /// <param name="chunkCount">The admitted chunk-table length.</param>
    /// <returns>The unmodified, validated file fields.</returns>
    /// <exception cref="InvalidDataException">The first chunk is neither absent nor in range.</exception>
    private static GobFile ReadFileRecord(ReadOnlySpan<byte> record, int index, int chunkCount)
    {
        var first = BinaryPrimitives.ReadUInt32BigEndian(record[8..]);
        if (first != NoChunk && first >= (uint)chunkCount)
        {
            throw new InvalidDataException($"GOB file {index}: first-chunk index {first} is out of range.");
        }
        return new GobFile(BinaryPrimitives.ReadUInt32BigEndian(record),
            BinaryPrimitives.ReadUInt32BigEndian(record[4..]), first);
    }

    /// <summary>
    ///     Every chunk must be owned by at most one chain. Walking with an owner map
    ///     rejects both a chunk claimed by two files and a chain that loops — the
    ///     latter matters because a read follows these links.
    /// </summary>
    /// <param name="chunks">The completely validated chunk table.</param>
    /// <param name="files">The completely validated logical-file table.</param>
    /// <param name="cancellationToken">Cancels before the owner map and at each file/chunk step.</param>
    /// <exception cref="InvalidDataException">A chunk is shared or revisited in a chain.</exception>
    /// <exception cref="OperationCanceledException">The original caller token is canceled.</exception>
    private static void ValidateChains(GobChunk[] chunks, GobFile[] files, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var owner = new int[chunks.Length];
        Array.Fill(owner, -1);
        for (var f = 0; f < files.Length; f++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = files[f].FirstChunk;
            while (current != NoChunk)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (owner[current] != -1)
                {
                    throw new InvalidDataException(
                        $"GOB file {f}: chunk {current} is already owned by file {owner[current]} " +
                        "(a shared chunk or a looping chain).");
                }

                owner[current] = f;
                var next = chunks[current].NextChunk;
                current = next == ChainEnd ? NoChunk : next;
            }
        }
    }

    /// <summary>Chunk indices of one file's chain, in order.</summary>
    public IEnumerable<int> ChunksOf(int fileIndex)
    {
        var current = Files[fileIndex].FirstChunk;
        while (current != NoChunk)
        {
            yield return (int)current;
            var next = Chunks[(int)current].NextChunk;
            current = next == ChainEnd ? NoChunk : next;
        }
    }
}
