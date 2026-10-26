using NeversoftMultitool.Core.Formats.Texture.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Original Xbox texture-stage declarations; encoded DDS arrays retain every authored mip without conversion.</summary>
internal sealed record DdmTextureSourceState(uint Flags, uint? DetailIndex, float? DetailUvScale, string? DetailName)
{
    /// <summary>Physical PSX header/DDX slot ordinal, independent of the logical material index and display name.</summary>
    internal int? TextureOrdinal { get; init; }
    internal byte[]? DetailDds { get; init; }
    internal bool ClampU => (Flags & 2) != 0;
    internal bool ClampV => (Flags & 4) != 0;
    internal bool LinearMipFilter => (Flags & 0x80) != 0;
    internal bool HasDetail => (Flags & 0x200) != 0;
    // Source units only: no assumed equivalence to the native target's depth format.
    internal bool HasPolygonOffset => (Flags & 0x10) != 0;
    internal float PolygonOffsetFactor => HasPolygonOffset ? -1.5f : 0;
    internal float PolygonOffsetUnits => HasPolygonOffset ? -6f : 0;
}

/// <summary>Resolves logical PSX texture declarations and exact sibling detail assets once per source.</summary>
internal static class DdmTextureSourceCatalog
{
    internal static IReadOnlyDictionary<uint, DdmTextureSourceState?> Read(byte[]? companion,
        AssetSource? source = null, CancellationToken cancellationToken = default)
    {
        if (companion is null)
        {
            return new Dictionary<uint, DdmTextureSourceState?>();
        }
        try
        {
            var names = PsxHashEnumerator.EnumerateAllHashes(companion)?.DetailTextureNames ?? [];
            var headers = PsxLibraryLookup.EnumerateXboxTextureHeaders(companion);
            var result = Index(headers, names);
            var details = new Dictionary<string, byte[]?>(StringComparer.OrdinalIgnoreCase);
            foreach (var index in result.Keys.ToArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var state = result[index];
                if (state?.DetailName is not { } name || source is null)
                {
                    continue;
                }
                if (!details.TryGetValue(name, out var bytes))
                {
                    bytes = ReadExactDetail(source, name);
                    details.Add(name, bytes);
                }
                result[index] = state with { DetailDds = bytes };
            }
            return result;
        }
        catch (Exception exception) when (exception is EndOfStreamException or InvalidDataException or ArgumentOutOfRangeException or OverflowException)
        {
            return new Dictionary<uint, DdmTextureSourceState?>();
        }
    }

    internal static Dictionary<uint, DdmTextureSourceState?> Index(IEnumerable<PsxTextureHeader> headers,
        IReadOnlyList<string> detailNames)
    {
        ArgumentNullException.ThrowIfNull(headers);
        ArgumentNullException.ThrowIfNull(detailNames);
        var result = new Dictionary<uint, DdmTextureSourceState?>();
        var ordinal = 0;
        foreach (var header in headers)
        {
            var name = header.DetailIndex is { } index && index < detailNames.Count
                ? detailNames[(int)index] : null;
            var state = new DdmTextureSourceState(header.Unk, header.DetailIndex, header.DetailUvScale, name)
            {
                TextureOrdinal = ordinal++
            };
            if (result.TryGetValue(header.Index, out var existing) && existing != state)
            {
                // Once poisoned, later matching records cannot silently restore an ambiguous declaration.
                result[header.Index] = null;
            }
            else
            {
                result[header.Index] = state;
            }
        }
        return result;
    }

    private static byte[]? ReadExactDetail(AssetSource source, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." ||
            name.IndexOfAny(['/', '\\', ':']) >= 0)
        {
            return null;
        }
        return source.TryReadRelativeCompanion("detail/" + name + ".dds");
    }
}
