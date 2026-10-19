namespace NeversoftMultitool.Core.Formats.Texture.Nds;

/// <summary>
///     Joins a DS texture bank to the texel blobs it names.
///     A DS texture is two container files: the bank carries the GX parameters and
///     palettes, and each of its records names a separate pixel blob by id. The
///     loader spells that blob <c>.\%08x.texture.bin</c>, so the join needs no
///     content matching — but it does need the CONTAINER, because a bank on its own
///     cannot be told from a look-alike: <see cref="NdsTextureBank.TryParse" /> is a
///     size identity rather than a magic, and admits three Sk8land false positives
///     until the texel blobs are checked to exist at exactly the declared length.
///     Reads are cached because both halves of that check want the same bytes: first
///     the length, to validate the bank, then the blob itself, to decode.
/// </summary>
public static class NdsTextureCompanions
{
    /// <summary>The container name of the texel blob a bank record points at.</summary>
    public static string TexelName(uint pixelId)
    {
        return $"{pixelId:x8}.texture.bin";
    }

    /// <summary>
    ///     A cached reader for the texel blobs beside <paramref name="source" />.
    ///     Returns null for an id the container does not hold, and caches that too.
    /// </summary>
    public static Func<uint, byte[]?> BuildReader(AssetSource source)
    {
        return BuildReader(source, CancellationToken.None);
    }

    /// <summary>Checks cancellation around borrowed companion reads while caching their original results.</summary>
    /// <param name="source">The borrowed source whose owner remains responsible for its lifetime.</param>
    /// <param name="token">Cancels further reads and rejects a result canceled during a synchronous read.</param>
    /// <returns>A reader that materializes each distinct companion at most once.</returns>
    private static Func<uint, byte[]?> BuildReader(AssetSource source, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(source);
        var cache = new Dictionary<uint, byte[]?>();
        return id =>
        {
            token.ThrowIfCancellationRequested();
            if (cache.TryGetValue(id, out var cached))
            {
                return cached;
            }

            byte[]? bytes;
            try
            {
                bytes = source.TryReadCompanion(TexelName(id));
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException
                                           or EndOfStreamException or NotSupportedException)
            {
                bytes = null;
            }

            token.ThrowIfCancellationRequested();
            cache[id] = bytes;
            return bytes;
        };
    }

    /// <summary>The length probe <see cref="NdsTextureBank.TryParseValidated" /> takes.</summary>
    public static Func<uint, long?> LengthOf(Func<uint, byte[]?> reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return id => reader(id)?.LongLength;
    }

    /// <summary>
    ///     Parses <paramref name="data" /> as a bank, validated against the texel blobs
    ///     the source can reach. Returns false for anything that is not a bank, and
    ///     hands back the reader so a caller that then decodes does not read twice.
    /// </summary>
    public static bool TryParseBank(
        AssetSource source, byte[] data,
        out IReadOnlyList<NdsTextureEntry> textures, out Func<uint, byte[]?> texels)
    {
        return TryParseBank(source, data, out textures, out texels, CancellationToken.None);
    }

    /// <summary>Uses the existing bank admission and cached-companion checks with cancellable reads.</summary>
    /// <param name="source">The borrowed source used only to resolve companion bytes.</param>
    /// <param name="data">The already-read bank bytes, which are neither replaced nor modified.</param>
    /// <param name="token">Cancels validation before any companion read or after a read completes.</param>
    /// <param name="textures">The validated records, or an empty list when admission fails.</param>
    /// <param name="texels">The same cached reader used to validate all declared lengths.</param>
    /// <returns>Whether the original bank and companion-length requirements pass.</returns>
    internal static bool TryParseBank(
        AssetSource source, byte[] data,
        out IReadOnlyList<NdsTextureEntry> textures, out Func<uint, byte[]?> texels, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        texels = BuildReader(source, token);
        var reader = texels;
        // Cheap shape check first: the tab probes thousands of container entries and
        // most are nothing like a bank.
        if (data.Length < 36 || !NdsTextureBank.TryParseValidated(data, LengthOf(reader), out textures!))
        {
            textures = [];
            return false;
        }

        return true;
    }

    /// <summary>Validates one bank and decodes the selected record using its cached companion bytes.</summary>
    /// <param name="source">The borrowed companion source; the caller retains its source owner or lease.</param>
    /// <param name="data">The already-read primary bank bytes. This method never reopens the primary asset.</param>
    /// <param name="textureIndex">The zero-based record to preview after the entire bank passes validation.</param>
    /// <param name="token">Cancels companion validation and prevents publishing canceled decoded pixels.</param>
    /// <returns>The original record and RGBA pixels, or null for an invalid bank, selection, or companion.</returns>
    /// <exception cref="OperationCanceledException">The supplied token is canceled.</exception>
    /// <exception cref="InvalidDataException">The selected record uses an unsupported or malformed decoder input.</exception>
    internal static (byte[] Rgba, NdsTextureEntry Entry)? ReadPreview(
        AssetSource source, byte[] data, int textureIndex, CancellationToken token)
    {
        if (!TryParseBank(source, data, out var textures, out var texels, token)
            || (uint)textureIndex >= (uint)textures.Count)
        {
            return null;
        }

        var entry = textures[textureIndex];
        var pixels = texels(entry.PixelId);
        if (pixels is null)
        {
            return null;
        }

        token.ThrowIfCancellationRequested();
        var rgba = NdsTextureDecoder.Decode(entry, pixels);
        token.ThrowIfCancellationRequested();
        return (rgba, entry);
    }
}
