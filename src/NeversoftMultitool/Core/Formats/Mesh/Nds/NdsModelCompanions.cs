using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Texture.Nds;

namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>
///     Resolves what a single DS model needs from its neighbours, given nothing but
///     an <see cref="AssetSource" /> — the shape a GUI row or the generic
///     <c>mesh</c> command works in, where there is one entry in hand rather than a
///     whole container to index.
///     The binding is the one the loader spells: a model set is keyed by <c>idA</c>,
///     its texture bank is <c>.\&lt;idA&gt;.textureinfo.bin</c>, and each bank record
///     names its pixels <c>.\&lt;pixelId&gt;.texture.bin</c>. So the companions are
///     fetched by name and nothing is inferred.
///     What this deliberately does NOT do is the GX-state join
///     (<see cref="NdsTextureBankResolver" />). That needs every bank in the
///     container at once, which an <see cref="AssetSource" /> cannot enumerate, and
///     it only ever spoke for models whose name was never recovered. The batch
///     <c>nds-mesh</c> path keeps it; a per-entry caller gets the stated binding or
///     no texture, which is the honest answer rather than a guess.
/// </summary>
public static class NdsModelCompanions
{
    internal const int IndexedClipLimit = 512;

    /// <summary>
    ///     The model's texture bank plus a reader for its texel blobs, or null when
    ///     the entry has no recovered name, names no bank, or the bank does not
    ///     validate against the blobs it points at.
    /// </summary>
    public static NdsTextureSource? TryResolveTextures(AssetSource source, uint idA)
    {
        ArgumentNullException.ThrowIfNull(source);

        byte[]? bankData;
        try
        {
            bankData = source.TryReadCompanion(NdsModelSet.TextureBankName(idA)[2..]);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException
                                       or EndOfStreamException or NotSupportedException)
        {
            return null;
        }

        if (bankData == null)
        {
            return null;
        }

        var texels = NdsTextureCompanions.BuildReader(source);
        return NdsTextureBank.TryParseValidated(
            bankData, NdsTextureCompanions.LengthOf(texels), out var bank)
            ? new NdsTextureSource(bank, texels)
            : null;
    }

    /// <summary>
    ///     The model-set ids an entry's own recovered name carries, or false when the
    ///     name was never recovered (the entry then extracts as <c>&lt;crc&gt;.bin</c>).
    /// </summary>
    public static bool TryReadSetIds(AssetSource source, out uint idA, out uint idB)
    {
        ArgumentNullException.ThrowIfNull(source);
        // The container resolves the name; a loose file keeps it as its filename.
        return NdsModelSet.TryParseGeometryName(NameOf(source), out idA, out idB);
    }

    /// <summary>
    ///     The model's clips. The three carts spell animation two different ways and
    ///     both are read here.
    ///     Sk8land names an indexed library
    ///     <c>.\&lt;idA&gt;.&lt;idB&gt;.&lt;n&gt;.animation.bin</c>. Enumeration
    ///     preserves original indices when a slot is missing or unreadable.
    ///     Downhill Jam and Proving Ground give a model ONE clip under a single
    ///     opaque id, and that id is not derivable from anything the model itself
    ///     carries: those ids hash onto no authored name and coincide with no
    ///     geometry id. The link is stated in the cart's manifest record beside the
    ///     geometry pair, so this route needs the cart — a bare <c>.gob</c> yields
    ///     nothing rather than a wrong clip.
    /// </summary>
    public static IReadOnlyList<(int Index, NdsAnimationFile Clip)> ReadClips(
        AssetSource source, int limit = IndexedClipLimit, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        token.ThrowIfCancellationRequested();
        if (!TryReadSetIds(source, out var idA, out var idB))
        {
            return [];
        }

        var archiveNames = source is ArchiveAssetSource archive
            ? archive.Backend.Entries.Select(static entry => Path.GetFileName(entry.Name.Replace('\\', '/')))
                .ToHashSet(StringComparer.OrdinalIgnoreCase)
            : null;
        var clips = new List<(int, NdsAnimationFile)>();
        for (var n = 0; n < limit; n++)
        {
            token.ThrowIfCancellationRequested();
            var name = NdsModelSet.ClipName(idA, idB, n)[2..];
            if ((archiveNames is null || archiveNames.Contains(name)) && ReadClip(source, name) is { } clip)
            {
                clips.Add((n, clip));
            }
        }

        token.ThrowIfCancellationRequested();
        return clips.Count > 0 ? clips : ReadStatedClip(source, idA, idB);
    }

    /// <summary>Reads only the requested source indexes, including entries after a sparse slot.</summary>
    internal static IReadOnlyList<(int Index, NdsAnimationFile Clip)> ReadSelectedClips(
        AssetSource source, IReadOnlyList<int> selection, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!TryReadSetIds(source, out var idA, out var idB))
        {
            return [];
        }

        var clips = new List<(int, NdsAnimationFile)>();
        foreach (var index in selection.Distinct().Order())
        {
            token.ThrowIfCancellationRequested();
            if ((uint)index >= IndexedClipLimit)
            {
                continue;
            }

            if (ReadClip(source, NdsModelSet.ClipName(idA, idB, index)[2..]) is { } clip)
            {
                clips.Add((index, clip));
            }
            else if (index == 0)
            {
                clips.AddRange(ReadStatedClip(source, idA, idB));
            }
        }

        token.ThrowIfCancellationRequested();
        return clips;
    }

    /// <summary>
    ///     The single clip a cart's manifest states for this piece, for the builds
    ///     that spell animation that way. Returns it at index 0 so a caller selects
    ///     it exactly as it selects one of Sk8land's.
    /// </summary>
    private static IReadOnlyList<(int Index, NdsAnimationFile Clip)> ReadStatedClip(
        AssetSource source, uint idA, uint idB)
    {
        if (source is not ArchiveAssetSource archive)
        {
            return [];
        }

        var animationId = NdsModelNaming.For(archive.Backend.FileSystem).AnimationIdFor(idA, idB);
        if (animationId == 0)
        {
            return [];
        }

        return ReadClip(source, $"{animationId:x8}.animation.bin") is { } clip ? [(0, clip)] : [];
    }

    private static NdsAnimationFile? ReadClip(AssetSource source, string companion)
    {
        try
        {
            var data = source.TryReadCompanion(companion);
            return data is not null && NdsAnimationFile.TryParse(data, out var clip) ? clip : null;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException)
        {
            return null;
        }
    }

    private static string NameOf(AssetSource source)
    {
        var name = source.EntryName;
        // A container entry's name has already had the loader's ".\" stripped, while
        // NdsModelSet.TryParseGeometryName wants the spelling the loader uses.
        return name.StartsWith(".\\", StringComparison.Ordinal) ? name : ".\\" + name;
    }
}
