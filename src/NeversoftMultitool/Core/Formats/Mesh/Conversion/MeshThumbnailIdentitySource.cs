using System.Security.Cryptography;
using System.Text;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Caching;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Fingerprints the exact primary and named companion bytes returned to static DDM preparation.</summary>
/// <remarks>
///     This observer owns no source or payload cache. Call only under the original source lease on one bounded worker.
///     Existing readers allocate their payloads before the byte-budget check; hashing itself uses bounded scratch space.
///     File paths and alternate companion lookup APIs are deliberately unavailable: expanding the thumbnail parser's
///     read contract requires an explicit identity update instead of silently admitting unobserved file reads.
/// </remarks>
internal sealed class MeshThumbnailIdentitySource : AssetSource, IDisposable
{
    internal const int MaximumPayloadBytes = 128 * 1024 * 1024;
    private const long MaximumTotalBytes = 192L * 1024 * 1024;
    private static readonly UTF8Encoding IdentityEncoding = new(false, true);
    private readonly AssetSource _source;
    private readonly CancellationToken _token;
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private long _readBytes;
    private bool _primaryRead;
    private bool _finished;
    private bool _readFailed;
    private bool _disposed;

    /// <summary>Starts one bounded read transcript without opening or retaining another source.</summary>
    /// <param name="source">Exact original source, retained by the caller throughout preparation.</param>
    /// <param name="token">Cancels observed reads and bounded hashing loops.</param>
    internal MeshThumbnailIdentitySource(AssetSource source, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(source);
        _source = source;
        _token = token;
    }

    /// <inheritdoc />
    public override string DisplayName => _source.DisplayName;
    /// <inheritdoc />
    public override string EntryName => _source.EntryName;

    /// <summary>Returns the same primary array it fingerprints, without reopening it to establish cache identity.</summary>
    /// <returns>The original reader's bytes; the parser must treat them as immutable.</returns>
    public override byte[] ReadBytes()
    {
        EnsureReading();
        try
        {
            var bytes = _source.ReadBytes();
            Record("primary", EntryName, bytes);
            _primaryRead = true;
            return bytes;
        }
        catch
        {
            _readFailed = true;
            throw;
        }
    }

    /// <summary>Records both present and missing exact-name companions using the reader's existing resolution rules.</summary>
    /// <param name="nameWithExtension">The exact DDM parser request, including .psx, .ddx, .lit, object or trigger companions.</param>
    /// <returns>The exact resolved array, or null when missing or ambiguous.</returns>
    public override byte[]? TryReadCompanion(string nameWithExtension)
    {
        EnsureReading();
        try
        {
            var bytes = _source.TryReadCompanion(nameWithExtension);
            Record("companion", nameWithExtension, bytes);
            return bytes;
        }
        catch
        {
            _readFailed = true;
            throw;
        }
    }

    /// <summary>Rejects alternate companion searches outside the exact-name DDM preparation contract.</summary>
    /// <param name="stem">The unsupported requested stem.</param>
    /// <param name="extensions">Candidate suffixes.</param>
    /// <param name="subdirs">Candidate directories.</param>
    /// <returns>No bytes; this route requires an explicit thumbnail identity extension.</returns>
    public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
        IReadOnlyList<string>? subdirs = null)
    {
        _readFailed = true;
        throw new NotSupportedException("Model thumbnails do not yet fingerprint alternate companion searches.");
    }

    /// <summary>Rejects unobserved existence-only decisions outside the current DDM preparation contract.</summary>
    /// <param name="nameWithExtension">The unsupported existence query.</param>
    /// <returns>No result; this route must be explicitly added to the fingerprint contract before use.</returns>
    public override bool CompanionExists(string nameWithExtension)
    {
        _readFailed = true;
        throw new NotSupportedException("Model thumbnails do not yet fingerprint existence-only companion decisions.");
    }

    /// <summary>Freezes the read transcript with independently framed source, occurrence and rendering-recipe fields.</summary>
    /// <param name="reference">Exact retained source, ancestor/leaf occurrence and path; never a generation number.</param>
    /// <param name="recipe">Invariant adapter, smoothing, material and framing recipe.</param>
    /// <param name="pixels">The requested square extent.</param>
    /// <returns>A complete persistence key, or null when identity text exceeds the cache's bound.</returns>
    /// <exception cref="InvalidOperationException">No primary was parsed, or a key was already finalized.</exception>
    internal ThumbnailCacheKey? Complete(AssetReference reference, string recipe, int pixels)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentException.ThrowIfNullOrWhiteSpace(recipe);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixels);
        EnsureReading();
        if (!_primaryRead)
        {
            throw new InvalidOperationException("Thumbnail identity requires an observed primary read.");
        }
        _finished = true;
        var digest = _hash.GetHashAndReset();
        string[] fields = ["nmt-ddm-same-read-v1", reference.SourceId, reference.Path,
            reference.OccurrenceId ?? "", EntryName, recipe];
        try
        {
            long length = 64;
            foreach (var field in fields)
            {
                length += 5L + IdentityEncoding.GetByteCount(field);
            }
            if (length > ThumbnailCacheKey.MaximumIdentityBytes)
            {
                return null;
            }
            using var stream = new MemoryStream((int)length);
            using (var writer = new BinaryWriter(stream, IdentityEncoding, leaveOpen: true))
            {
                foreach (var field in fields)
                {
                    writer.Write(field);
                }
                writer.Write(pixels);
                writer.Write(digest);
            }
            _token.ThrowIfCancellationRequested();
            return new ThumbnailCacheKey(stream.GetBuffer().AsSpan(0, checked((int)stream.Length)));
        }
        catch (EncoderFallbackException) { return null; }
    }

    /// <summary>Releases only private hashing state; source leases remain with the thumbnail producer.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _hash.Dispose();
        _disposed = true;
    }

    /// <summary>Hashes length-prefixed request fields and content, preserving missing versus present-empty companions.</summary>
    /// <param name="kind">Primary or companion read.</param>
    /// <param name="name">Exact basename used by the parser.</param>
    /// <param name="bytes">The very array returned to the parser, or null for an absent companion.</param>
    private void Record(string kind, string name, byte[]? bytes)
    {
        _token.ThrowIfCancellationRequested();
        var count = bytes?.Length ?? 0;
        if (count > MaximumPayloadBytes || _readBytes + count > MaximumTotalBytes)
        {
            throw new NotSupportedException("Model thumbnail input exceeds its bounded preparation byte budget.");
        }
        _readBytes += count;
        if (IdentityEncoding.GetByteCount(name) > ThumbnailCacheKey.MaximumIdentityBytes)
        {
            throw new NotSupportedException("Model thumbnail companion name exceeds its identity budget.");
        }
        using var header = new MemoryStream();
        using (var writer = new BinaryWriter(header, IdentityEncoding, leaveOpen: true))
        {
            writer.Write(kind);
            writer.Write(name);
            writer.Write(bytes?.Length ?? -1);
        }
        _hash.AppendData(header.GetBuffer().AsSpan(0, (int)header.Length));
        if (bytes is null)
        {
            return;
        }
        for (var offset = 0; offset < bytes.Length; offset += 64 * 1024)
        {
            _token.ThrowIfCancellationRequested();
            _hash.AppendData(bytes.AsSpan(offset, Math.Min(64 * 1024, bytes.Length - offset)));
        }
    }

    /// <summary>Stops retired, failed, finalized or canceled preparation before another source read or cache publication.</summary>
    private void EnsureReading()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_readFailed)
        {
            throw new InvalidOperationException("Thumbnail identity cannot be published after a failed source read.");
        }
        if (_finished)
        {
            throw new InvalidOperationException("The thumbnail read transcript is already complete.");
        }
        _token.ThrowIfCancellationRequested();
    }
}
