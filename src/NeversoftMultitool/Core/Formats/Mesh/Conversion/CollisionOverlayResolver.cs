using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Collision;
using NeversoftMultitool.Core.Formats.Gob;
using NeversoftMultitool.Core.Formats.Mesh.N64;
using NeversoftMultitool.Core.Formats.Mesh.Nds;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Resolves a collision surface only when the render scene either owns the
///     collision topology inline or has an exact, proof-bound companion. This
///     deliberately does not search ancestors or guess between hash-named PAK
///     entries: a false match puts unrelated worlds in one coordinate space and
///     is worse than no overlay.
/// </summary>
internal static partial class CollisionOverlayResolver
{
    private const uint PakCollisionTypeHash = 0x72A6D78C; // QbKey(".col")

    private static StringComparison PathComparison => OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    /// <summary>
    ///     Returns true when an inline collision payload is structurally usable
    ///     or precisely one supported companion resolves. Filesystem companions
    ///     stay in the scene's directory; archive companions require precisely
    ///     one match in the selected entry's directory and do not use the asset
    ///     source's archive-wide fallback.
    /// </summary>
    public static bool HasSupportedCompanion(
        AssetSource source,
        string sceneFileName,
        ModelSourceKind sourceKind,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (sourceKind == ModelSourceKind.Psx)
        {
            return HasSupportedInlinePsx(source, sceneFileName);
        }

        if (sourceKind == ModelSourceKind.RenderWareBsp)
        {
            return HasSupportedInlineRwBsp(source);
        }

        if (sourceKind == ModelSourceKind.N64Model)
        {
            return HasSupportedInlineN64(source);
        }

        if (sourceKind == ModelSourceKind.NdsLevel)
        {
            return HasSupportedNdsLevelCompanion(source, cancellationToken);
        }

        if (sourceKind == ModelSourceKind.XbxScene && ConsoleHavokLevelCollision.IsCandidate(source))
        {
            return ConsoleHavokLevelCollision.HasSupportedCompanion(source, cancellationToken);
        }

        if (IsProject8PspWorldzoneCandidate(source, sceneFileName, sourceKind))
        {
            return TryReadProject8PspPackageCollision(
                source,
                sceneFileName,
                cancellationToken,
                out _,
                out _,
                out _);
        }

        // THUG2 Xbox/Windows ships direct and extracted-PRE scene trees. The
        // main-to-collision relation is exact only for the fingerprinted final
        // manifests; keep the recognized namespace terminal so skies, editor
        // residue, and damaged/ambiguous owners cannot inherit generic pairs.
        if (sourceKind == ModelSourceKind.XbxScene && source is ArchiveAssetSource packed
            && Thug2XbxPackedParkCatalog.IsCanonicalSceneCandidate(packed, cancellationToken))
        {
            return Thug2XbxPackedCollision.HasSupportedCompanion(packed, sceneFileName, cancellationToken);
        }

        if (sourceKind == ModelSourceKind.XbxScene
            && Thug2XbxLevelManifest.IsCanonicalSceneCandidate(
                source, cancellationToken))
        {
            return HasSupportedThug2XbxCompanion(
                source, sceneFileName, cancellationToken);
        }

        if (sourceKind == ModelSourceKind.XbxScene
            && NgcCollisionBindingResolver.IsSceneName(sceneFileName))
        {
            return NgcCollisionBindingResolver.HasRenderableCompanionForScene(source, sceneFileName);
        }

        // THPS4's loose and WAD mains own packaged v8 COLs, including both dictionary
        // and shell components for editors. Rejecting that ownership is terminal.
        if (sourceKind == ModelSourceKind.Ps2Geom
            && Thps4Ps2LevelManifest.IsCanonicalSceneCandidate(source, cancellationToken))
        {
            return Thps4Ps2CollisionSources.TryRead(
                source, sceneFileName, cancellationToken, out _, out _);
        }

        // THUG's direct GEOMs live in SKATE5.WAD while the selected main owns
        // collision through one exact nested <owner>col[_NET].pre entry. Treat
        // the whole canonical scene namespace as terminal so skies,
        // residue, and malformed owners cannot inherit a same-stem collision.
        if (sourceKind == ModelSourceKind.Ps2Geom
            && ThugPs2LevelManifest.IsCanonicalSceneCandidate(
                source, cancellationToken))
        {
            return HasSupportedThugPs2Companion(
                source, sceneFileName, cancellationToken);
        }

        // THUG2's canonical level tree contains same-stem GEOM/COL pairs for
        // mains, skies, editor parts, front-end assets, and development residue.
        // Once that authored namespace is recognized, selection is terminal:
        // rejected members must never fall through to the generic basename
        // heuristic. Archive-backed DATAP.WAD members use the same exact
        // manifest ownership and remain terminal when that proof fails.
        if (IsThug2Ps2CanonicalTreeCandidate(source, sourceKind, cancellationToken))
        {
            return HasSupportedThug2Ps2Companion(
                source, sceneFileName, cancellationToken);
        }

        return FindUniqueCandidateName(source, sceneFileName, sourceKind) != null;
    }

    /// <summary>
    ///     Adds an optional, translucent collision surface. A missing, ambiguous,
    ///     mislabeled, or malformed inline source/companion leaves the render
    ///     document unchanged.
    /// </summary>
    public static bool TryPopulate(
        ModelDocument document,
        AssetSource source,
        string sceneFileName,
        ModelSourceKind sourceKind,
        float xbxCoordinateScale = 1f,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (document.NativeMetadata.OfType<CollisionOverlayRenderMetadata>().Any())
        {
            return false;
        }

        if (sourceKind == ModelSourceKind.Psx)
        {
            return TryPopulateInlinePsx(document, source, sceneFileName);
        }

        if (sourceKind == ModelSourceKind.RenderWareBsp)
        {
            return TryPopulateInlineRwBsp(document, sceneFileName);
        }

        if (sourceKind == ModelSourceKind.N64Model)
        {
            return TryPopulateInlineN64(document, source, sceneFileName);
        }

        if (sourceKind == ModelSourceKind.NdsLevel)
        {
            return TryPopulateNdsLevel(document, source, cancellationToken);
        }

        if (document.NativeSource is XbxSceneNativeSource { IsConsoleHavokPark: true })
        {
            return ConsoleHavokLevelCollision.TryPopulate(document, source, xbxCoordinateScale, cancellationToken);
        }

        if (IsProject8PspWorldzoneCandidate(source, sceneFileName, sourceKind))
        {
            return TryPopulateProject8Psp(
                document,
                source,
                sceneFileName,
                xbxCoordinateScale,
                cancellationToken);
        }

        if (sourceKind == ModelSourceKind.XbxScene && source is ArchiveAssetSource packed
            && Thug2XbxPackedParkCatalog.IsCanonicalSceneCandidate(packed, cancellationToken))
        {
            return Thug2XbxPackedCollision.TryPopulate(document, packed, sceneFileName,
                xbxCoordinateScale, cancellationToken);
        }

        if (sourceKind == ModelSourceKind.XbxScene
            && Thug2XbxLevelManifest.IsCanonicalSceneCandidate(
                source, cancellationToken))
        {
            return TryPopulateThug2Xbx(
                document,
                source,
                sceneFileName,
                xbxCoordinateScale,
                cancellationToken);
        }

        if (sourceKind == ModelSourceKind.XbxScene
            && NgcCollisionBindingResolver.IsSceneName(sceneFileName))
        {
            return TryPopulateNgc(
                document, source, sceneFileName, xbxCoordinateScale);
        }

        if (sourceKind == ModelSourceKind.Ps2Geom
            && Thps4Ps2LevelManifest.IsCanonicalSceneCandidate(source, cancellationToken))
        {
            return TryPopulateThps4Ps2(document, source, sceneFileName, cancellationToken);
        }

        if (sourceKind == ModelSourceKind.Ps2Geom
            && ThugPs2LevelManifest.IsCanonicalSceneCandidate(
                source, cancellationToken))
        {
            return TryPopulateThugPs2(
                document,
                source,
                sceneFileName,
                cancellationToken);
        }

        if (IsThug2Ps2CanonicalTreeCandidate(source, sourceKind, cancellationToken))
        {
            return TryPopulateThug2Ps2(
                document,
                source,
                sceneFileName,
                cancellationToken);
        }

        var companionName = FindUniqueCandidateName(source, sceneFileName, sourceKind);
        if (companionName == null)
        {
            return false;
        }

        if (sourceKind == ModelSourceKind.Ddm)
        {
            return TryPopulateThps2XDdm(
                document, source, companionName);
        }

        DocumentMutationSnapshot? mutation = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var data = source.TryReadCompanion(companionName);
            cancellationToken.ThrowIfCancellationRequested();
            if (data == null || !MatchesPlatformEncoding(companionName, data))
            {
                return false;
            }

            var scene = ColFile.Parse(data);
            cancellationToken.ThrowIfCancellationRequested();
            if (!HasRenderableTriangle(scene, cancellationToken))
            {
                return false;
            }

            if (document.NativeMetadata.OfType<Thps4PcLevelCompositionMetadata>().Any())
            {
                scene = LevelParts.Place(scene, source, document, cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            mutation = DocumentMutationSnapshot.Capture(document);
            var before = CountDocumentTriangles(document);
            CollisionGeometryWriter.PopulateCollision(
                document,
                scene,
                true,
                sourceKind == ModelSourceKind.XbxScene
                    ? xbxCoordinateScale
                    : 1f,
                cancellationToken);
            var added = CountDocumentTriangles(document) - before;
            if (added <= 0)
            {
                mutation.Value.Restore(document);
                return false;
            }

            document.NativeMetadata.Add(new CollisionOverlayRenderMetadata(
                companionName,
                scene.Objects.Length,
                added));
            return true;
        }
        catch (OperationCanceledException)
        {
            mutation?.Restore(document);
            throw;
        }
        catch (Exception ex) when (ex is InvalidDataException
                                       or IOException
                                       or UnauthorizedAccessException
                                       or OverflowException
                                       or ArgumentException
                                       or IndexOutOfRangeException
                                       or NotSupportedException)
        {
            // Optional composition must never make an otherwise readable level
            // fail. The standalone COL route remains available for diagnostics.
            mutation?.Restore(document);
            return false;
        }
    }

    private static bool HasSupportedThugPs2Companion(
        AssetSource source,
        string sceneFileName,
        CancellationToken cancellationToken)
    {
        try
        {
            return TryReadThugPs2Collision(
                source,
                sceneFileName,
                cancellationToken,
                out _,
                out _,
                out _);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (IsOptionalCollisionFailure(ex))
        {
            return false;
        }
    }

    private static bool TryPopulateThugPs2(
        ModelDocument document,
        AssetSource source,
        string sceneFileName,
        CancellationToken cancellationToken)
    {
        DocumentMutationSnapshot? mutation = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (document.SourceKind != ModelSourceKind.Ps2Geom
                || document.NativeSource is not Ps2GeomNativeSource
                || !TryReadThugPs2Collision(
                    source,
                    sceneFileName,
                    cancellationToken,
                    out var composition,
                    out var companionName,
                    out var collision)
                || composition == null
                || companionName == null
                || collision == null
                || !HasMatchingThugPs2Composition(document, composition))
            {
                return false;
            }

            collision = LevelParts.Place(collision, composition.LevelSource, document, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            mutation = DocumentMutationSnapshot.Capture(document);
            var before = CountDocumentTriangles(document);
            CollisionGeometryWriter.PopulateCollision(
                document,
                collision,
                true,
                cancellationToken: cancellationToken);
            var added = CountDocumentTriangles(document) - before;
            if (added <= 0)
            {
                mutation.Value.Restore(document);
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            document.NativeMetadata.Add(new CollisionOverlayRenderMetadata(
                companionName,
                collision.Objects.Length,
                added));
            return true;
        }
        catch (OperationCanceledException)
        {
            mutation?.Restore(document);
            throw;
        }
        catch (Exception ex) when (IsOptionalCollisionFailure(ex))
        {
            mutation?.Restore(document);
            return false;
        }
    }

    private static bool HasMatchingThugPs2Composition(
        ModelDocument document,
        ThugPs2LevelManifest.Resolved composition)
    {
        var owners = document.NativeMetadata
            .OfType<ThugPs2LevelCompositionMetadata>()
            .Take(2)
            .ToArray();
        if (owners.Length != 1)
        {
            return false;
        }

        var owner = owners[0];
        return string.Equals(
                   owner.StructureName,
                   composition.ManifestEntry.StructureName,
                   StringComparison.Ordinal)
               && string.Equals(
                   owner.LevelSceneName,
                   Path.GetFileName(composition.LevelScenePath),
                   StringComparison.OrdinalIgnoreCase)
               && string.Equals(
                   owner.SkySceneName,
                   composition.SkyScenePath == null
                       ? null
                       : Path.GetFileName(composition.SkyScenePath),
                   StringComparison.OrdinalIgnoreCase)
               && string.Equals(
                   owner.OuterShellSceneName,
                   composition.OuterShellScenePath == null
                       ? null
                       : Path.GetFileName(composition.OuterShellScenePath),
                   StringComparison.OrdinalIgnoreCase)
               && owner.IsNetworkVariant == composition.IsNetworkVariant;
    }

    internal static bool TryReadThugPs2Collision(
        AssetSource source,
        string sceneFileName,
        CancellationToken cancellationToken,
        out ThugPs2LevelManifest.Resolved? composition,
        out string? companionName,
        out ColScene? collision)
    {
        composition = null;
        companionName = null;
        collision = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!string.Equals(
                    Path.GetFileName(source.EntryName),
                    Path.GetFileName(sceneFileName),
                    StringComparison.OrdinalIgnoreCase)
                || !ThugPs2LevelManifest.TryResolve(
                    source,
                    out composition,
                    cancellationToken)
                || composition == null)
            {
                composition = null;
                return false;
            }

            var data = ThugPs2LevelManifest.ReadRawPackagedCollision(
                composition,
                out companionName,
                cancellationToken);
            if (data == null || companionName == null)
            {
                composition = null;
                companionName = null;
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (data.Length < 36
                || BinaryPrimitives.ReadInt32LittleEndian(data) != 9
                || BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(32)) == 0)
            {
                composition = null;
                companionName = null;
                return false;
            }

            var parsed = ColFile.Parse(data);
            cancellationToken.ThrowIfCancellationRequested();
            if (parsed.Version != 9
                || !HasExactThugPs2V9CollisionLayout(
                    data,
                    parsed,
                    cancellationToken)
                || !HasRenderableTriangle(parsed, cancellationToken)
                || !TryGetCollisionBounds(parsed, cancellationToken, out _, out _))
            {
                composition = null;
                companionName = null;
                return false;
            }

            collision = parsed;
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (IsOptionalCollisionFailure(ex))
        {
            composition = null;
            companionName = null;
            collision = null;
            return false;
        }
    }

    private static bool IsThug2Ps2CanonicalTreeCandidate(
        AssetSource source,
        ModelSourceKind sourceKind,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (sourceKind != ModelSourceKind.Ps2Geom)
        {
            return false;
        }

        if (source.FileSystemPath is { } scenePath)
        {
            return Thug2Ps2LevelManifest.IsCanonicalLevelTreeScenePath(scenePath)
                   && Thug2Ps2LevelManifest.HasCanonicalManifestAnchor(
                       scenePath, cancellationToken);
        }

        if (source is not ArchiveAssetSource archive
            || archive.Backend.Type != ArchiveAssetType.Wad
            || archive.Backend.FileSystem.NestingDepth != 0
            || !Path.GetFileName(archive.Backend.ArchivePath)
                .Equals("DATAP.WAD", StringComparison.OrdinalIgnoreCase)
            || !IsDirectThug2ArchiveLevelScene(archive.Entry))
        {
            return false;
        }

        // Recognize the shipping root without parsing it here, preventing any of
        // its 90 direct levels/<owner> GEOM entries from acquiring collision merely
        // because a same-stem basename exists. Either surviving manifest path keeps
        // a damaged root terminal even when the complete ownership proof cannot run.
        var hasLevelsManifest = HasArchivePath(
            archive.Backend.Entries,
            "scripts/game/levels.qb",
            cancellationToken);
        var hasMenuManifest = HasArchivePath(
            archive.Backend.Entries,
            "scripts/game/menu/gamemenu_levelselect.qb",
            cancellationToken);
        return hasLevelsManifest || hasMenuManifest;
    }

    private static bool IsDirectThug2ArchiveLevelScene(ArchiveEntry entry)
    {
        var normalized = NormalizeArchivePath(entry.FullName);
        var parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 3
               && parts[0].Equals("levels", StringComparison.OrdinalIgnoreCase)
               && parts[1].Length > 0
               && parts[2].Length > ".geom.ps2".Length
               && parts[2].EndsWith(".geom.ps2", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasArchivePath(
        IEnumerable<ArchiveEntry> entries,
        string expectedPath,
        CancellationToken cancellationToken)
    {
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (NormalizeArchivePath(entry.FullName)
                .Equals(expectedPath, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasSupportedThug2XbxCompanion(
        AssetSource source,
        string sceneFileName,
        CancellationToken cancellationToken)
    {
        try
        {
            if (!TryReadThug2XbxCollision(
                    source,
                    sceneFileName,
                    cancellationToken,
                    out var composition,
                    out _,
                    out _)
                || composition == null)
            {
                return false;
            }

            // The overlay attaches only to the authored main+sky document.
            // Do not advertise a checkbox that can only no-op because one of
            // the exact render companions is damaged.
            cancellationToken.ThrowIfCancellationRequested();
            var skyScene = XbxSceneFile.Parse(composition.SkyScenePath);
            if (skyScene.TotalTriangles <= 0)
            {
                return false;
            }

            var mainProvider = MeshCompanionResolver.BuildXbxSceneTextureProvider(
                new FileSystemAssetSource(composition.LevelScenePath),
                composition.ManifestEntry.LevelName
                + (composition.IsNetworkVariant ? "_net" : string.Empty),
                composition.LevelTexturePath);
            cancellationToken.ThrowIfCancellationRequested();
            var skyProvider = MeshCompanionResolver.BuildXbxSceneTextureProvider(
                new FileSystemAssetSource(composition.SkyScenePath),
                composition.ManifestEntry.SkyName,
                composition.SkyTexturePath);
            return mainProvider != null && skyProvider != null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (IsOptionalCollisionFailure(ex))
        {
            return false;
        }
    }

    private static bool TryPopulateThug2Xbx(
        ModelDocument document,
        AssetSource source,
        string sceneFileName,
        float positionScale,
        CancellationToken cancellationToken = default)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (document.SourceKind != ModelSourceKind.XbxScene
                || document.NativeSource is not XbxSceneNativeSource
                || !TryReadThug2XbxCollision(
                    source,
                    sceneFileName,
                    cancellationToken,
                    out var composition,
                    out var companionName,
                    out var collision)
                || composition == null
                || companionName == null
                || collision == null
                || !HasMatchingThug2XbxComposition(document, composition))
            {
                return false;
            }

            return AppendThug2XbxCollision(document, LevelParts.Place(collision, source, document, cancellationToken),
                companionName, positionScale, cancellationToken);
        }
        catch (Exception error) when (Thug2XbxLevelComposer.IsOptionalFailure(error))
        {
            return false;
        }
    }

    /// <summary>Atomically appends already validated THUG2 collision, restoring all document collections on failure.</summary>
    /// <param name="document">The admitted main/sky document.</param>
    /// <param name="collision">Decoded and source-bound collision.</param>
    /// <param name="companionName">The exact original member name.</param>
    /// <param name="positionScale">The same coordinate scale used for both render layers.</param>
    /// <param name="cancellationToken">Cancels before publication and during geometry generation.</param>
    /// <returns>Whether a nonempty overlay was committed.</returns>
    internal static bool AppendThug2XbxCollision(ModelDocument document, ColScene collision,
        string companionName, float positionScale, CancellationToken cancellationToken)
    {
        DocumentMutationSnapshot? mutation = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            mutation = DocumentMutationSnapshot.Capture(document);
            var before = CountDocumentTriangles(document);
            CollisionGeometryWriter.PopulateCollision(
                document,
                collision,
                true,
                positionScale,
                cancellationToken);
            var added = CountDocumentTriangles(document) - before;
            if (added <= 0)
            {
                mutation.Value.Restore(document);
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            document.NativeMetadata.Add(new CollisionOverlayRenderMetadata(
                companionName,
                collision.Objects.Length,
                added));
            return true;
        }
        catch (OperationCanceledException)
        {
            mutation?.Restore(document);
            throw;
        }
        catch (Exception ex) when (IsOptionalCollisionFailure(ex))
        {
            mutation?.Restore(document);
            return false;
        }
    }

    private static bool HasMatchingThug2XbxComposition(
        ModelDocument document,
        Thug2XbxLevelManifest.Resolved composition)
    {
        var owners = document.NativeMetadata
            .OfType<Thug2XbxLevelCompositionMetadata>()
            .Take(2)
            .ToArray();
        if (owners.Length != 1)
        {
            return false;
        }

        var owner = owners[0];
        var expectedLayout = composition.SourceLayout switch
        {
            Thug2XbxLevelManifest.Layout.XboxExtractedPre => "xbox_pre",
            Thug2XbxLevelManifest.Layout.WindowsExtractedPre => "windows_pre",
            Thug2XbxLevelManifest.Layout.WindowsDirect => "windows_direct",
            _ => string.Empty
        };
        return expectedLayout.Length > 0
               && string.Equals(
                   owner.SourceLayout,
                   expectedLayout,
                   StringComparison.Ordinal)
               && string.Equals(
                   owner.BuildLabel,
                   composition.BuildLabel,
                   StringComparison.Ordinal)
               && string.Equals(
                   owner.StructureName,
                   composition.ManifestEntry.StructureName,
                   StringComparison.Ordinal)
               && string.Equals(
                   owner.LevelSceneName,
                   Path.GetFileName(composition.LevelScenePath),
                   StringComparison.OrdinalIgnoreCase)
               && string.Equals(
                   owner.SkySceneName,
                   Path.GetFileName(composition.SkyScenePath),
                   StringComparison.OrdinalIgnoreCase)
               && owner.IsNetworkVariant == composition.IsNetworkVariant;
    }

    internal static bool TryReadThug2XbxCollision(
        AssetSource source,
        string sceneFileName,
        CancellationToken cancellationToken,
        out Thug2XbxLevelManifest.Resolved? composition,
        out string? companionName,
        out ColScene? collision)
    {
        composition = null;
        companionName = null;
        collision = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (source.FileSystemPath is not { } scenePath
                || !string.Equals(
                    Path.GetFileName(source.EntryName),
                    Path.GetFileName(sceneFileName),
                    StringComparison.OrdinalIgnoreCase)
                || !Thug2XbxLevelManifest.TryResolve(
                    scenePath, out composition, cancellationToken)
                || composition?.CollisionPath == null)
            {
                composition = null;
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var sceneData = source.ReadBytes();
            var collisionData = File.ReadAllBytes(composition.CollisionPath);
            if (!TryValidateThug2XbxCollision(sceneData, collisionData, out var parsed, cancellationToken))
            {
                composition = null;
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            companionName = Path.GetFileName(composition.CollisionPath);
            collision = parsed;
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (IsOptionalCollisionFailure(ex))
        {
            composition = null;
            companionName = null;
            collision = null;
            return false;
        }
    }

    /// <summary>Validates the exact v10 layout, finite overlapping bounds and shared object identity for either source layout.</summary>
    /// <param name="sceneData">Owned bytes of the selected main scene.</param>
    /// <param name="collisionData">Owned bytes of its unique authored collision member.</param>
    /// <param name="cancellationToken">Cancels decoding and validation.</param>
    /// <param name="collision">The complete decoded result on success.</param>
    /// <returns>Whether the collision is structurally usable and belongs to the main.</returns>
    internal static bool TryValidateThug2XbxCollision(byte[] sceneData, byte[] collisionData,
        out ColScene? collision, CancellationToken cancellationToken)
    {
        collision = null;
        cancellationToken.ThrowIfCancellationRequested();
        if (!XbxSceneFile.IsXbxScene(sceneData)) return false;
        var renderScene = XbxSceneFile.Parse(sceneData);
        if (collisionData.Length < 36
            || BinaryPrimitives.ReadInt32LittleEndian(collisionData) != 10
            || BinaryPrimitives.ReadUInt32LittleEndian(
                collisionData.AsSpan(32)) == 0)
        {
            return false;
        }

        var parsed = ColFile.Parse(collisionData);
        cancellationToken.ThrowIfCancellationRequested();
        if (renderScene.TotalTriangles <= 0
            || parsed.Version != 10
            || !HasExactV10CollisionLayout(
                collisionData,
                parsed,
                cancellationToken)
            || !HasRenderableTriangle(parsed, cancellationToken)
            || !TryGetSceneBounds(
                renderScene, cancellationToken, out var sceneMin, out var sceneMax)
            || !TryGetCollisionBounds(
                parsed, cancellationToken, out var collisionMin, out var collisionMax)
            || !BoundsOverlap(sceneMin, sceneMax, collisionMin, collisionMax)
            || !HasSharedSceneObjectChecksum(
                renderScene, parsed, cancellationToken))
        {
            return false;
        }

        cancellationToken.ThrowIfCancellationRequested();
        collision = parsed;
        return true;
    }

    private static bool HasSharedSceneObjectChecksum(
        XbxScene.XbxScene scene,
        ColScene collision,
        CancellationToken cancellationToken)
    {
        var sceneChecksums = new HashSet<uint>();
        foreach (var sector in scene.Sectors)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (sector.Checksum != 0 && sector.Meshes.Length > 0)
            {
                sceneChecksums.Add(sector.Checksum);
            }
        }

        if (sceneChecksums.Count == 0)
        {
            return false;
        }

        foreach (var checksum in collision.Objects.Select(static obj => obj.Checksum))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (checksum != 0 && sceneChecksums.Contains(checksum))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasSupportedThug2Ps2Companion(
        AssetSource source,
        string sceneFileName,
        CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return TryReadThug2Ps2Collision(
                source,
                sceneFileName,
                cancellationToken,
                out _,
                out _,
                out _);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (IsOptionalCollisionFailure(ex))
        {
            return false;
        }
    }

    private static bool TryPopulateThug2Ps2(
        ModelDocument document,
        AssetSource source,
        string sceneFileName,
        CancellationToken cancellationToken)
    {
        DocumentMutationSnapshot? mutation = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (document.SourceKind != ModelSourceKind.Ps2Geom
                || document.NativeSource is not Ps2GeomNativeSource
                || !TryReadThug2Ps2Collision(
                    source,
                    sceneFileName,
                    cancellationToken,
                    out var composition,
                    out var companionName,
                    out var collision)
                || composition == null
                || companionName == null
                || collision == null
                || !HasMatchingThug2Ps2Composition(document, composition))
            {
                return false;
            }

            collision = LevelParts.Place(collision, composition.LevelSource, document, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            mutation = DocumentMutationSnapshot.Capture(document);
            var before = CountDocumentTriangles(document);
            CollisionGeometryWriter.PopulateCollision(
                document,
                collision,
                true,
                cancellationToken: cancellationToken);
            var added = CountDocumentTriangles(document) - before;
            if (added <= 0)
            {
                mutation.Value.Restore(document);
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            document.NativeMetadata.Add(new CollisionOverlayRenderMetadata(
                companionName,
                collision.Objects.Length,
                added));
            return true;
        }
        catch (OperationCanceledException)
        {
            mutation?.Restore(document);
            throw;
        }
        catch (Exception ex) when (IsOptionalCollisionFailure(ex))
        {
            mutation?.Restore(document);
            return false;
        }
    }

    private static bool HasMatchingThug2Ps2Composition(
        ModelDocument document,
        Thug2Ps2LevelManifest.Resolved composition)
    {
        var owners = document.NativeMetadata
            .OfType<Thug2Ps2LevelCompositionMetadata>()
            .Take(2)
            .ToArray();
        if (owners.Length != 1)
        {
            return false;
        }

        var owner = owners[0];
        return string.Equals(
                   owner.StructureName,
                   composition.ManifestEntry.StructureName,
                   StringComparison.Ordinal)
               && string.Equals(
                   owner.LevelSceneName,
                   Path.GetFileName(composition.LevelScenePath),
                   StringComparison.OrdinalIgnoreCase)
               && string.Equals(
                   owner.SkySceneName,
                   Path.GetFileName(composition.SkyScenePath),
                   StringComparison.OrdinalIgnoreCase)
               && owner.IsNetworkVariant == composition.IsNetworkVariant;
    }

    internal static bool TryReadThug2Ps2Collision(
        AssetSource source,
        string sceneFileName,
        CancellationToken cancellationToken,
        out Thug2Ps2LevelManifest.Resolved? composition,
        out string? companionName,
        out ColScene? collision)
    {
        composition = null;
        companionName = null;
        collision = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!string.Equals(
                    Path.GetFileName(source.EntryName),
                    Path.GetFileName(sceneFileName),
                    StringComparison.OrdinalIgnoreCase)
                || !Thug2Ps2LevelManifest.TryResolve(
                    source,
                    out composition,
                    cancellationToken)
                || composition == null)
            {
                composition = null;
                return false;
            }

            const string sceneSuffix = ".geom.ps2";
            var selectedName = Path.GetFileName(composition.LevelScenePath);
            if (!selectedName.EndsWith(sceneSuffix, StringComparison.OrdinalIgnoreCase))
            {
                composition = null;
                return false;
            }

            var expectedCompanionName = selectedName[..^sceneSuffix.Length] + ".col.ps2";
            if (!TryReadSameOwnerThug2Ps2Asset(
                    composition.LevelSource,
                    expectedCompanionName,
                    cancellationToken,
                    out companionName,
                    out var data)
                || companionName == null
                || data == null)
            {
                composition = null;
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (data.Length < 36
                || BinaryPrimitives.ReadInt32LittleEndian(data) != 10
                || BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(32)) == 0)
            {
                composition = null;
                return false;
            }

            var parsed = ColFile.Parse(data);
            cancellationToken.ThrowIfCancellationRequested();
            if (parsed.Version != 10
                || !HasExactV10CollisionLayout(
                    data,
                    parsed,
                    cancellationToken)
                || !HasRenderableTriangle(parsed, cancellationToken)
                || !TryGetCollisionBounds(
                    parsed,
                    cancellationToken,
                    out _,
                    out _))
            {
                composition = null;
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            collision = parsed;
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (IsOptionalCollisionFailure(ex))
        {
            composition = null;
            companionName = null;
            collision = null;
            return false;
        }
    }

    private static bool TryReadSameOwnerThug2Ps2Asset(
        AssetSource owner,
        string expectedName,
        CancellationToken cancellationToken,
        out string? selectedName,
        out byte[]? data)
    {
        selectedName = null;
        data = null;
        cancellationToken.ThrowIfCancellationRequested();

        if (owner.FileSystemPath is { } scenePath)
        {
            var ownerDirectory = Path.GetDirectoryName(Path.GetFullPath(scenePath));
            var companionPath = ownerDirectory == null
                ? null
                : ThugPs2LevelManifest.SelectUniqueOwnedPath(
                    Directory.EnumerateFiles(ownerDirectory),
                    expectedName,
                    cancellationToken);
            if (companionPath == null
                || !PathsHaveSameDirectory(scenePath, companionPath))
            {
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            data = File.ReadAllBytes(companionPath);
            cancellationToken.ThrowIfCancellationRequested();
            selectedName = Path.GetFileName(companionPath);
            return true;
        }

        if (owner is not ArchiveAssetSource archive)
        {
            return false;
        }

        var selectedDirectory = ArchiveDirectory(archive.Entry);
        ArchiveEntry? match = null;
        foreach (var candidate in archive.Backend.FindAllByName(expectedName))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!ArchiveDirectory(candidate).Equals(
                    selectedDirectory, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (match != null)
            {
                return false;
            }

            match = candidate;
        }

        if (match == null)
        {
            return false;
        }

        cancellationToken.ThrowIfCancellationRequested();
        data = archive.Backend.ReadEntryBytes(match);
        cancellationToken.ThrowIfCancellationRequested();
        selectedName = EntryBasename(match.Name);
        return true;
    }

    private static bool IsProject8PspWorldzoneCandidate(
        AssetSource source,
        string sceneFileName,
        ModelSourceKind sourceKind)
    {
        if (sourceKind != ModelSourceKind.XbxScene
            || source is not FileSystemAssetSource
            || source.FileSystemPath is not { } scenePath
            || !sceneFileName.EndsWith(PspLevelFile.Suffix, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(
                Path.GetFileName(scenePath),
                Path.GetFileName(sceneFileName),
                StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return PspLevelCompositionManifest.IsProject8WorldzoneScenePath(scenePath);
    }

    private static bool TryPopulateProject8Psp(
        ModelDocument document,
        AssetSource source,
        string sceneFileName,
        float positionScale,
        CancellationToken cancellationToken = default)
    {
        DocumentMutationSnapshot? mutation = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (document.SourceKind != ModelSourceKind.XbxScene
                || document.NativeSource is not XbxSceneNativeSource
                || !TryReadProject8PspPackageCollision(
                    source,
                    sceneFileName,
                    cancellationToken,
                    out var composition,
                    out var companionName,
                    out var collision)
                || composition == null
                || companionName == null
                || collision == null
                || !HasMatchingProject8Composition(document, composition))
            {
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            mutation = DocumentMutationSnapshot.Capture(document);
            var before = CountDocumentTriangles(document);
            CollisionGeometryWriter.PopulateCollision(
                document,
                collision,
                true,
                positionScale,
                cancellationToken);
            var added = CountDocumentTriangles(document) - before;
            if (added <= 0)
            {
                mutation.Value.Restore(document);
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            document.NativeMetadata.Add(new CollisionOverlayRenderMetadata(
                companionName,
                collision.Objects.Length,
                added));
            return true;
        }
        catch (OperationCanceledException)
        {
            mutation?.Restore(document);
            throw;
        }
        catch (Exception ex) when (IsOptionalCollisionFailure(ex))
        {
            mutation?.Restore(document);
            return false;
        }
    }

    private static bool HasMatchingProject8Composition(
        ModelDocument document,
        PspLevelCompositionManifest.Resolved composition)
    {
        var owners = document.NativeMetadata
            .OfType<PspLevelCompositionMetadata>()
            .Take(2)
            .ToArray();
        if (owners.Length != 1)
        {
            return false;
        }

        var owner = owners[0];
        return string.Equals(owner.Game, "project_8", StringComparison.Ordinal)
               && string.Equals(
                   owner.StructureName,
                   composition.ManifestEntry.StructureName,
                   StringComparison.Ordinal)
               && string.Equals(
                   owner.LevelSceneName,
                   Path.GetFileName(composition.LevelScenePath),
                   StringComparison.OrdinalIgnoreCase)
               && string.Equals(
                   owner.SkySceneName,
                   composition.SkyScenePath == null
                       ? null
                       : Path.GetFileName(composition.SkyScenePath),
                   StringComparison.OrdinalIgnoreCase)
               && string.Equals(
                   owner.OuterShellSceneName,
                   composition.OuterShellScenePath == null
                       ? null
                       : Path.GetFileName(composition.OuterShellScenePath),
                   StringComparison.OrdinalIgnoreCase)
               && owner.IsNetworkVariant == composition.IsNetworkVariant;
    }

    private static bool TryReadProject8PspPackageCollision(
        AssetSource source,
        string sceneFileName,
        CancellationToken cancellationToken,
        out PspLevelCompositionManifest.Resolved? composition,
        out string? companionName,
        out ColScene? collision)
    {
        composition = null;
        companionName = null;
        collision = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsProject8PspWorldzoneCandidate(
                    source, sceneFileName, ModelSourceKind.XbxScene)
                || source.FileSystemPath is not { } scenePath
                || !PspLevelCompositionManifest.TryResolve(
                    scenePath, out composition, cancellationToken)
                || composition == null
                || composition.Game != PspLevelCompositionManifest.Game.Project8)
            {
                composition = null;
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var sceneBytes = source.ReadBytes();
            cancellationToken.ThrowIfCancellationRequested();
            if (!PspLevelFile.TryParse(sceneBytes, out var level, out _)
                || level == null)
            {
                composition = null;
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var sceneStem = Path.GetFileName(scenePath)[..^PspLevelFile.Suffix.Length];
            var packageName = sceneStem + ".pak.psp";
            var sceneDirectory = Path.GetDirectoryName(Path.GetFullPath(scenePath));
            var packagePath = sceneDirectory == null || !Directory.Exists(sceneDirectory)
                ? null
                : SelectUniqueProject8PspPackagePath(
                    Directory.EnumerateFiles(sceneDirectory),
                    packageName,
                    cancellationToken);
            if (packagePath == null
                || !string.Equals(
                    Path.GetFileName(packagePath), packageName, StringComparison.OrdinalIgnoreCase)
                || !PathsHaveSameDirectory(scenePath, packagePath))
            {
                composition = null;
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var packageData = File.ReadAllBytes(packagePath);
            cancellationToken.ThrowIfCancellationRequested();
            if (!TrySelectProject8PspPackageCollision(
                    packageData,
                    packageName,
                    level.Scene,
                    cancellationToken,
                    out companionName,
                    out collision))
            {
                composition = null;
                companionName = null;
                collision = null;
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (IsOptionalCollisionFailure(ex))
        {
            composition = null;
            companionName = null;
            collision = null;
            return false;
        }
    }

    /// <summary>
    ///     Selects one case-insensitive package basename from the selected
    ///     scene's already bounded directory. Keeping the inventory injectable
    ///     makes case-variant ambiguity testable on Windows too.
    /// </summary>
    internal static string? SelectUniqueProject8PspPackagePath(
        IEnumerable<string> candidates,
        string packageName,
        CancellationToken cancellationToken = default)
    {
        if (!string.Equals(packageName, Path.GetFileName(packageName), StringComparison.Ordinal)
            || !packageName.EndsWith(".pak.psp", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string? match = null;
        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!string.Equals(
                    Path.GetFileName(candidate), packageName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (match != null)
            {
                return null;
            }

            match = candidate;
        }

        return match;
    }

    /// <summary>
    ///     Selects Project 8 PSP collision only from raw <c>.col</c>-typed PAK
    ///     entries. Exactly one entry must contain renderable v10 geometry; all
    ///     other typed entries must be structurally valid, authored-empty v10
    ///     files. Names, offsets and entry sizes never participate in ownership.
    /// </summary>
    internal static bool TrySelectProject8PspPackageCollision(
        byte[] packageData,
        string packageName,
        XbxScene.XbxScene levelScene,
        CancellationToken cancellationToken,
        out string? companionName,
        out ColScene? collision) =>
        TrySelectProject8PspPackageCollision(packageData, packageName, levelScene, cancellationToken,
            out companionName, out collision, out _);

    internal static bool TrySelectProject8PspPackageCollision(byte[] packageData, string packageName,
        XbxScene.XbxScene levelScene, CancellationToken cancellationToken, out string? companionName,
        out ColScene? collision, out Slfx77.Multitool.Core.Presentation.Bounds3? bounds)
    {
        bounds = null;
        companionName = null;
        collision = null;
        ArgumentNullException.ThrowIfNull(packageData);
        ArgumentNullException.ThrowIfNull(levelScene);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!string.Equals(packageName, Path.GetFileName(packageName), StringComparison.Ordinal)
                || !packageName.EndsWith(".pak.psp", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var typedEntries = PakArchive.GetTypedEntries(
                packageData, false, packageName);
            cancellationToken.ThrowIfCancellationRequested();
            using var fileSystem = ArchiveFileSystem.TryOpen(
                packageData, packageName, packageName);
            if (fileSystem?.Type != ArchiveAssetType.Pak)
            {
                return false;
            }

            var candidates = typedEntries
                .Where(static candidate => candidate.TypeHash == PakCollisionTypeHash)
                .ToArray();
            if (candidates.Length == 0)
            {
                return false;
            }

            (ArchiveEntry Entry, ColScene Scene)? selected = null;
            foreach (var entry in candidates.Select(static candidate => candidate.Entry))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var data = fileSystem.ReadEntry(entry);
                cancellationToken.ThrowIfCancellationRequested();
                if (data.Length < sizeof(int)
                    || BinaryPrimitives.ReadInt32LittleEndian(data) != 10)
                {
                    return false;
                }

                var parsed = ColFile.Parse(data);
                cancellationToken.ThrowIfCancellationRequested();
                if (parsed.Version != 10
                    || !HasExactLittleEndianCollisionLayout(
                        data,
                        parsed,
                        10,
                        true,
                        cancellationToken))
                {
                    return false;
                }

                if (HasRenderableTriangle(parsed, cancellationToken))
                {
                    if (selected != null)
                    {
                        return false;
                    }

                    selected = (entry, parsed);
                }
                else if (parsed.TotalVertices != 0 || parsed.TotalTriangles != 0)
                {
                    // Non-empty but unusable collision is evidence of a damaged
                    // or semantically different package, never an empty sibling.
                    return false;
                }
            }

            if (selected is not { } match
                || !TryGetSceneBounds(levelScene, cancellationToken, out var renderMin, out var renderMax)
                || !TryGetCollisionBounds(match.Scene, cancellationToken, out var collisionMin, out var collisionMax)
                || !BoundsOverlap(renderMin, renderMax, collisionMin, collisionMax))
            {
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            companionName = $"{packageName}::{match.Entry.Name}";
            collision = match.Scene;
            bounds = new(collisionMin, collisionMax);
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (IsOptionalCollisionFailure(ex))
        {
            companionName = null;
            collision = null;
            return false;
        }
    }

    /// <summary>
    ///     THUG PS2's selected collision PRE must expose a complete v9 storage
    ///     partition, not merely object offsets which happen to remain inside
    ///     the file. The final corpus stores float vertices before fixed
    ///     vertices, one intensity per vertex, and mixed-size faces in authored
    ///     object order. The shared layout validator applies those additional
    ///     invariants to the proven v9 and v10 dialects; other versions retain
    ///     their own contracts.
    /// </summary>
    internal static bool HasExactThugPs2V9CollisionLayout(
        ReadOnlySpan<byte> data,
        ColScene scene,
        CancellationToken cancellationToken = default)
    {
        return HasExactLittleEndianCollisionLayout(
            data,
            scene,
            9,
            false,
            cancellationToken);
    }

    internal static bool HasExactV10CollisionLayout(
        ReadOnlySpan<byte> data,
        ColScene scene,
        CancellationToken cancellationToken = default)
    {
        return HasExactLittleEndianCollisionLayout(
            data,
            scene,
            10,
            false,
            cancellationToken);
    }

    private static bool HasExactLittleEndianCollisionLayout(
        ReadOnlySpan<byte> data,
        ColScene scene,
        int expectedVersion,
        bool allowSupersectorBlock,
        CancellationToken cancellationToken)
    {
        const int headerSize = 32;
        const int objectSize = 64;
        const int floatVertexSize = 12;
        const int fixedVertexSize = 6;
        const int largeFaceSize = 10;
        const int smallFaceSize = 8;
        if (data.Length < headerSize
            || BinaryPrimitives.ReadInt32LittleEndian(data) != expectedVersion)
        {
            return false;
        }

        var declaredObjects = BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
        var declaredVertices = BinaryPrimitives.ReadInt32LittleEndian(data[8..]);
        var declaredLargeFaces = BinaryPrimitives.ReadInt32LittleEndian(data[12..]);
        var declaredSmallFaces = BinaryPrimitives.ReadInt32LittleEndian(data[16..]);
        var declaredLargeVertices = BinaryPrimitives.ReadInt32LittleEndian(data[20..]);
        var declaredSmallVertices = BinaryPrimitives.ReadInt32LittleEndian(data[24..]);
        if (declaredObjects < 0
            || declaredVertices < 0
            || declaredLargeFaces < 0
            || declaredSmallFaces < 0
            || declaredLargeVertices < 0
            || declaredSmallVertices < 0
            || declaredObjects != scene.Objects.Length
            || declaredVertices != scene.TotalVertices
            || (long)declaredLargeVertices + declaredSmallVertices != declaredVertices
            || (long)declaredLargeFaces + declaredSmallFaces != scene.TotalTriangles)
        {
            return false;
        }

        var objectBase = headerSize;
        if (data.Length >= headerSize + sizeof(uint)
            && BinaryPrimitives.ReadUInt32LittleEndian(data[headerSize..]) == 0)
        {
            if (!allowSupersectorBlock)
            {
                return false;
            }

            objectBase += 48;
        }

        var requireExactPoolPartition = expectedVersion is 9 or 10;
        var vertexRanges = requireExactPoolPartition
            ? new List<(long Start, long End)>(scene.Objects.Length)
            : null;
        var intensityRanges = requireExactPoolPartition
            ? new List<(long Start, long End)>(scene.Objects.Length)
            : null;
        var faceRanges = requireExactPoolPartition
            ? new List<(long Start, long End)>(scene.Objects.Length)
            : null;
        var largeVertexBytes = (long)declaredLargeVertices * floatVertexSize;
        var vertexBytes = largeVertexBytes
                          + (long)declaredSmallVertices * fixedVertexSize;
        var faceBytes = (long)declaredLargeFaces * largeFaceSize
                        + (long)declaredSmallFaces * smallFaceSize;
        if (requireExactPoolPartition)
        {
            var objectHeaderEnd = objectBase + (long)declaredObjects * objectSize;
            var vertexBase = Align16(objectHeaderEnd);
            var intensityBase = vertexBase + vertexBytes;
            var faceBase = Align4(intensityBase + declaredVertices);
            if (objectHeaderEnd > data.Length
                || vertexBase > data.Length
                || intensityBase > data.Length
                || faceBase > data.Length
                || faceBytes > data.Length - faceBase)
            {
                return false;
            }
        }

        long actualVertices = 0;
        long actualLargeVertices = 0;
        long actualSmallVertices = 0;
        long actualLargeFaces = 0;
        long actualSmallFaces = 0;
        for (var index = 0; index < scene.Objects.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var objectOffset = checked(objectBase + index * objectSize);
            if (objectOffset < 0 || objectOffset > data.Length - objectSize)
            {
                return false;
            }

            var vertexCount = BinaryPrimitives.ReadUInt16LittleEndian(data[(objectOffset + 6)..]);
            var faceCount = BinaryPrimitives.ReadUInt16LittleEndian(data[(objectOffset + 8)..]);
            var smallFaces = data[objectOffset + 10];
            var smallVertices = data[objectOffset + 11];
            if (smallFaces > 1 || smallVertices > 1
                               || vertexCount != scene.Objects[index].Vertices.Length
                               || faceCount != scene.Objects[index].Faces.Length)
            {
                return false;
            }

            if (requireExactPoolPartition)
            {
                var firstFaceOffset = BinaryPrimitives.ReadInt32LittleEndian(
                    data[(objectOffset + 12)..]);
                var firstVertexOffset = BinaryPrimitives.ReadInt32LittleEndian(
                    data[(objectOffset + 48)..]);
                var intensityOffset = BinaryPrimitives.ReadInt32LittleEndian(
                    data[(objectOffset + 56)..]);

                if (vertexCount != 0)
                {
                    var vertexStride = smallVertices == 0
                        ? floatVertexSize
                        : fixedVertexSize;
                    var vertexEnd = firstVertexOffset
                                    + (long)vertexCount * vertexStride;
                    if (firstVertexOffset < 0
                        || firstVertexOffset % vertexStride != 0
                        || vertexEnd > vertexBytes
                        || (smallVertices == 0 && vertexEnd > largeVertexBytes)
                        || (smallVertices != 0 && firstVertexOffset < largeVertexBytes))
                    {
                        return false;
                    }

                    var intensityEnd = (long)intensityOffset + vertexCount;
                    if (intensityOffset < 0 || intensityEnd > declaredVertices)
                    {
                        return false;
                    }

                    vertexRanges!.Add((firstVertexOffset, vertexEnd));
                    intensityRanges!.Add((intensityOffset, intensityEnd));
                }

                if (faceCount != 0)
                {
                    var faceStride = smallFaces == 0 ? largeFaceSize : smallFaceSize;
                    var faceEnd = firstFaceOffset + (long)faceCount * faceStride;
                    if (firstFaceOffset < 0
                        || (firstFaceOffset & 1) != 0
                        || faceEnd > faceBytes)
                    {
                        return false;
                    }

                    faceRanges!.Add((firstFaceOffset, faceEnd));
                }
            }

            var finiteMin = new Vector3(float.PositiveInfinity);
            var finiteMax = new Vector3(float.NegativeInfinity);
            if (!IncludeFinite(scene.Objects[index].BBoxMin, ref finiteMin, ref finiteMax)
                || !IncludeFinite(scene.Objects[index].BBoxMax, ref finiteMin, ref finiteMax))
            {
                return false;
            }

            foreach (var vertex in scene.Objects[index].Vertices)
            {
                if (!IncludeFinite(vertex, ref finiteMin, ref finiteMax))
                {
                    return false;
                }
            }

            actualVertices += vertexCount;
            if (smallVertices == 0)
            {
                actualLargeVertices += vertexCount;
            }
            else
            {
                actualSmallVertices += vertexCount;
            }

            if (smallFaces == 0)
            {
                actualLargeFaces += faceCount;
            }
            else
            {
                actualSmallFaces += faceCount;
            }

            var faceOrdinal = 0;
            foreach (var face in scene.Objects[index].Faces)
            {
                if ((faceOrdinal++ & 0xFFF) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if ((uint)face.V0 >= vertexCount
                    || (uint)face.V1 >= vertexCount
                    || (uint)face.V2 >= vertexCount)
                {
                    return false;
                }
            }
        }

        return actualVertices == declaredVertices
               && actualLargeVertices == declaredLargeVertices
               && actualSmallVertices == declaredSmallVertices
               && actualLargeFaces == declaredLargeFaces
               && actualSmallFaces == declaredSmallFaces
               && (!requireExactPoolPartition
                   || (FormsExactPartition(vertexRanges!, vertexBytes)
                       && FormsExactPartition(intensityRanges!, declaredVertices)
                       && FormsExactPartition(faceRanges!, faceBytes)));
    }

    private static bool FormsExactPartition(
        List<(long Start, long End)> ranges,
        long expectedLength)
    {
        ranges.Sort(static (left, right) => left.Start.CompareTo(right.Start));
        long cursor = 0;
        foreach (var range in ranges)
        {
            if (range.Start != cursor || range.End < range.Start)
            {
                return false;
            }

            cursor = range.End;
        }

        return cursor == expectedLength;
    }

    private static long Align16(long value)
    {
        return (value + 15) & ~15L;
    }

    private static long Align4(long value)
    {
        return (value + 3) & ~3L;
    }

    private static bool TryGetSceneBounds(
        XbxScene.XbxScene scene,
        CancellationToken cancellationToken,
        out Vector3 min,
        out Vector3 max)
    {
        min = new Vector3(float.PositiveInfinity);
        max = new Vector3(float.NegativeInfinity);
        var count = 0;
        foreach (var sector in scene.Sectors)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var mesh in sector.Meshes)
            {
                foreach (var vertex in mesh.Vertices)
                {
                    if ((count++ & 0xFFF) == 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }

                    if (!IncludeFinite(vertex.Position, ref min, ref max))
                    {
                        return false;
                    }
                }
            }
        }

        return count > 0;
    }

    private static bool TryGetCollisionBounds(
        ColScene scene,
        CancellationToken cancellationToken,
        out Vector3 min,
        out Vector3 max)
    {
        min = new Vector3(float.PositiveInfinity);
        max = new Vector3(float.NegativeInfinity);
        var count = 0;
        foreach (var obj in scene.Objects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var vertex in obj.Vertices)
            {
                if ((count++ & 0xFFF) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (!IncludeFinite(vertex, ref min, ref max))
                {
                    return false;
                }
            }
        }

        return count > 0;
    }

    private static bool IncludeFinite(Vector3 value, ref Vector3 min, ref Vector3 max)
    {
        if (!float.IsFinite(value.X)
            || !float.IsFinite(value.Y)
            || !float.IsFinite(value.Z))
        {
            return false;
        }

        min = Vector3.Min(min, value);
        max = Vector3.Max(max, value);
        return true;
    }

    private static bool BoundsOverlap(
        Vector3 leftMin,
        Vector3 leftMax,
        Vector3 rightMin,
        Vector3 rightMax)
    {
        return leftMin.X <= rightMax.X && leftMax.X >= rightMin.X
                                       && leftMin.Y <= rightMax.Y && leftMax.Y >= rightMin.Y
                                       && leftMin.Z <= rightMax.Z && leftMax.Z >= rightMin.Z;
    }

    private static bool PathsHaveSameDirectory(string left, string right)
    {
        var leftDirectory = Path.GetDirectoryName(Path.GetFullPath(left));
        var rightDirectory = Path.GetDirectoryName(Path.GetFullPath(right));
        return leftDirectory != null
               && rightDirectory != null
               && string.Equals(leftDirectory, rightDirectory, PathComparison);
    }

    private static bool HasSupportedInlinePsx(
        AssetSource source,
        string sceneFileName)
    {
        try
        {
            // In addition to ordinary exact level ownership, Apocalypse's
            // v2.0 TRGs explicitly SpoolEnv-register each split geometry region.
            // That collision-only role does not attach the shared object bank.
            if (!MeshCompanionResolver.TryResolvePsxInlineCollisionLevel(
                    source, sceneFileName, out _))
            {
                return false;
            }

            var level = PsxMeshFile.Parse(source.ReadBytes());
            return level != null && PsxInlineCollisionGeometryWriter.CanPopulate(level);
        }
        catch (Exception ex) when (IsOptionalCollisionFailure(ex))
        {
            return false;
        }
    }

    private static bool HasSupportedInlineRwBsp(AssetSource source)
    {
        try
        {
            var data = source.ReadBytes();
            return RwBspFile.IsBspFile(data)
                   && RwBspCollisionGeometryWriter.CanPopulate(RwBspFile.Parse(data));
        }
        catch (Exception ex) when (IsOptionalCollisionFailure(ex))
        {
            return false;
        }
    }

    private static bool HasSupportedInlineN64(AssetSource source)
    {
        try
        {
            var shellData = source.ReadBytes();
            var shell = PsxN64ShellFile.Parse(shellData);
            var renderBankId = N64ModelCompanions.TryReadRenderBankId(source);
            var renderBank = N64ModelCompanions.TryReadRenderBank(source);
            var radius = N64ModelCompanions.TryReadMaxBoundsRadius(source);
            if (shell == null
                || renderBankId == null
                || renderBank == null
                || radius == null
                || !N64BundleClassifier.IsWorldScale(radius.Value))
            {
                return false;
            }

            var native = new N64ModelNativeSource(
                shellData,
                shell,
                renderBank,
                renderBankId,
                static _ => null);
            return N64CollisionTriggerGeometryWriter.TryCreateStaticContext(
                       native, out var context)
                   && context != null
                   && N64CollisionTriggerGeometryWriter.CanPopulate(shell, context);
        }
        catch (Exception ex) when (IsOptionalCollisionFailure(ex))
        {
            return false;
        }
    }

    private static bool HasSupportedNdsLevelCompanion(
        AssetSource source,
        CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (source is not ArchiveAssetSource archive
                || !NdsModelCompanions.TryReadSetIds(source, out var idA, out _))
            {
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var naming = NdsModelNaming.For(archive.Backend.FileSystem);
            cancellationToken.ThrowIfCancellationRequested();
            return HasSupportedNdsLevelCompanion(
                archive.Backend.FileSystem,
                archive.Entry,
                idA,
                naming,
                cancellationToken);
        }
        catch (Exception ex) when (IsOptionalCollisionFailure(ex))
        {
            return false;
        }
    }

    /// <summary>
    ///     Direct container form shared with <c>nds-mesh --levels</c> and unit
    ///     tests. A bare GOB supplies no recovered runtime names, so callers must
    ///     pass the cart-derived naming catalog and an exact member of the level
    ///     set; no filename supplied by a synthetic UI row participates.
    /// </summary>
    internal static bool HasSupportedNdsLevelCompanion(
        IArchiveFileSystem container,
        ArchiveEntry selectedEntry,
        uint idA,
        NdsModelNames naming,
        CancellationToken cancellationToken = default)
        => ReadNdsLevelCollision(container, selectedEntry, idA, naming, cancellationToken) is not null;

    internal static NdsCollisionFile? ReadNdsLevelCollision(
        IArchiveFileSystem container, ArchiveEntry selectedEntry, uint idA, NdsModelNames naming,
        CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return TryReadNdsLevelCollision(
                container,
                selectedEntry,
                idA,
                naming,
                cancellationToken,
                out _,
                out var collision) ? collision : null;
        }
        catch (Exception ex) when (IsOptionalCollisionFailure(ex))
        {
            return null;
        }
    }

    private static bool TryPopulateNdsLevel(
        ModelDocument document,
        AssetSource source,
        CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (source is not ArchiveAssetSource archive
                || !NdsModelCompanions.TryReadSetIds(source, out var idA, out _))
            {
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var naming = NdsModelNaming.For(archive.Backend.FileSystem);
            cancellationToken.ThrowIfCancellationRequested();
            return TryPopulateNdsLevel(
                document,
                archive.Backend.FileSystem,
                archive.Entry,
                idA,
                naming,
                cancellationToken);
        }
        catch (Exception ex) when (IsOptionalCollisionFailure(ex))
        {
            return false;
        }
    }

    /// <summary>
    ///     Adds a DS level's exact authored LWC companion. The whole lookup and
    ///     parse finish before mutation; a writer failure rolls every material,
    ///     mesh, node, scene root and metadata item back to its original count.
    /// </summary>
    internal static bool TryPopulateNdsLevel(
        ModelDocument document,
        IArchiveFileSystem container,
        ArchiveEntry selectedEntry,
        uint idA,
        NdsModelNames naming,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var owners = document.NativeMetadata
            .OfType<NdsLevelCompositionMetadata>()
            .Take(2)
            .ToArray();
        if (document.SourceKind != ModelSourceKind.NdsLevel
            || owners.Length != 1
            || owners[0].SetId != idA
            || document.NativeMetadata.OfType<CollisionOverlayRenderMetadata>().Any())
        {
            return false;
        }

        DocumentMutationSnapshot? mutation = null;
        try
        {
            if (!TryReadNdsLevelCollision(
                    container,
                    selectedEntry,
                    idA,
                    naming,
                    cancellationToken,
                    out var companionName,
                    out var collision)
                || collision == null
                || companionName == null)
            {
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            mutation = DocumentMutationSnapshot.Capture(document);
            var added = NdsCollisionWriter.PopulateOverlay(
                document,
                collision,
                cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (added <= 0)
            {
                mutation.Value.Restore(document);
                return false;
            }

            document.NativeMetadata.Add(new CollisionOverlayRenderMetadata(
                companionName,
                1,
                added));
            document.NativeMetadata.Add(new NdsCollisionOverlayRenderMetadata(
                collision.Version,
                collision.Vertices.Count,
                collision.Faces.Count,
                collision.Edges.Count));
            cancellationToken.ThrowIfCancellationRequested();
            return true;
        }
        catch (OperationCanceledException)
        {
            mutation?.Restore(document);
            throw;
        }
        catch (Exception ex) when (IsOptionalCollisionFailure(ex))
        {
            mutation?.Restore(document);
            return false;
        }
    }

    /// <summary>
    ///     Resolves only the loader-authored DS ownership chain:
    ///     selected geometry CRC -&gt; exact model-set id -&gt; cart-recovered,
    ///     case-sensitive <c>*_Visual</c> name -&gt; exact same-directory
    ///     <c>*_Collision.lwc</c> CRC. Every equality is independently checked,
    ///     and duplicate case variants are ambiguous rather than first-wins.
    /// </summary>
    private static bool TryReadNdsLevelCollision(
        IArchiveFileSystem container,
        ArchiveEntry selectedEntry,
        uint idA,
        NdsModelNames naming,
        CancellationToken cancellationToken,
        out string? companionName,
        out NdsCollisionFile? collision)
    {
        companionName = null;
        collision = null;
        cancellationToken.ThrowIfCancellationRequested();
        if (container.Type != ArchiveAssetType.Gob
            || !container.Entries.Contains(selectedEntry))
        {
            return false;
        }

        var recoveredGeometryName = GobNames.TryResolve(selectedEntry.Crc);
        if (recoveredGeometryName == null
            || selectedEntry.Crc != GobNames.Hash(recoveredGeometryName)
            || !string.Equals(
                GobNames.ToRelativePath(recoveredGeometryName),
                NormalizeArchivePath(selectedEntry.FullName),
                StringComparison.Ordinal)
            || !NdsModelSet.TryParseGeometryName(
                recoveredGeometryName, out var recoveredIdA, out _)
            || recoveredIdA != idA)
        {
            return false;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (!naming.Sets.TryGetValue(idA, out var levelName)
            || NdsSetNames.Hash(levelName) != idA)
        {
            return false;
        }

        var levelNameMatches = 0;
        foreach (var pair in naming.Sets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.Equals(pair.Value, levelName, StringComparison.Ordinal))
            {
                levelNameMatches++;
            }
        }

        if (levelNameMatches != 1)
        {
            return false;
        }

        var collisionName = NdsSetNames.CollisionNameFor(levelName);
        if (collisionName == null)
        {
            return false;
        }

        var selectedDirectory = ArchiveDirectory(selectedEntry);
        var matches = new List<ArchiveEntry>();
        foreach (var entry in container.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.Equals(
                    EntryBasename(entry.Name),
                    collisionName,
                    StringComparison.OrdinalIgnoreCase)
                && string.Equals(
                    ArchiveDirectory(entry),
                    selectedDirectory,
                    StringComparison.OrdinalIgnoreCase))
            {
                matches.Add(entry);
            }
        }

        if (matches.Count != 1)
        {
            return false;
        }

        var collisionEntry = matches[0];
        var relativePath = string.IsNullOrEmpty(selectedDirectory)
            ? collisionName
            : $"{selectedDirectory}/{collisionName}";
        var loaderName = ".\\" + relativePath.Replace('/', '\\');
        var recoveredCollisionName = GobNames.TryResolve(collisionEntry.Crc);
        if (!string.Equals(EntryBasename(collisionEntry.Name), collisionName, StringComparison.Ordinal)
            || !string.Equals(
                NormalizeArchivePath(collisionEntry.FullName),
                relativePath,
                StringComparison.Ordinal)
            || !string.Equals(recoveredCollisionName, loaderName, StringComparison.Ordinal)
            || collisionEntry.Crc != GobNames.Hash(loaderName))
        {
            return false;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var data = container.ReadEntry(collisionEntry);
        cancellationToken.ThrowIfCancellationRequested();
        if (!NdsCollisionFile.TryParse(data, out collision)
            || !NdsCollisionWriter.CanPopulateOverlay(collision, cancellationToken))
        {
            collision = null;
            return false;
        }

        cancellationToken.ThrowIfCancellationRequested();
        companionName = collisionName;
        return true;
    }

    private static string EntryBasename(string value)
    {
        var separator = value.LastIndexOfAny(['/', '\\']);
        return separator >= 0 ? value[(separator + 1)..] : value;
    }

    private static string NormalizeArchivePath(string value)
    {
        return value.Replace('\\', '/').Trim('/');
    }

    private static bool TryPopulateInlinePsx(
        ModelDocument document,
        AssetSource source,
        string sceneFileName)
    {
        DocumentMutationSnapshot? mutation = null;
        try
        {
            if (!MeshCompanionResolver.TryResolvePsxInlineCollisionLevel(
                    source, sceneFileName, out _)
                || document.NativeSource is not PsxNativeSource native)
            {
                return false;
            }

            mutation = DocumentMutationSnapshot.Capture(document);
            var added = PsxInlineCollisionGeometryWriter.PopulateOverlay(
                document, native.File);
            if (added <= 0)
            {
                mutation.Value.Restore(document);
                return false;
            }

            document.NativeMetadata.Add(new CollisionOverlayRenderMetadata(
                Path.GetFileName(sceneFileName),
                native.File.Objects.Count,
                added));
            return true;
        }
        catch (Exception ex) when (IsOptionalCollisionFailure(ex))
        {
            mutation?.Restore(document);
            return false;
        }
    }

    private static bool TryPopulateInlineRwBsp(
        ModelDocument document,
        string sceneFileName)
    {
        if (document.NativeSource is not RenderWareBspNativeSource native)
        {
            return false;
        }

        DocumentMutationSnapshot? mutation = null;
        try
        {
            mutation = DocumentMutationSnapshot.Capture(document);
            var added = RwBspCollisionGeometryWriter.PopulateOverlay(
                document, native.World, native.AbsentSectors);
            if (added <= 0)
            {
                mutation.Value.Restore(document);
                return false;
            }

            document.NativeMetadata.Add(new CollisionOverlayRenderMetadata(
                Path.GetFileName(sceneFileName),
                native.World.Sections.Length,
                added));
            return true;
        }
        catch (Exception ex) when (IsOptionalCollisionFailure(ex))
        {
            mutation?.Restore(document);
            return false;
        }
    }

    private static bool TryPopulateInlineN64(
        ModelDocument document,
        AssetSource source,
        string sceneFileName)
    {
        if (document.NativeSource is not N64ModelNativeSource
            {
                ActiveGeometry: { } context,
                RenderBank: { } renderBank,
                RenderBankId: { } renderBankId
            } native)
        {
            return false;
        }

        DocumentMutationSnapshot? mutation = null;
        try
        {
            // The top-level parser supplies the same source in ordinary use,
            // but keep the resolver source-safe on direct/internal calls too:
            // shell, exact bank id, exact bank bytes, and measured world role
            // must all belong to this document's native source.
            var radius = N64ModelCompanions.TryReadMaxBoundsRadius(source);
            var selectedId = N64ModelCompanions.TryReadRenderBankId(source);
            var selectedBank = N64ModelCompanions.TryReadRenderBank(source);
            if (radius == null
                || !N64BundleClassifier.IsWorldScale(radius.Value)
                || selectedId != renderBankId
                || selectedBank == null
                || !selectedBank.AsSpan().SequenceEqual(renderBank)
                || !source.ReadBytes().AsSpan().SequenceEqual(native.ShellData)
                || !N64CollisionTriggerGeometryWriter.CanPopulate(native.Shell, context))
            {
                return false;
            }

            mutation = DocumentMutationSnapshot.Capture(document);
            var added = N64CollisionTriggerGeometryWriter.PopulateOverlay(
                document, native.Shell, context);
            if (added <= 0)
            {
                mutation.Value.Restore(document);
                return false;
            }

            document.NativeMetadata.Add(new CollisionOverlayRenderMetadata(
                Path.GetFileName(sceneFileName),
                native.Shell.Objects.Count,
                added));
            return true;
        }
        catch (Exception ex) when (IsOptionalCollisionFailure(ex))
        {
            mutation?.Restore(document);
            return false;
        }
    }

    internal static bool IsOptionalCollisionFailure(Exception exception)
    {
        return exception is InvalidDataException
            or IOException
            or UnauthorizedAccessException
            or OverflowException
            or ArgumentException
            or IndexOutOfRangeException
            or KeyNotFoundException
            or NotSupportedException;
    }

    private static bool TryPopulateNgc(
        ModelDocument document,
        AssetSource source,
        string sceneFileName,
        float positionScale)
    {
        if (document.NativeSource is not XbxSceneNativeSource native
            || native.Scene.NgcPositionPools == null)
        {
            return false;
        }

        DocumentMutationSnapshot? mutation = null;
        try
        {
            if (!NgcCollisionBindingResolver.TryResolveForScene(
                    source,
                    sceneFileName,
                    native.Scene,
                    out var collision,
                    out var binding,
                    out var companionName)
                || collision == null || binding == null || companionName == null)
            {
                return false;
            }

            mutation = DocumentMutationSnapshot.Capture(document);
            var added = NgcCollisionGeometryWriter.Populate(
                document,
                collision,
                binding,
                true,
                positionScale);
            if (added <= 0)
            {
                mutation.Value.Restore(document);
                return false;
            }

            document.NativeMetadata.Add(new CollisionOverlayRenderMetadata(
                companionName,
                collision.Objects.Length,
                added));
            document.NativeMetadata.Add(new NgcCollisionRenderMetadata(
                companionName,
                binding.PoolKind.ToString(),
                collision.Objects.Length,
                added));
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException
                                       or IOException
                                       or UnauthorizedAccessException
                                       or OverflowException
                                       or ArgumentException
                                       or IndexOutOfRangeException
                                       or NotSupportedException)
        {
            mutation?.Restore(document);
            return false;
        }
    }

    private static bool TryPopulateThps2XDdm(
        ModelDocument document,
        AssetSource source,
        string companionName)
    {
        // A DDM parsed without its exact PSX layout has a different placement
        // contract, so composing collision into that fallback would be wrong.
        if (document.SourceKind != ModelSourceKind.DdmPlacedLevel)
        {
            return false;
        }

        DocumentMutationSnapshot? mutation = null;
        try
        {
            var data = source.TryReadCompanion(companionName);
            if (data is not { Length: >= sizeof(uint) }
                || BinaryPrimitives.ReadUInt32LittleEndian(data) != 0x00020006)
            {
                return false;
            }

            var collision = PsxMeshFile.Parse(data, false);
            if (collision is not { Version: 0x06, IsSuperModel: false })
            {
                return false;
            }

            mutation = DocumentMutationSnapshot.Capture(document);
            var added = Thps2XPsxCollisionGeometryWriter.PopulateOverlay(
                document, collision);
            if (added <= 0)
            {
                mutation.Value.Restore(document);
                return false;
            }

            document.NativeMetadata.Add(new CollisionOverlayRenderMetadata(
                companionName,
                collision.Objects.Count,
                added));
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException
                                       or IOException
                                       or UnauthorizedAccessException
                                       or OverflowException
                                       or ArgumentException
                                       or IndexOutOfRangeException
                                       or KeyNotFoundException
                                       or NotSupportedException)
        {
            mutation?.Restore(document);
            return false;
        }
    }

    internal static IReadOnlyList<string> CandidateNamesFor(
        string sceneFileName,
        ModelSourceKind sourceKind)
    {
        var name = Path.GetFileName(sceneFileName);
        var suffixes = GetCollisionSuffixes(name, sourceKind, out var sceneSuffix);
        if (suffixes.Length == 0 || name.Length <= sceneSuffix.Length)
        {
            return [];
        }

        var stem = name[..^sceneSuffix.Length];
        return suffixes.Select(suffix => stem + suffix).ToArray();
    }

    private static string? FindUniqueCandidateName(
        AssetSource source,
        string sceneFileName,
        ModelSourceKind sourceKind)
    {
        if (sourceKind == ModelSourceKind.Ddm
            && !HasThps2XAuthoredLevelMarkers(source, sceneFileName))
        {
            return null;
        }

        string? match = null;
        foreach (var candidate in CandidateNamesFor(sceneFileName, sourceKind))
        {
            bool exists;
            try
            {
                exists = CompanionExistsInSameOwner(source, candidate);
            }
            catch (Exception ex) when (ex is IOException
                                           or UnauthorizedAccessException
                                           or ArgumentException
                                           or NotSupportedException)
            {
                return null;
            }

            if (!exists)
            {
                continue;
            }

            if (match != null)
            {
                return null;
            }

            match = candidate;
        }

        return match;
    }

    private static bool HasThps2XAuthoredLevelMarkers(
        AssetSource source,
        string sceneFileName)
    {
        var name = Path.GetFileName(sceneFileName);
        const string suffix = ".ddm";
        if (!name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
            || name.Length <= suffix.Length)
        {
            return false;
        }

        var stem = name[..^suffix.Length];
        try
        {
            // These are the two independent authored-family markers already
            // used by DDM level/sky composition. Requiring both keeps generic
            // DDM props, characters, front-end meshes, and *_o banks out.
            return CompanionExistsInSameOwner(source, stem + "_o.ddm")
                   && CompanionExistsInSameOwner(source, stem + "_t.trg");
        }
        catch (Exception ex) when (ex is IOException
                                       or UnauthorizedAccessException
                                       or ArgumentException
                                       or NotSupportedException)
        {
            return false;
        }
    }

    private static bool CompanionExistsInSameOwner(AssetSource source, string candidateName)
    {
        if (source is not ArchiveAssetSource archive)
        {
            return source.CompanionExists(candidateName);
        }

        var selectedDirectory = ArchiveDirectory(archive.Entry);
        var matches = archive.Backend.FindAllByName(candidateName);
        var count = 0;
        foreach (var candidate in matches)
        {
            if (!string.Equals(
                    ArchiveDirectory(candidate),
                    selectedDirectory,
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (++count > 1)
            {
                return false;
            }
        }

        return count == 1;
    }

    private static string ArchiveDirectory(ArchiveEntry entry)
    {
        if (!string.IsNullOrEmpty(entry.Directory))
        {
            return entry.Directory.Replace('\\', '/').Trim('/');
        }

        var normalized = entry.Name.Replace('\\', '/');
        var separator = normalized.LastIndexOf('/');
        return separator < 0 ? string.Empty : normalized[..separator].Trim('/');
    }

    private static string[] GetCollisionSuffixes(
        string sceneFileName,
        ModelSourceKind sourceKind,
        out string sceneSuffix)
    {
        if (sourceKind == ModelSourceKind.Ps2Geom &&
            sceneFileName.EndsWith(".geom.ps2", StringComparison.OrdinalIgnoreCase))
        {
            sceneSuffix = ".geom.ps2";
            return [".col.ps2", ".col"];
        }

        if (sourceKind == ModelSourceKind.Ddm
            && sceneFileName.EndsWith(".ddm", StringComparison.OrdinalIgnoreCase))
        {
            sceneSuffix = ".ddm";
            return [".psx"];
        }

        if (sourceKind == ModelSourceKind.XbxScene)
        {
            // THUG2 Remix gives all 80 native level containers an exact
            // same-directory, same-stem LE COL. Project 8 gives none, so the
            // ordinary strict companion lookup leaves those builds unsupported.
            if (sceneFileName.EndsWith(PspLevelFile.Suffix, StringComparison.OrdinalIgnoreCase))
            {
                sceneSuffix = PspLevelFile.Suffix;
                return [".col.ps2"];
            }

            // Aspyr's THPS4 PC port removes the delimiter between an asset stem
            // and its kind: Alcscn.dat owns Alccol.dat. Keep the same strict
            // non-empty/no-dot namespace gate used by the standalone DAT
            // routers so a generic *.dat file can never acquire a companion by
            // suffix coincidence alone.
            if (IsDelimiterFreeSuffix(sceneFileName, Thps4PcDatSceneFile.SceneSuffix))
            {
                sceneSuffix = Thps4PcDatSceneFile.SceneSuffix;
                return ["col.dat"];
            }

            if (sceneFileName.EndsWith(".scn.xbx", StringComparison.OrdinalIgnoreCase))
            {
                sceneSuffix = ".scn.xbx";
                return [".col.xbx", ".col"];
            }

            if (sceneFileName.EndsWith(".scn.wpc", StringComparison.OrdinalIgnoreCase))
            {
                sceneSuffix = ".scn.wpc";
                return [".col.wpc", ".col"];
            }

            // LE PAK tables identify these payloads by the bare file-type
            // extensions. SourceKind is still required, so an arbitrary .scn
            // is never paired without first passing the XbxScene content gate.
            if (sceneFileName.EndsWith(".scn", StringComparison.OrdinalIgnoreCase))
            {
                sceneSuffix = ".scn";
                return [".col"];
            }

            if (sceneFileName.EndsWith(".scn.xen", StringComparison.OrdinalIgnoreCase))
            {
                sceneSuffix = ".scn.xen";
                return [".col.xen"];
            }
        }

        sceneSuffix = string.Empty;
        return [];
    }

    private static bool IsDelimiterFreeSuffix(string fileName, string suffix)
    {
        return fileName.Length > suffix.Length
               && fileName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
               && !fileName.EndsWith('.' + suffix, StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesPlatformEncoding(string companionName, ReadOnlySpan<byte> data)
    {
        if (data.Length < sizeof(int))
        {
            return false;
        }

        if (companionName.EndsWith(".col.xen", StringComparison.OrdinalIgnoreCase))
        {
            return BinaryPrimitives.ReadInt32BigEndian(data) == 10;
        }

        var version = BinaryPrimitives.ReadInt32LittleEndian(data);
        if (IsDelimiterFreeSuffix(companionName, "col.dat"))
        {
            return version == 8;
        }

        return version is 8 or 9 or 10;
    }

    private static bool HasRenderableTriangle(
        ColScene scene,
        CancellationToken cancellationToken = default)
    {
        var faceOrdinal = 0;
        foreach (var obj in scene.Objects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var face in obj.Faces)
            {
                if ((faceOrdinal++ & 0xFFF) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if ((uint)face.V0 >= (uint)obj.Vertices.Length ||
                    (uint)face.V1 >= (uint)obj.Vertices.Length ||
                    (uint)face.V2 >= (uint)obj.Vertices.Length)
                {
                    continue;
                }

                if (!ModelDocumentGeometryAdapter.IsDegenerate(
                        obj.Vertices[face.V0],
                        obj.Vertices[face.V1],
                        obj.Vertices[face.V2]))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static int CountDocumentTriangles(ModelDocument document)
    {
        return document.Meshes
            .SelectMany(static mesh => mesh.Primitives)
            .Sum(static primitive => primitive.TriangleCount);
    }

    private readonly record struct DocumentMutationSnapshot(
        int MaterialCount,
        int MeshCount,
        int NodeCount,
        int SceneCount,
        int MetadataCount,
        int TriangleCount,
        int[] SceneRootCounts)
    {
        public static DocumentMutationSnapshot Capture(ModelDocument document)
        {
            return new DocumentMutationSnapshot(
                document.Materials.Count,
                document.Meshes.Count,
                document.Nodes.Count,
                document.Scenes.Count,
                document.NativeMetadata.Count,
                document.TriangleCount,
                document.Scenes.Select(static scene => scene.RootNodeIndices.Count).ToArray());
        }

        public void Restore(ModelDocument document)
        {
            Trim(document.Materials, MaterialCount);
            Trim(document.Meshes, MeshCount);
            Trim(document.Nodes, NodeCount);
            Trim(document.NativeMetadata, MetadataCount);

            for (var i = 0; i < Math.Min(SceneCount, document.Scenes.Count); i++)
            {
                Trim(document.Scenes[i].RootNodeIndices, SceneRootCounts[i]);
            }

            Trim(document.Scenes, SceneCount);
            document.TriangleCount = TriangleCount;
        }

        private static void Trim<T>(List<T> list, int count)
        {
            if (list.Count > count)
            {
                list.RemoveRange(count, list.Count - count);
            }
        }
    }
}
