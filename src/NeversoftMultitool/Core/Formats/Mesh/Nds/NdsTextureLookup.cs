using System.Collections.Concurrent;
using System.Globalization;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gob;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Texture.Nds;

namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>
///     Resolves DS texture banks and their separate texel blobs.
///     A model's bank is STATED rather than inferred whenever the model's name was
///     recovered — the two share the model set's first id (see
///     <see cref="NdsModelSet" />). For a model with no recovered name the bank falls
///     back to <see cref="NdsTextureBankResolver" />, which joins on the GX state
///     both sides declare and speaks only when exactly one bank is compatible.
/// </summary>
public sealed class NdsTextureLookup
{
    private readonly Lazy<BankCatalog> _catalog;
    private readonly Dictionary<uint, ArchiveEntry?> _entriesByKey = [];
    private readonly IArchiveFileSystem _container;
    private readonly ConcurrentDictionary<uint, BankCandidate> _namedBanks = new();
    private readonly Dictionary<uint, ArchiveEntry> _texels = [];

    private NdsTextureLookup(IArchiveFileSystem container, CancellationToken cancellationToken)
    {
        _container = container;
        foreach (var entry in container.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_entriesByKey.TryAdd(entry.Crc, entry))
            {
                _entriesByKey[entry.Crc] = null;
            }

            var name = entry.Name;
            if (name.EndsWith(".texture.bin", StringComparison.OrdinalIgnoreCase)
                && uint.TryParse(name.AsSpan(0, Math.Min(8, name.Length)),
                    NumberStyles.HexNumber, null, out var id))
            {
                _texels[id] = entry;
            }
        }

        _catalog = new Lazy<BankCatalog>(() => ReadCatalog(cancellationToken));
    }

    public static NdsTextureLookup Build(
        IArchiveFileSystem container,
        CancellationToken cancellationToken = default)
    {
        var lookup = new NdsTextureLookup(container, cancellationToken);
        _ = lookup._catalog.Value;
        return lookup;
    }

    /// <summary>Indexes entries for a level whose model sets carry their bank names.</summary>
    internal static NdsTextureLookup ForLevel(
        IArchiveFileSystem container, CancellationToken cancellationToken)
    {
        return new NdsTextureLookup(container, cancellationToken);
    }

    private BankCatalog ReadCatalog(CancellationToken cancellationToken)
    {
        var catalog = new BankCatalog();
        foreach (var entry in _container.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ReadEntry(entry) is { } data
                && NdsTextureBank.TryParseValidated(data, PixelLength, out var bank))
            {
                catalog.Banks.Add(bank);
                catalog.ByKey[entry.Crc] = bank;
            }
        }

        return catalog;
    }

    /// <summary>
    ///     The bank for one model. Prefers the binding the loader spells — the model
    ///     set's own id — and falls back to the GX-state join when the model's name
    ///     was not recovered.
    /// </summary>
    public NdsTextureSource? For(ArchiveEntry entry, IReadOnlyList<NdsGeometryGroup> groups)
    {
        if (NdsModelSet.TryParseGeometryName(GobNames.TryResolve(entry.Crc), out var idA, out _))
        {
            uint key = NdsModelSet.TextureBankKey(idA);
            if (_entriesByKey.TryGetValue(key, out var bankEntry))
            {
                if ((_catalog.IsValueCreated || bankEntry is null)
                    && _catalog.Value.ByKey.TryGetValue(key, out var stated))
                {
                    return new NdsTextureSource(stated, ReadTexels);
                }

                if (bankEntry is not null)
                {
                    var candidate = ReadNamedBank(key, bankEntry);
                    if (candidate?.Bank is { } validated)
                    {
                        return new NdsTextureSource(validated, ReadTexels);
                    }

                    if (candidate?.Data is { } data)
                    {
                        return ResolveNamedBank(data, groups);
                    }
                }
            }
        }

        if (!groups.Any(static group => group.Indices.Count > 0
                                        && group.Material is { HasTexture: true, TextureIndex: >= 0 }))
        {
            return null;
        }

        var joined = NdsTextureBankResolver.Resolve(groups, _catalog.Value.Banks);
        return joined == null ? null : new NdsTextureSource(joined, ReadTexels);
    }

    private long? PixelLength(uint id)
    {
        return _texels.GetValueOrDefault(id)?.Size;
    }

    private BankCandidate? ReadNamedBank(uint key, ArchiveEntry entry)
    {
        if (_namedBanks.TryGetValue(key, out var candidate))
        {
            return candidate;
        }

        var data = ReadEntry(entry);
        if (data is null)
        {
            return null;
        }

        candidate = NdsTextureBank.TryParseValidated(data, PixelLength, out var bank)
            ? new BankCandidate(bank, null)
            : new BankCandidate(null, data);
        return _namedBanks.GetOrAdd(key, candidate);
    }

    private NdsTextureSource? ResolveNamedBank(byte[] data, IReadOnlyList<NdsGeometryGroup> groups)
    {
        int[] referencedSlots = groups
            .Where(group => group.Indices.Count > 0 && group.Material.HasTexture)
            .Select(group => group.Material.TextureIndex)
            .Distinct()
            .ToArray();
        return NdsTextureBank.TryParseNamedModelBank(data, referencedSlots,
            id => FindTexels(id)?.Size, out var named)
            ? new NdsTextureSource(named, ReadTexels)
            : null;
    }

    private ArchiveEntry? FindTexels(uint pixelId)
        => _texels.GetValueOrDefault(pixelId) ??
           _entriesByKey.GetValueOrDefault(GobNames.Hash($".\\{pixelId:x8}.texture.bin"));

    private byte[]? ReadTexels(uint pixelId)
        => FindTexels(pixelId) is { } entry ? ReadEntry(entry) : null;

    private byte[]? ReadEntry(ArchiveEntry entry)
    {
        try
        {
            return _container.ReadEntry(entry);
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
        {
            return null;
        }
    }

    private sealed class BankCatalog
    {
        public List<IReadOnlyList<NdsTextureEntry>> Banks { get; } = [];
        public Dictionary<uint, IReadOnlyList<NdsTextureEntry>> ByKey { get; } = [];
    }

    private readonly record struct BankCandidate(IReadOnlyList<NdsTextureEntry>? Bank, byte[]? Data);
}
