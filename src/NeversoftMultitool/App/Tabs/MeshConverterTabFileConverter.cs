using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Collision;
using NeversoftMultitool.Core.Formats.Mesh;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ddm;
using NeversoftMultitool.Core.Formats.Mesh.Detection;
using NeversoftMultitool.Core.Formats.Mesh.Lit;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skin;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.Ps2;
using NeversoftMultitool.Core.Formats.Texture.Ps2Scene.SceneTex;
using NeversoftMultitool.Core.Formats.Texture.Psx;
using NeversoftMultitool.Core.Formats.Texture.RenderWare;
using SharpGLTF.Schema2;

namespace NeversoftMultitool;

internal static class MeshConverterTabFileConverter
{
    private static readonly MeshModelParser Parser = new();

    internal static readonly string[] Ps2TexExtensions = [".tex.ps2", ".tex", ".img.ps2"];
    internal static readonly string[] Ps2TexSubdirs = ["TEX", "Textures", "IMG"];
    internal static readonly string[] PcSkinExtensions = [".skin.wpc", ".skin.xbx"];
    internal static readonly string[] PcSkinSubdirs = ["SKIN", "Models"];

    /// <summary>
    ///     Converts a mesh file to GLB bytes in memory (no temp files).
    ///     Used by the preview panel for on-select 3D viewing.
    /// </summary>
    public static (byte[]? GlbBytes, int Triangles) ConvertToGlbBytes(
        MeshFileEntry entry,
        WorldzoneTimeOfDay worldzoneTimeOfDay = WorldzoneTimeOfDay.All,
        float worldzoneScale = 1f,
        IReadOnlyDictionary<string, bool>? visibilityOverrides = null,
        bool includeLevelObjects = true,
        XbxSkeletonSelection? xbxSkeletonSelection = null,
        bool includeCollisionOverlay = false,
        CancellationToken cancellationToken = default)
    {
        var (glbBytes, triangles, _) = ConvertToGlbPreview(
            entry,
            worldzoneTimeOfDay,
            worldzoneScale,
            visibilityOverrides,
            includeLevelObjects,
            xbxSkeletonSelection,
            includeCollisionOverlay,
            cancellationToken);
        return (glbBytes, triangles);
    }

    public static (byte[]? GlbBytes, int Triangles, IReadOnlyList<ModelVisibilityGroup> VisibilityGroups)
        ConvertToGlbPreview(
            MeshFileEntry entry,
            WorldzoneTimeOfDay worldzoneTimeOfDay = WorldzoneTimeOfDay.All,
            float worldzoneScale = 1f,
            IReadOnlyDictionary<string, bool>? visibilityOverrides = null,
            bool includeLevelObjects = true,
            XbxSkeletonSelection? xbxSkeletonSelection = null,
            bool includeCollisionOverlay = false,
            CancellationToken cancellationToken = default)
    {
        var result = PreparePreview(entry, worldzoneTimeOfDay, worldzoneScale, visibilityOverrides,
            includeLevelObjects, xbxSkeletonSelection, includeCollisionOverlay, preferNative: false,
            cancellationToken: cancellationToken);
        return (result.GlbBytes, result.Triangles, result.VisibilityGroups ?? []);
    }

    /// <summary>Parses once, retaining a directly admitted static scene or the existing compatibility payload.</summary>
    /// <param name="entry">The selected entry whose source remains valid through preparation.</param>
    /// <param name="worldzoneTimeOfDay">The existing world variant selection.</param>
    /// <param name="worldzoneScale">The existing world coordinate scale.</param>
    /// <param name="visibilityOverrides">Copied source-authored visibility options.</param>
    /// <param name="includeLevelObjects">Whether the existing reader includes supported companion placements.</param>
    /// <param name="xbxSkeletonSelection">The caller's retained explicit rig.</param>
    /// <param name="includeCollisionOverlay">Whether to include the reader's collision overlay.</param>
    /// <param name="cancellationToken">Cancels preparation and rejects obsolete results.</param>
    /// <param name="preferNative">Admits supported static DDM, ordinary DFF rest, or explicitly source-unlit static PSX v3/v6 with supported textures/cutouts
    /// with retained loose or exact archive identity.</param>
    /// <param name="preparationSource">Optional same-read thumbnail observer; native identity still comes from the original row.</param>
    /// <param name="encodeCompatibility">Whether a declined native preparation needs an encoded compatibility preview; thumbnails pass false.</param>
    /// <param name="preferNativeWorld">Whether the owning Models, Levels or thumbnail presenter may attempt placed-DDM admission before compatibility encoding.</param>
    /// <param name="texturePath">Optional existing explicit texture lookup for original-file capture.</param>
    /// <param name="ddxPath">Optional original DDX directory for original-file capture.</param>
    /// <param name="ddmTexturePath">Optional extracted DDM texture directory for original-file capture.</param>
    /// <param name="skaAnimations">Original clips selected for this model's native preview.</param>
    /// <param name="gbaInspectionLight">Optional model-space direction used to select authored GBA outfit shades.</param>
    /// <param name="thps3SourceRead">Observes the exact inputs the named skater importer uses to assemble the outfit.</param>
    /// <param name="skaterPngOnly">Use native capture only for qualified full-body skaters when rendering checked PNGs.</param>
    /// <returns>Owned scene arrays and their original document, an encoded preview, or a native-only decline diagnostic.</returns>
    internal static MeshPreviewResult PreparePreview(MeshFileEntry entry,
        WorldzoneTimeOfDay worldzoneTimeOfDay = WorldzoneTimeOfDay.All,
        float worldzoneScale = 1f, IReadOnlyDictionary<string, bool>? visibilityOverrides = null,
        bool includeLevelObjects = true, XbxSkeletonSelection? xbxSkeletonSelection = null,
        bool includeCollisionOverlay = false, bool preferNative = true, AssetSource? preparationSource = null,
        bool encodeCompatibility = true, bool preferNativeWorld = false,
        string? texturePath = null, string? ddxPath = null, string? ddmTexturePath = null,
        IReadOnlyList<(string Name, SkaAnimation Animation)>? skaAnimations = null,
        System.Numerics.Vector3? gbaInspectionLight = null,
        CancellationToken cancellationToken = default, Action<string, byte[]>? thps3SourceRead = null,
        bool skaterPngOnly = false)
    {
        var document = Parser.Parse(CreateImportRequest(entry, worldzoneTimeOfDay,
            MeshGuiCoordinateScalePolicy.Resolve(entry.IsPakWorldzone, worldzoneScale),
            visibilityOverrides, includeLevelObjects, xbxSkeletonSelection, includeCollisionOverlay,
            preparationSource, texturePath, ddxPath, ddmTexturePath, skaAnimations, cancellationToken, thps3SourceRead));
        cancellationToken.ThrowIfCancellationRequested();
        if (skaterPngOnly)
        {
            preferNative = entry.Thps4PcSkater is not null || entry.PsxSkater is not null ||
                MeshGuiRenderPolicy.IsSkaterPngCandidate(document, entry.FileName, entry.IsThps3Skater);
        }
        var groups = document.VisibilityGroups.ToArray();
        string? unsupportedReason = null;
        if (preferNativeWorld && document.SourceKind == ModelSourceKind.DdmPlacedLevel &&
            GetNativeSourceIdentity(entry) is not null)
        {
            return new MeshPreviewResult(null, document.TriangleCount, groups, null,
                $"{entry.FormatDisplay} | {document.TriangleCount:N0} triangles")
            {
                SourceDocument = document,
                NativeWorldCandidate = true
            };
        }
        if (preferNative && entry.Thps4PcSkater is not null && GetNativeSourceIdentity(entry) is { } shopIdentity &&
            Thps4PcSkaterSceneAdapter.TryAdapt(document, shopIdentity, out var shopScene, out unsupportedReason, cancellationToken))
        {
            return new MeshPreviewResult(null, document.TriangleCount, groups, null, entry.FormatDisplay)
            {
                SourceDocument = document,
                SharedScene = shopScene
            };
        }
        if (preferNative && !entry.IsLevelContent && (entry.Format == "DDM" || entry.IsRwDff || entry.IsThps3Skater) &&
            GetNativeSourceIdentity(entry) is { } sourceIdentity)
        {
            var admitted = entry.IsRwDff || entry.IsThps3Skater
                ? DffSkinnedSceneAdapter.TryAdaptForNativePreview(document, sourceIdentity,
                    out var scene, out unsupportedReason, cancellationToken)
                : DdmNeutralSceneAdapter.TryAdaptForNativePreview(document, sourceIdentity,
                    out scene, out unsupportedReason, cancellationToken);
            if (admitted && scene is not null)
            {
                var triangles = scene.Meshes.Sum(static mesh => mesh.Primitives.Sum(static primitive => primitive.Indices.Count / 3));
                return new MeshPreviewResult(null, triangles, groups, null,
                    $"{entry.FormatDisplay} | {triangles:N0} triangles")
                {
                    SharedScene = scene,
                    SourceDocument = document,
#if WINDOWS_GUI
                    DrawRouteFactory = DffPs2SkinSceneAdapter.UsesNativeRoute(scene)
                        ? () => new Rendering.DffPs2SkinSceneRoute(scene) : null,
                    ColorDomain = DffPs2SkinSceneAdapter.UsesNativeRoute(scene)
                        ? Slfx77.Multitool.WinUI.Direct3D12.Scenes.NativeSceneColorDomain.DisplaySrgbOpaque
                        : Slfx77.Multitool.WinUI.Direct3D12.Scenes.NativeSceneColorDomain.LinearLightSrgb
#endif
                };
            }
        }
        if (preferNative && (entry.IsNdsLevel || entry.IsGbaLevel || entry.IsGbaModel && !entry.IsLevelContent) &&
            GetNativeSourceIdentity(entry) is { } handheldIdentity)
        {
            Slfx77.Multitool.Core.Models.ModelDocument? handheldScene;
            var admitted = document.SourceKind switch
            {
                ModelSourceKind.NdsLevel => NdsLevelSceneAdapter.TryAdapt(document, handheldIdentity, out handheldScene,
                    out unsupportedReason, cancellationToken),
                ModelSourceKind.GbaLevel => GbaLevelSceneAdapter.TryAdapt(document, handheldIdentity, out handheldScene,
                    out unsupportedReason, cancellationToken),
                _ => GbaMorphSceneAdapter.TryAdaptRestForNativePreview(document, handheldIdentity, out handheldScene,
                    out unsupportedReason, cancellationToken, inspectionLightDirection: gbaInspectionLight)
            };
            if (admitted)
            {
                return new MeshPreviewResult(null, document.TriangleCount, groups, null,
                    $"{entry.FormatDisplay} | {document.TriangleCount:N0} triangles")
                {
                    SharedScene = handheldScene,
                    SourceDocument = document
                };
            }
        }
#if WINDOWS_GUI
        if (preferNative && PsxSkaterPreview.IsCandidate(entry) && GetNativeSourceIdentity(entry) is { } skaterIdentity)
        {
            var skater = PsxSkaterPreview.Prepare(document, skaterIdentity, entry.FormatDisplay,
                out unsupportedReason, cancellationToken);
            if (skater is not null)
            {
                return skater;
            }
        }
        else if (preferNative && !skaterPngOnly && !entry.IsLevelContent && document.SourceKind == ModelSourceKind.Psx &&
            GetNativeSourceIdentity(entry) is { } psxIdentity)
        {
            var revision = document.NativeSource is PsxNativeSource native ? native.File.Version : (ushort)0;
            Slfx77.Multitool.Core.Models.ModelDocument? psxScene;
            var admitted = revision switch
            {
                3 => PsxV6StaticSceneAdapter.TryAdaptV3ForNativePreview(document, psxIdentity,
                    out psxScene, out unsupportedReason, cancellationToken),
                4 => PsxV6StaticSceneAdapter.TryAdaptV4ForNativePreview(document, psxIdentity,
                    out psxScene, out unsupportedReason, cancellationToken),
                _ => PsxV6StaticSceneAdapter.TryAdaptForNativePreview(document, psxIdentity,
                    out psxScene, out unsupportedReason, cancellationToken)
            };
            if (admitted && psxScene is not null)
            {
                return new MeshPreviewResult(null, document.TriangleCount, groups, null,
                    $"{entry.FormatDisplay} | {document.TriangleCount:N0} triangles")
                {
                    SharedScene = psxScene,
                    SourceDocument = document,
                    DrawRouteFactory = () => new Rendering.PsxV6StaticSceneRoute(psxScene, revision)
                };
            }
        }
#endif
        if (!encodeCompatibility)
        {
            return new MeshPreviewResult(null, document.TriangleCount, groups, null, entry.FormatDisplay)
            {
                UnsupportedReason = unsupportedReason
            };
        }
        var (glbBytes, count) = ModelExportService.BuildGlbBytes(document);
        cancellationToken.ThrowIfCancellationRequested();
        return new MeshPreviewResult(glbBytes, count, groups, null,
            $"{entry.FormatDisplay} | {count:N0} triangles | {(glbBytes?.Length ?? 0) / 1024:N0} KB")
        {
            UnsupportedReason = unsupportedReason
        };
    }

    /// <summary>Labels the retained input without replacing the exact row used for source navigation.</summary>
    /// <param name="entry">The selected row whose source lease is held through preparation and presentation.</param>
    /// <returns>A loose path or occurrence-qualified archive identity; null for other compatibility inputs.</returns>
    /// <exception cref="ArgumentException">An archive row does not belong to its retained owner.</exception>
    internal static string? GetNativeSourceIdentity(MeshFileEntry entry)
    {
        if (entry.ScannedSkaterIdentity is { } skaterIdentity) return skaterIdentity;
        var suffix = entry.NamedSkaterId is { } id ? "::skater/" + id : string.Empty;
        if (entry.Source is ArchiveAssetSource archive && entry.SourceLifetime is { } owner)
        {
            var reference = owner.GetReference(archive);
            return $"{reference.SourceId}::{reference.OccurrenceId}::{reference.Path}{suffix}";
        }
        if (entry.Source is ArchiveAssetSource captured && entry.NativeArchiveInput is { } input)
        {
            var reference = input.GetReference(captured);
            return $"{reference.SourceId}::{reference.OccurrenceId}::{reference.Path}{suffix}";
        }
        return entry.Source.FileSystemPath is { } path ? Path.GetFullPath(path) + suffix : null;
    }

    /// <summary>Parses the retained selected source and invokes the original portable writers with captured GUI options.</summary>
    /// <param name="entry">Exact selected row; its caller retains source and companion leases until this method finishes.</param>
    /// <param name="outputDir">The independently selected destination or planned relative subdirectory.</param>
    /// <param name="worldzoneTimeOfDay">Original world variant selection.</param>
    /// <param name="worldzoneScale">Original world coordinate scale, resolved by the existing GUI policy.</param>
    /// <param name="outputFormat">GLB, Blender, or the original ordered combination.</param>
    /// <param name="outputStem">Optional captured output stem; a blank value uses the document name.</param>
    /// <param name="visibilityOverrides">Captured visibility choices for the applicable source.</param>
    /// <param name="blenderHelperPath">Optional original Blender helper path.</param>
    /// <param name="includeLevelObjects">Whether supported companion placements are included.</param>
    /// <param name="xbxSkeletonSelection">The exact selected skeleton and its source interpretation.</param>
    /// <param name="includeCollisionOverlay">Whether the applicable collision overlay is included.</param>
    /// <param name="onPublished">Optional borrowed observer of each normally returned writer result, before a later writer runs.</param>
    /// <param name="cancellationToken">Original owning operation token forwarded to parsing and writers.</param>
    /// <returns>The unchanged merged writer result after all selected writers return normally.</returns>
    /// <exception cref="Exception">Original parser, writer, observer, or cancellation failure; already published files remain.</exception>
    public static MeshExportResult ConvertFile(
        MeshFileEntry entry,
        string outputDir,
        WorldzoneTimeOfDay worldzoneTimeOfDay = WorldzoneTimeOfDay.All,
        float worldzoneScale = 1f,
        MeshOutputFormat outputFormat = MeshOutputFormat.Glb,
        string? outputStem = null,
        IReadOnlyDictionary<string, bool>? visibilityOverrides = null,
        string? blenderHelperPath = null,
        bool includeLevelObjects = true,
        XbxSkeletonSelection? xbxSkeletonSelection = null,
        bool includeCollisionOverlay = false,
        Action<MeshExportResult>? onPublished = null,
        CancellationToken cancellationToken = default)
    {
        var effectiveWorldzoneScale = MeshGuiCoordinateScalePolicy.Resolve(
            entry.IsPakWorldzone, worldzoneScale);
        var document = Parser.Parse(CreateImportRequest(
            entry,
            worldzoneTimeOfDay,
            effectiveWorldzoneScale,
            visibilityOverrides,
            includeLevelObjects,
            xbxSkeletonSelection,
            includeCollisionOverlay,
            cancellationToken: cancellationToken));
        cancellationToken.ThrowIfCancellationRequested();
        return ModelExportOperations.Execute(
            document,
            new MeshExportRequest
            {
                OutputDirectory = outputDir,
                OutputStem = string.IsNullOrWhiteSpace(outputStem) ? document.Name : outputStem,
                Format = outputFormat,
                BlenderHelperPath = blenderHelperPath,
                WorldzoneTimeOfDay = worldzoneTimeOfDay,
                WorldzoneScale = effectiveWorldzoneScale,
                CancellationToken = cancellationToken
            }, onPublished);
    }

    /// <summary>Snapshots existing GUI choices while optionally observing the exact source reads used for thumbnails.</summary>
    /// <param name="entry">Original selected row; identity and format facts remain authoritative.</param>
    /// <param name="worldzoneTimeOfDay">Selected world variant.</param>
    /// <param name="worldzoneScale">Existing world coordinate scale.</param>
    /// <param name="visibilityOverrides">Copied source visibility selections.</param>
    /// <param name="includeLevelObjects">Includes supported companion placements.</param>
    /// <param name="xbxSkeletonSelection">Retained explicit rig choice.</param>
    /// <param name="includeCollisionOverlay">Includes the existing supported collision overlay.</param>
    /// <param name="cancellationToken">Cancels parsing.</param>
    /// <param name="preparationSource">Optional observer of the same primary and companion reads; null uses the original source.</param>
    /// <param name="skaAnimations">Original clips passed to the model parser.</param>
    /// <param name="thps3SourceRead">Optional observer for the named skater's original script, meshes and textures.</param>
    /// <returns>An import request preserving all existing defaults and source-specific choices.</returns>
    private static MeshImportRequest CreateImportRequest(
        MeshFileEntry entry,
        WorldzoneTimeOfDay worldzoneTimeOfDay = WorldzoneTimeOfDay.All,
        float worldzoneScale = 1f,
        IReadOnlyDictionary<string, bool>? visibilityOverrides = null,
        bool includeLevelObjects = true,
        XbxSkeletonSelection? xbxSkeletonSelection = null,
        bool includeCollisionOverlay = false,
        AssetSource? preparationSource = null,
        string? texturePath = null, string? ddxPath = null, string? ddmTexturePath = null,
        IReadOnlyList<(string Name, SkaAnimation Animation)>? skaAnimations = null,
        CancellationToken cancellationToken = default, Action<string, byte[]>? thps3SourceRead = null)
    {
        var preparedSkeleton = XbxPreparedSkeletonRequest.Create(
            entry.SupportsExplicitXbxSkeleton,
            xbxSkeletonSelection);
        return new MeshImportRequest
        {
            CancellationToken = cancellationToken,
            Source = entry.IsThps3Skater ? entry.Source : preparationSource ?? entry.Source,
            Thps3SkaterId = entry.Thps3SkaterId,
            Thps4PcSkater = entry.Thps4PcSkater,
            PsxSkater = entry.PsxSkater,
            ThpsPsxLevel = entry.ThpsPsxLevel,
            Thps3SourceRead = thps3SourceRead,
            TexturePath = texturePath,
            DdxPath = ddxPath,
            DdmTexturePath = ddmTexturePath,
            SkaAnimations = skaAnimations,
            FileName = entry.IsThps3Skater ? entry.Source.EntryName : entry.FileName,
            OutputStem = GetOutputStem(entry),
            SourceKind = GetSourceKind(entry),
            Ps2SubFormat = entry.Ps2SubFormat,
            HasPlacedPsxCompanion = entry.HasPlacedPsxCompanion,
            VisibilityOverrides = visibilityOverrides,
            IncludeLevelObjects = includeLevelObjects,
            IncludeCollisionOverlay = includeCollisionOverlay,
            WorldzoneTimeOfDay = worldzoneTimeOfDay,
            WorldzoneScale = MeshGuiCoordinateScalePolicy.Resolve(
                entry.IsPakWorldzone, worldzoneScale),
            PreparedSkeleton = preparedSkeleton.Skeleton,
            PreparedSkeletonSourceName = preparedSkeleton.SourceEntryName,
            PreparedSkeletonIsExactThawXen = preparedSkeleton.IsExactThawXen,
            PreparedSkeletonIsExactLaterXen = preparedSkeleton.IsExactLaterXen,
            PreparedSkeletonIsExactLaterPs3 = preparedSkeleton.IsExactLaterPs3
        };
    }

    private static ModelSourceKind GetSourceKind(MeshFileEntry entry)
    {
        if (entry.Thps4PcSkater is not null) return ModelSourceKind.XbxScene;

        if (entry.IsCol)
        {
            return ModelSourceKind.Collision;
        }

        if (entry.IsPakWorldzone)
        {
            return ModelSourceKind.Ps2Worldzone;
        }

        if (entry.IsPs2Scene)
        {
            return ModelSourceKind.Ps2Scene;
        }

        if (entry.IsPs2Geom)
        {
            return ModelSourceKind.Ps2Geom;
        }

        if (entry.IsXbxScene)
        {
            return ModelSourceKind.XbxScene;
        }

        if (entry.IsRwBsp)
        {
            return ModelSourceKind.RenderWareBsp;
        }

        if (entry.IsRwDff || entry.IsThps3Skater)
        {
            return ModelSourceKind.RenderWareDff;
        }

        if (entry.IsN64Model)
        {
            return ModelSourceKind.N64Model;
        }

        if (entry.IsGbaLevel)
        {
            return ModelSourceKind.GbaLevel;
        }

        if (entry.IsGbaModel)
        {
            return ModelSourceKind.GbaModel;
        }

        if (entry.IsNdsCollision)
        {
            return ModelSourceKind.NdsCollision;
        }

        if (entry.IsNdsLevel)
        {
            return ModelSourceKind.NdsLevel;
        }

        if (entry.IsNdsGeometry)
        {
            return ModelSourceKind.NdsModel;
        }

        if (entry.IsPsx)
        {
            return ModelSourceKind.Psx;
        }

        return ModelSourceKind.Ddm;
    }

    private static string GetOutputStem(MeshFileEntry entry)
    {
        if (entry.NamedSkaterId is { } skaterId) return skaterId;
        if (entry.IsN64Model)
        {
            return MeshTypeDetector.GetN64BundleStem(entry.FileName);
        }

        return MeshConverterTabFileScanner.StripCompoundExtension(entry.FileName);
    }

    internal static Ps2Skeleton? TryLoadPs2Skeleton(MeshFileEntry entry, string stem)
    {
        // Prefer exact companion (.ske.ps2 then .ske). Scanner may have pre-resolved
        // a skeleton from a filesystem-wide index (ThawSkeletonDiscovery); reuse by
        // re-reading via Source so the parse works uniformly for both backings.
        var ps2Bytes = entry.Source.TryReadCompanion(stem + ".ske.ps2");
        if (ps2Bytes != null)
        {
            try
            {
                return Ps2SkeletonFile.Parse(ps2Bytes);
            }
            catch
            {
                /* fall through */
            }
        }

        // Cross-platform .ske and GC big-endian .ske.ngc both route through
        // SkeletonFile.Parse (which gates the THAW variant first).
        foreach (var extension in new[] { ".ske", ".ske.ngc" })
        {
            var skeBytes = entry.Source.TryReadCompanion(stem + extension);
            if (skeBytes == null)
            {
                continue;
            }

            try
            {
                return SkeletonFile.Parse(skeBytes);
            }
            catch
            {
                /* fall through */
            }
        }

        // THAW filesystem fallback: walk Builds/ tree for a humanoid-rig match when
        // the exact companion is missing. Only applies to filesystem-backed sources.
        if (entry is { Ps2SubFormat: Ps2SceneSubFormat.ThawSkin, Source.FileSystemPath: not null })
        {
            var skeletonPath = ThawSkeletonDiscovery.FindSkeletonPath(
                entry.Source.FileSystemPath, stem, isThawSkin: true);
            if (skeletonPath != null)
            {
                try
                {
                    return skeletonPath.EndsWith(".ske.ps2", StringComparison.OrdinalIgnoreCase)
                        ? Ps2SkeletonFile.Parse(skeletonPath)
                        : SkeletonFile.Parse(skeletonPath);
                }
                catch
                {
                    /* proceed without skeleton */
                }
            }
        }

        // Archive fallback: ThawSkeletonDiscovery scoring over the archive's own
        // entry list. Catches humanoid rigs that share a PAK but don't have an
        // exact-stem skeleton (e.g. character models reusing human.ske.ps2).
        if (entry is { Ps2SubFormat: Ps2SceneSubFormat.ThawSkin, Source: ArchiveAssetSource archiveSource })
        {
            var archiveResult = ThawSkeletonDiscovery.FindInArchive(
                archiveSource.Backend.Entries, archiveSource.Backend, stem, isThawSkin: true);
            if (archiveResult is { } result)
            {
                try
                {
                    return result.EntryName.EndsWith(".ske.ps2", StringComparison.OrdinalIgnoreCase)
                        ? Ps2SkeletonFile.Parse(result.Bytes)
                        : SkeletonFile.Parse(result.Bytes);
                }
                catch
                {
                    /* proceed without skeleton */
                }
            }
        }

        return null;
    }

    internal static MeshNamedTextureResolver? BuildRwDffTextureProvider(MeshFileEntry entry)
        => BuildRwTxdTextureProvider(entry);

    // Delegates to the Core resolver so the THPS3 LOD-stem fallback
    // (*_LOD00.skn → base .tex) applies to the GUI preview path too.
    private static MeshNamedTextureResolver? BuildRwTxdTextureProvider(MeshFileEntry entry)
        => MeshCompanionResolver.BuildRwTxdTextureProvider(entry.Source, entry.FileName);
}
