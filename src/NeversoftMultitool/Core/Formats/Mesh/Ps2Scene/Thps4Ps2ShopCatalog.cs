// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;

/// <summary>Complete stock appearances from the selected THPS4 PS2 shop and its original packages.</summary>
/// <remarks>Archive callbacks lend owners until catalog retirement. Owned inputs retire children before parents;
/// a failed disposal leaves the same owner available for retry. This synchronous catalog is not thread-safe.</remarks>
internal sealed class Thps4Ps2ShopCatalog : IDisposable
{
    internal sealed record Asset(string Path, string Source, byte[] Bytes);
    internal sealed record Artwork(string ReplaceTexture, Asset Image);
    internal sealed record Part(string Slot, Asset Skin, Asset Textures, Asset Cas, IReadOnlyList<Artwork> Artwork);
    internal sealed record Prop(string Name, Part Part, Asset Skeleton, Asset DefaultPose, Asset Idle, string IdleName, bool Flipped);
    internal sealed record Inputs(IReadOnlyList<Part> Parts, Thps4PcSkaterBodyShape? BodyShape, Asset Skeleton,
        Asset DefaultPose, Asset Idle, Asset RotationTable, Asset TranslationTable, Prop? Prop);

    internal sealed record ArtworkSource(string ReplaceTexture, AssetSource Image);
    internal sealed record PartSource(string Slot, AssetSource Skin, AssetSource Textures, AssetSource Cas,
        IReadOnlyList<ArtworkSource> Artwork);
    internal sealed record PropSource(string Name, PartSource Part, AssetSource Skeleton, AssetSource DefaultPose,
        AssetSource Idle, string IdleName, bool Flipped);
    internal sealed record Entry(string Id, string DisplayName, string IdleName, bool Flipped,
        IReadOnlyList<PartSource> Parts, Thps4PcSkaterBodyShape? BodyShape, AssetSource Skeleton,
        AssetSource DefaultPose, AssetSource Idle, AssetSource RotationTable, AssetSource TranslationTable, PropSource? Prop);

    private readonly Thps4Ps2ShopSources _sources;
    private readonly MediaInputOwner _owners;
    private bool _retired;

    private Thps4Ps2ShopCatalog(Thps4Ps2ShopSources sources, IReadOnlyList<Entry> entries, IAsyncDisposable[] owners)
    {
        _sources = sources;
        Entries = entries;
        _owners = new MediaInputOwner(owners);
    }

    internal AssetSource ProfileSource => _sources.Profile;
    internal string PhysicalSource => _sources.PhysicalSource;
    internal string DataDirectory => _sources.DataDirectory;
    internal IReadOnlyList<Entry> Entries { get; }
    internal Entry? Find(string id) => Entries.FirstOrDefault(entry => entry.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
    internal static string? FindSourcePath(string input) => Thps4Ps2ShopSources.FindSourcePath(input);

    /// <summary>Retains exact physical sources. Only folder selection may retry its own complete disc.</summary>
    internal static Thps4Ps2ShopCatalog? TryOpen(string input, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (FindSourcePath(input) is not { } path)
        {
            return null;
        }
        var catalog = OpenOwned(path, null, null, token);
        return RetryDisc(input, catalog, fallback => OpenOwned(fallback, null, null, token));
    }

    /// <summary>Borrows roots and nested archives registered by the caller's folder generation.</summary>
    internal static Thps4Ps2ShopCatalog? ReadFolder(string input,
        Func<string, CancellationToken, ArchiveAssetBackend?> openArchive,
        Func<ArchiveAssetBackend, ArchiveEntry, CancellationToken, ArchiveAssetBackend?> openNested,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(openArchive);
        ArgumentNullException.ThrowIfNull(openNested);
        token.ThrowIfCancellationRequested();
        if (FindSourcePath(input) is not { } path)
        {
            return null;
        }
        var catalog = CreateBorrowed(path, openArchive, openNested, null, token);
        return RetryDisc(input, catalog, fallback => CreateBorrowed(fallback, openArchive, openNested, null, token));
    }

    /// <summary>Borrows the explicitly selected WAD/PRE. A physical QB PRE may own same-install companions.</summary>
    internal static Thps4Ps2ShopCatalog? ReadArchive(ArchiveAssetBackend root,
        Func<ArchiveAssetBackend, ArchiveEntry, CancellationToken, ArchiveAssetBackend?> openNested,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(openNested);
        token.ThrowIfCancellationRequested();
        if (root.FileSystem.Parent is not null || FindSourcePath(root.ArchivePath) is not { } path
            || !Path.GetFullPath(root.ArchivePath).Equals(path, StringComparison.OrdinalIgnoreCase)
            || root.Type is not (ArchiveAssetType.Wad or ArchiveAssetType.Pre or ArchiveAssetType.CompressedPre))
        {
            return null;
        }
        return root.Type == ArchiveAssetType.Wad
            ? CreateBorrowed(path, (_, _) => root, openNested, root, token)
            : OpenOwned(path, root, openNested, token);
    }

    private static Thps4Ps2ShopCatalog CreateBorrowed(string path,
        Func<string, CancellationToken, ArchiveAssetBackend?> open,
        Func<ArchiveAssetBackend, ArchiveEntry, CancellationToken, ArchiveAssetBackend?> nested,
        ArchiveAssetBackend? selected, CancellationToken token)
    {
        var sources = Thps4Ps2ShopSources.Create(path, open, nested, selected: selected, token: token);
        return new Thps4Ps2ShopCatalog(sources, Thps4Ps2ShopRecipe.Read(sources, token), []);
    }

    private static Thps4Ps2ShopCatalog OpenOwned(string path, ArchiveAssetBackend? selected,
        Func<ArchiveAssetBackend, ArchiveEntry, CancellationToken, ArchiveAssetBackend?>? borrowedNested,
        CancellationToken token)
    {
        var owners = new List<IAsyncDisposable>();
        try
        {
            ArchiveAssetBackend? Open(string file, CancellationToken cancellation)
            {
                cancellation.ThrowIfCancellationRequested();
                var backend = ArchiveAssetBackend.TryOpen(file);
                if (backend is not null)
                {
                    owners.Insert(0, new ExploreArchiveOwner(backend.FileSystem));
                }
                return backend;
            }
            ArchiveAssetBackend? Nested(ArchiveAssetBackend parent, ArchiveEntry member, CancellationToken cancellation)
            {
                if (borrowedNested is not null)
                {
                    return borrowedNested(parent, member, cancellation);
                }
                var backend = parent.TryOpenNested(member, cancellation);
                if (backend is not null)
                {
                    owners.Insert(0, new ExploreArchiveOwner(backend.FileSystem));
                }
                return backend;
            }
            void Retain(AssetSource file) => owners.Insert(0, new ExploreArchiveOwner(file.OpenRead(token)));
            var sources = Thps4Ps2ShopSources.Create(path, Open, Nested, Retain, selected, token);
            var entries = Thps4Ps2ShopRecipe.Read(sources, token);
            token.ThrowIfCancellationRequested();
            return new Thps4Ps2ShopCatalog(sources, entries, owners.ToArray());
        }
        catch (Exception failure)
        {
            AssetInputRetirement.RetireFailedAdmission(failure, owners.ToArray(), nameof(Thps4Ps2ShopCatalog));
            throw;
        }
    }

    private static Thps4Ps2ShopCatalog RetryDisc(string input, Thps4Ps2ShopCatalog catalog,
        Func<string, Thps4Ps2ShopCatalog> open)
    {
        if (catalog.Entries.Count != 0 || !Directory.Exists(input)
            || Thps4Ps2ShopSources.FindDisc(input) is not { } disc
            || disc.Equals(catalog.PhysicalSource, StringComparison.OrdinalIgnoreCase))
        {
            return catalog;
        }
        // Retire the unsuccessful owned selection before acquiring its replacement; a failed cleanup escapes.
        try
        {
            catalog.Dispose();
        }
        catch (Exception failure)
        {
            failure.Data[StreamingMediaProcess.RetirementDataKey] = catalog;
            throw;
        }
        return open(disc);
    }

    /// <summary>Qualifies the retained profile by exact original ancestor and leaf occurrence.</summary>
    internal AssetReference GetReference(ArchiveAssetSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        ObjectDisposedException.ThrowIf(_retired, this);
        if (ProfileSource is not ArchiveAssetSource profile
            || !ReferenceEquals(profile.Backend.FileSystem, source.Backend.FileSystem)
            || !ReferenceEquals(profile.Entry, source.Entry))
        {
            throw new ArgumentException("The source is not this retained PS2 profile.", nameof(source));
        }
        return _sources.GetReference(profile);
    }

    /// <summary>Reads independent detached payloads from the already resolved outfit; no sibling search is repeated.</summary>
    /// <exception cref="ArgumentException">The entry is not this catalog's original entry object.</exception>
    /// <exception cref="ObjectDisposedException">Retirement has begun.</exception>
    /// <exception cref="OperationCanceledException">The read was canceled.</exception>
    internal Inputs ReadInputs(Entry entry, CancellationToken token = default)
    {
        ObjectDisposedException.ThrowIf(_retired, this);
        ArgumentNullException.ThrowIfNull(entry);
        token.ThrowIfCancellationRequested();
        if (!Entries.Any(candidate => ReferenceEquals(candidate, entry)))
        {
            throw new ArgumentException("The entry does not belong to this PS2 shop catalog.", nameof(entry));
        }
        var loaded = new Dictionary<AssetSource, Asset>(ReferenceEqualityComparer.Instance);
        Asset Read(AssetSource source)
        {
            token.ThrowIfCancellationRequested();
            if (loaded.TryGetValue(source, out var asset))
            {
                return asset;
            }
            asset = new Asset(Thps4Ps2ShopRecipe.AssetPath(source, DataDirectory), source.DisplayName,
                Thps4Ps2ShopRecipe.ReadBytes(source, token));
            loaded.Add(source, asset);
            return asset;
        }
        Part LoadPart(PartSource part) => new(part.Slot, Read(part.Skin), Read(part.Textures), Read(part.Cas),
            Array.AsReadOnly(part.Artwork.Select(art => new Artwork(art.ReplaceTexture, Read(art.Image))).ToArray()));
        var prop = entry.Prop is { } item ? new Prop(item.Name, LoadPart(item.Part), Read(item.Skeleton),
            Read(item.DefaultPose), Read(item.Idle), item.IdleName, item.Flipped) : null;
        var result = new Inputs(Array.AsReadOnly(entry.Parts.Select(LoadPart).ToArray()), entry.BodyShape,
            Read(entry.Skeleton), Read(entry.DefaultPose), Read(entry.Idle), Read(entry.RotationTable), Read(entry.TranslationTable), prop);
        token.ThrowIfCancellationRequested();
        return result;
    }

    public void Dispose()
    {
        _retired = true;
        AssetInputRetirement.RetireOwner(_owners);
    }
}
