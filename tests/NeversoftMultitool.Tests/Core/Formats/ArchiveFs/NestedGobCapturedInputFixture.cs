using System.Buffers.Binary;
using System.IO.Compression;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gob;

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>Supplies two synthetic GOB files, including a stored/deflated chain, and observes original parent admission.</summary>
internal static class NestedGobCapturedInputFixture
{
    /// <summary>Builds a primary larger than one capture buffer and a separately indexed mixed chain.</summary>
    /// <returns>Original companion/primary bytes and independent expected logical file contents.</returns>
    internal static (byte[] Gfc, byte[] Gob, byte[][] Expected) Pair()
    {
        var raw = new byte[65_557];
        for (var i = 0; i < raw.Length; i++)
        {
            raw[i] = (byte)(i % 251);
        }
        byte[] prefix = [11, 29, 47, 65, 83, 101, 119];
        var tail = Enumerable.Repeat((byte)173, 257).ToArray();
        byte[][] chunks = [raw, prefix, Compress(tail)];
        byte[] codecs = [GobCodec.Stored, GobCodec.Stored, GobCodec.Zlib];
        ushort[] next = [GobIndex.ChainEnd, 2, GobIndex.ChainEnd];
        var primary = chunks.SelectMany(chunk => chunk).ToArray();
        var index = new byte[16 + 3 * 20 + 2 * 12];
        BinaryPrimitives.WriteUInt32BigEndian(index, GobIndex.Magic);
        BinaryPrimitives.WriteUInt32BigEndian(index.AsSpan(4), (uint)primary.Length);
        BinaryPrimitives.WriteUInt32BigEndian(index.AsSpan(8), 3);
        BinaryPrimitives.WriteUInt32BigEndian(index.AsSpan(12), 2);
        uint offset = 0;
        for (var i = 0; i < chunks.Length; i++)
        {
            var record = index.AsSpan(16 + i * 16);
            BinaryPrimitives.WriteUInt32BigEndian(record, (uint)chunks[i].Length);
            BinaryPrimitives.WriteUInt32BigEndian(record[4..], offset);
            BinaryPrimitives.WriteUInt16BigEndian(record[10..], next[i]);
            record[12] = codecs[i];
            BinaryPrimitives.WriteUInt32BigEndian(index.AsSpan(64 + i * 4), GobCodec.Adler0(chunks[i]));
            offset += (uint)chunks[i].Length;
        }
        BinaryPrimitives.WriteUInt32BigEndian(index.AsSpan(76), 0x11111111);
        BinaryPrimitives.WriteUInt32BigEndian(index.AsSpan(80), (uint)raw.Length);
        BinaryPrimitives.WriteUInt32BigEndian(index.AsSpan(84), 0);
        BinaryPrimitives.WriteUInt32BigEndian(index.AsSpan(88), 0x33333333);
        BinaryPrimitives.WriteUInt32BigEndian(index.AsSpan(92), (uint)(prefix.Length + tail.Length));
        BinaryPrimitives.WriteUInt32BigEndian(index.AsSpan(96), 1);
        return (index, primary, [raw, [.. prefix, .. tail]]);
    }

    /// <summary>Frames raw deflate with the actual seed-zero GOB checksum convention.</summary>
    /// <param name="payload">The independently chosen decoded tail.</param><returns>One stored compressed chunk.</returns>
    private static byte[] Compress(byte[] payload)
    {
        using var body = new MemoryStream();
        using (var deflate = new DeflateStream(body, CompressionLevel.Optimal, leaveOpen: true))
        {
            deflate.Write(payload);
        }
        var framed = new byte[checked((int)body.Length + 6)];
        framed[0] = 0x78;
        framed[1] = 0x9C;
        body.GetBuffer().AsSpan(0, (int)body.Length).CopyTo(framed.AsSpan(2));
        BinaryPrimitives.WriteUInt32BigEndian(framed.AsSpan(framed.Length - 4), GobCodec.Adler0(payload));
        return framed;
    }

    /// <summary>Creates a directory-qualified original occurrence for parent routing.</summary>
    /// <param name="name">The original basename.</param><param name="size">Declared original size.</param>
    /// <returns>A mutable original descriptor whose identity is observable by the fixture.</returns>
    internal static ArchiveEntry Entry(string name, long size) => new() { Name = name, Directory = "gob", Size = size };

    /// <summary>Rejects all materialization while observing separate original primary and companion stream opens.</summary>
    /// <param name="entries">Original occurrence order, including duplicate names.</param>
    /// <param name="open">Original primary stream factory.</param><param name="openCompanion">Original companion stream factory.</param>
    internal sealed class Parent(IReadOnlyList<ArchiveEntry> entries, Func<ArchiveEntry, Stream> open,
        Func<ArchiveEntry, Stream> openCompanion)
        : ArchiveFileSystemBase("cart.nds", "missing/cart.nds", ArchiveAssetType.Nds, 0, entries, null)
    {
        /// <summary>Counts original primary stream opens, preserving the fixture's prior meaning.</summary>
        internal int OpenCalls { get; private set; }

        /// <summary>Counts original GFC companion stream opens independently of the primary.</summary>
        internal int CompanionOpenCalls { get; private set; }
        internal int ReadCalls { get; private set; }
        internal bool WasDisposed { get; private set; }
        internal CancellationToken LastOpenToken { get; private set; }

        /// <inheritdoc />
        public override Stream OpenRead(ArchiveEntry entry, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastOpenToken = cancellationToken;
            if (entry.Name.EndsWith(".gfc", StringComparison.OrdinalIgnoreCase))
            {
                CompanionOpenCalls++;
                return openCompanion(entry);
            }
            OpenCalls++;
            return open(entry);
        }

        /// <inheritdoc />
        public override byte[] ReadEntry(ArchiveEntry entry)
        {
            ReadCalls++;
            throw new InvalidOperationException("Nested GOB admission must stream both original inputs.");
        }

        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
            WasDisposed = true;
            base.Dispose(disposing);
        }
    }

    /// <summary>Records captured-context continuations without pumping them.</summary>
    internal sealed class NonPumpingContext : SynchronizationContext
    {
        private int _posts;
        internal int Posts => _posts;

        /// <inheritdoc />
        public override void Post(SendOrPostCallback d, object? state) => Interlocked.Increment(ref _posts);
    }
}
