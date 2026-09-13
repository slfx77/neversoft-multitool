using System.Security.Cryptography;

namespace NeversoftMultitool.Core.Formats.Vid1;

/// <summary>Hashes exact seekable input bytes with optional bounded snapshot copying.</summary>
internal static class Vid1PosterContentHash
{
    /// <summary>The non-Windows temporary snapshot limit, separate from the persistent application cache budget.</summary>
    internal const long MaximumSnapshotBytes = 512L * 1024 * 1024;
    /// <summary>The largest requested input read and temporary managed copy buffer.</summary>
    internal const int BufferBytes = 64 * 1024;

    /// <summary>Hashes a complete file and optionally copies those same bytes to a private snapshot.</summary>
    /// <param name="input">Borrowed readable, seekable stream. Without a snapshot, its owner must prevent mutation through decoding.</param>
    /// <param name="snapshot">An empty, caller-owned writable seekable stream, or null to reuse protected input.</param>
    /// <param name="cancellationToken">Cancels before and after every bounded read/write.</param>
    /// <returns>The 32-byte content digest; input and an optional snapshot are rewound on success.</returns>
    /// <exception cref="NotSupportedException">The optional snapshot would exceed its admitted disk bound.</exception>
    /// <exception cref="IOException">Input is truncated or changes length while hashing.</exception>
    /// <remarks>A snapshot describes exactly the captured bytes, not an atomic observation of concurrent external writes.</remarks>
    internal static async ValueTask<byte[]> ReadAsync(Stream input, Stream? snapshot,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!input.CanRead || !input.CanSeek) throw new ArgumentException("Poster hashing requires readable, seekable input.", nameof(input));
        if (snapshot is not null && (!snapshot.CanWrite || !snapshot.CanSeek || snapshot.Length != 0))
            throw new ArgumentException("A poster snapshot must be empty, writable and seekable.", nameof(snapshot));
        cancellationToken.ThrowIfCancellationRequested();
        var length = input.Length;
        if (snapshot is not null && length > MaximumSnapshotBytes)
            throw new NotSupportedException("The VID1 source exceeds the 512 MiB portable poster snapshot profile.");
        input.Position = 0;
        if (snapshot is not null) snapshot.Position = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[BufferBytes];
        long total = 0;
        while (total < length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var requested = (int)Math.Min(buffer.Length, length - total);
            var count = await input.ReadAsync(buffer.AsMemory(0, requested), cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (count == 0) throw new EndOfStreamException("The VID1 source ended while hashing poster content.");
            hash.AppendData(buffer, 0, count);
            if (snapshot is not null)
                await snapshot.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            total += count;
        }
        if (input.Length != length) throw new IOException("The VID1 source length changed while hashing poster content.");
        cancellationToken.ThrowIfCancellationRequested();
        input.Position = 0;
        if (snapshot is not null) snapshot.Position = 0;
        return hash.GetHashAndReset();
    }
}
