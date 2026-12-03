using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.Core.Rendering.Level2d;

/// <summary>A source-owned GBC level background, with a separate terrain diagnostic where decoded.</summary>
public sealed class GbcLevel2DSource : ILevel2DRegionSource
{
    public const string EntrySuffix = ".lvl.gbc";

    private static readonly IReadOnlyList<Level2DLayer> AvailableLayers =
        Array.AsReadOnly<Level2DLayer>([Level2DLayer.Art, Level2DLayer.CollisionDiagnostic]);

    private static readonly IReadOnlyList<Level2DLayer> ArtOnly = Array.AsReadOnly<Level2DLayer>([Level2DLayer.Art]);
    private readonly Func<CancellationToken, DecodedImage> _renderBackground;

    /// <summary>Initializes the immutable optional regional route alongside the original full-render delegates.</summary>
    private Action<int, int, int, int, Memory<byte>, CancellationToken>? BackgroundRegion { get; init; }
    private readonly Func<CancellationToken, DecodedImage>? _renderDiagnostic;

    private GbcLevel2DSource(int levelIndex, string name, int width, int height, string titleLabel,
        string romSha256, Func<CancellationToken, DecodedImage> renderBackground,
        Func<CancellationToken, DecodedImage>? renderDiagnostic = null, int? mapCopyContext = null,
        int? tileStateIndex = null)
    {
        LevelIndex = levelIndex;
        DisplayName = name;
        var stem = new string(name.Select(value => char.IsAsciiLetterOrDigit(value)
            ? char.ToLowerInvariant(value)
            : '_').ToArray()).Trim('_');
        var stateSuffix = GetStateSuffix(mapCopyContext, tileStateIndex);
        EntryName = $"level_{levelIndex:D2}_{stem}{stateSuffix}{EntrySuffix}";
        Width = width;
        Height = height;
        TitleLabel = titleLabel;
        RomSha256 = romSha256;
        MapCopyContext = mapCopyContext;
        TileStateIndex = tileStateIndex;
        _renderBackground = renderBackground;
        _renderDiagnostic = renderDiagnostic;
    }

    public int LevelIndex { get; }
    public string EntryName { get; }
    public int Width { get; }
    public int Height { get; }
    public string TitleLabel { get; }
    public string RomSha256 { get; }
    public string DisplayName { get; }
    public IReadOnlyList<Level2DLayer> Layers => _renderDiagnostic == null ? ArtOnly : AvailableLayers;
    internal int? MapCopyContext { get; }
    internal int? TileStateIndex { get; }
    internal bool IsGeneratedCopy => MapCopyContext == GbcThps3MapCopyCatalog.DescriptorCount;
    internal IReadOnlyList<GbcLevel2DSource> MapCopyStates { get; private init; } = [];
    internal IReadOnlyList<GbcLevel2DSource> TileStates { get; private init; } = [];
    internal IEnumerable<GbcLevel2DSource> MapStates => MapCopyStates.Concat(TileStates);

    private static string GetStateSuffix(int? mapCopyContext, int? tileStateIndex)
    {
        if (mapCopyContext is { } copy)
        {
            return $"_copy_{copy:D2}";
        }

        return tileStateIndex is { } tile ? $"_tiles_{tile:D2}" : string.Empty;
    }

    public Level2DRender? Render(Level2DLayer layer)
    {
        return Render(layer, CancellationToken.None);
    }

    internal Level2DRender? Render(Level2DLayer layer, CancellationToken token)
    {
        var image = RenderImage(layer, token);
        if (image == null)
        {
            return null;
        }

        var rgba = image.Pixels.ToArray();
        return new Level2DRender(image.Width, image.Height, rgba);
    }

    /// <summary>Exposes direct region dimensions for authored art only, preserving diagnostic-layer fallback.</summary>
    /// <param name="layer">The source layer whose regional capability is requested.</param>
    /// <param name="width">Original art width on success; otherwise zero.</param>
    /// <param name="height">Original art height on success; otherwise zero.</param>
    /// <returns>True only for the native background art layer.</returns>
    /// <remarks>The collision diagnostic has its own pixel frame; no alignment with background art is asserted.</remarks>
    public bool TryGetLayerSize(Level2DLayer layer, out int width, out int height)
    {
        var supported = layer == Level2DLayer.Art && BackgroundRegion is not null;
        width = supported ? Width : 0;
        height = supported ? Height : 0;
        return supported;
    }

    /// <summary>Decodes original background cells directly into a bounded borrowed packed RGBA destination.</summary>
    /// <param name="layer">Only authored art supports regional rendering.</param>
    /// <param name="left">Nonnegative source X of the requested rectangle.</param>
    /// <param name="top">Nonnegative source Y of the requested rectangle.</param>
    /// <param name="width">Positive requested width and packed row stride, including right padding.</param>
    /// <param name="height">Positive requested height, including bottom padding.</param>
    /// <param name="destination">Exactly width times height times four bytes borrowed until completion.</param>
    /// <param name="token">Cancels the original catalog's preparation, clearing and cell decoding.</param>
    /// <exception cref="ArgumentException">The layer is unsupported or the exact output byte extent is invalid.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Coordinates, extents or far edges are invalid.</exception>
    /// <exception cref="OperationCanceledException">The source request is canceled.</exception>
    /// <remarks>Right and bottom padding is transparent black. Existing full rendering, export and diagnostic
    /// interpretation remain independent; no complete background image is prepared for this route.</remarks>
    public void RenderRegion(Level2DLayer layer, int left, int top, int width, int height, Memory<byte> destination,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (layer != Level2DLayer.Art || BackgroundRegion is not { } render)
        {
            throw new ArgumentException("This GBC layer does not support regional rendering.", nameof(layer));
        }
        render(left, top, width, height, destination, token);
    }

    /// <summary>A name hint for synthetic rows; LoadLevels separately proves cartridge identity.</summary>
    public static bool Supports(string fileName)
    {
        return fileName.EndsWith(EntrySuffix, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsSupported(ReadOnlySpan<byte> rom)
    {
        return GbcThps1LevelCatalog.IsSupported(rom) || GbcThps2LevelCatalog.IsSupported(rom) ||
               GbcThps3LevelCatalog.IsSupported(rom);
    }

    /// <summary>All rows share one immutable cartridge catalog, never a mutable live emulator state.</summary>
    public static IReadOnlyList<GbcLevel2DSource> LoadLevels(ReadOnlySpan<byte> rom,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (GbcThps1LevelCatalog.IsSupported(rom))
        {
            var thps1 = GbcThps1LevelCatalog.Load(rom, token);
            return Array.AsReadOnly(thps1.Levels.Select(level => new GbcLevel2DSource(level.Index, level.Name,
                level.PixelWidth, level.PixelHeight, "THPS1", thps1.RomSha256,
                cancellation => thps1.RenderBackground(level.Index, cancellation),
                cancellation => thps1.RenderTerrainDiagnostic(level.Index, cancellation))
            {
                BackgroundRegion = (left, top, width, height, destination, cancellation) =>
                    thps1.RenderBackgroundRegion(level.Index, left, top, width, height, destination, cancellation)
            }).ToArray());
        }

        if (GbcThps2LevelCatalog.IsSupported(rom))
        {
            var thps2 = GbcThps2LevelCatalog.Load(rom, token);
            return Array.AsReadOnly(thps2.Levels.Select(level => new GbcLevel2DSource(level.Index, level.Name,
                level.PixelWidth, level.PixelHeight, "THPS2", thps2.RomSha256,
                cancellation => thps2.RenderBackground(level.Index, cancellation),
                cancellation => thps2.RenderTerrainDiagnostic(level.Index, cancellation))
            {
                BackgroundRegion = (left, top, width, height, destination, cancellation) =>
                    thps2.RenderBackgroundRegion(level.Index, left, top, width, height, destination, cancellation)
            }).ToArray());
        }

        var copies = GbcThps3MapCopyCatalog.Load(rom, token);
        var catalog = copies.LevelCatalog;
        return Array.AsReadOnly(catalog.Levels.Select(level => new GbcLevel2DSource(level.Index, level.Name,
            level.PixelWidth, level.PixelHeight, "THPS3", catalog.RomSha256,
            cancellation => catalog.RenderBackground(level.Index, cancellation),
            cancellation => catalog.RenderCollisionDiagnostic(level.Index, cancellation))
        {
            BackgroundRegion = (left, top, width, height, destination, cancellation) =>
                catalog.RenderBackgroundRegion(level.Index, left, top, width, height, destination, cancellation),
            MapCopyStates = Array.AsReadOnly(Enumerable.Range(0, GbcThps3MapCopyCatalog.ContextCount)
                .Where(context => copies.GetContextLevel(context) == level.Index)
                .Select(context => CreateCopyState(copies, level, context)).ToArray()),
            TileStates = Array.AsReadOnly(Enumerable.Range(0, GbcThps3TileStates.CountFor(level.Index))
                .Select(state => CreateTileState(catalog, level, state)).ToArray())
        }).ToArray());
    }

    private static GbcLevel2DSource CreateTileState(GbcThps3LevelCatalog catalog, GbcThps3LevelCatalog.Level level,
        int state)
    {
        return new GbcLevel2DSource(level.Index, level.Name, level.PixelWidth, level.PixelHeight, "THPS3",
            catalog.RomSha256, token => catalog.RenderBackgroundTileState(level.Index, state, token),
            token => catalog.RenderCollisionDiagnostic(level.Index, token), tileStateIndex: state)
        {
            BackgroundRegion = (left, top, width, height, destination, token) =>
                catalog.RenderBackgroundTileStateRegion(level.Index, state, left, top, width, height, destination, token)
        };
    }

    private static GbcLevel2DSource CreateCopyState(GbcThps3MapCopyCatalog copies, GbcThps3LevelCatalog.Level level,
        int context)
    {
        var catalog = copies.LevelCatalog;
        return new GbcLevel2DSource(level.Index, level.Name, level.PixelWidth, level.PixelHeight, "THPS3",
            catalog.RomSha256, token => RenderCopy(false, token), token => RenderCopy(true, token), context);

        DecodedImage RenderCopy(bool collision, CancellationToken token)
        {
            var (_, wram) = copies.ProjectContext(context, token);
            return collision
                ? catalog.RenderCollisionDiagnosticFromMap(level.Index,
                    GbcThps3MapCopyCatalog.ReadCollisionMap(wram, level.WidthMetatiles, level.HeightMetatiles), token)
                : catalog.RenderBackgroundFromMap(level.Index,
                    GbcThps3MapCopyCatalog.ReadVisualMap(wram, level.WidthMetatiles, level.HeightMetatiles), token);
        }
    }

    /// <summary>Encodes one native-resolution layer into a protected sibling stage before publishing its PNG.</summary>
    /// <param name="layer">The authored background or available diagnostic layer to render.</param>
    /// <param name="target">The final PNG path, replaced only after encoding and source checks succeed.</param>
    /// <param name="protectedSources">The cartridge or enclosing archives protected against path and content aliases.</param>
    /// <param name="token">Cancels rendering, stage admission and publication; synchronous PNG encoding is noncancelable.</param>
    /// <exception cref="ArgumentException">The source does not provide the requested layer.</exception>
    /// <exception cref="InvalidDataException">The destination aliases a source or the encoded PNG exceeds 32 MiB.</exception>
    /// <exception cref="OperationCanceledException">Cancellation occurs before publication.</exception>
    /// <exception cref="IOException">Encoding, writing or replacing the destination fails.</exception>
    public void WritePng(Level2DLayer layer, string target, IEnumerable<string?> protectedSources,
        CancellationToken token = default) => WritePngWithDimensions(layer, target, protectedSources, token);

    /// <summary>Retains the original owner and adjacent paths without reading unrelated file contents.</summary>
    internal static IReadOnlyList<string> GetPngProtectedSourcePaths(string? sourcePath, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (sourcePath is null)
        {
            return [];
        }

        var original = Path.GetFullPath(sourcePath);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var sources = new List<string> { original };
        foreach (var adjacent in Directory.EnumerateFiles(Path.GetDirectoryName(original)!))
        {
            token.ThrowIfCancellationRequested();
            if (string.Equals(adjacent, original, comparison))
            {
                continue;
            }
            if (sources.Count >= 4096)
            {
                throw new InvalidDataException("GBC adjacent source inventory exceeds its bound");
            }

            sources.Add(adjacent);
        }
        return sources;
    }

    /// <summary>Returns the dimensions of the encoded layer, which may differ from the background art.</summary>
    internal (int Width, int Height) WritePngWithDimensions(Level2DLayer layer, string target,
        IEnumerable<string?> protectedSources, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var sources = protectedSources as IReadOnlyList<string?> ?? protectedSources.Select(path =>
        {
            token.ThrowIfCancellationRequested();
            return path;
        }).ToArray();
        TransactionalOutputFile.RejectSourceAliases(target, sources, token);
        var image = RenderImage(layer, token)
                          ?? throw new ArgumentException("This GBC level does not provide the requested layer",
                              nameof(layer));
        TransactionalOutputFile.WriteTransactionally(target, sources, temporary =>
        {
            using (var destination = File.Create(temporary))
            {
                PngExporter.WriteAsync(image, destination).GetAwaiter().GetResult();
            }
            if (new FileInfo(temporary).Length > 32 * 1024 * 1024)
            {
                throw new InvalidDataException("GBC level PNG exceeds its output bound");
            }
        }, token);
        return (image.Width, image.Height);
    }

    private DecodedImage? RenderImage(Level2DLayer layer, CancellationToken token)
    {
        return layer switch
        {
            Level2DLayer.Art => _renderBackground(token),
            Level2DLayer.CollisionDiagnostic => _renderDiagnostic?.Invoke(token),
            _ => null
        };
    }
}
