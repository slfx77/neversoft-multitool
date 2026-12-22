using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Detection;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Slfx77.Multitool.Core.Workflows;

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
    /// <param name="preferNative">Uses the selected format's native scene adapter when its source and materials are supported.</param>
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
    /// <param name="animateNdsSelection">Prepare the full DS player selection clip for playback or a timed capture.</param>
    /// <param name="preferNativePs2Level">Allows a source-rendered PS2 level in the Levels viewport.</param>
    /// <param name="animateWibble">Enables qualified Proving Ground Xbox 360 material playback in the Levels viewport.</param>
    /// <param name="stillFrame">Admits PS1 colour pulses and texture wibbles at their stored state, for one picture.</param>
    /// <param name="meshes">Counts the meshes the reader finds and builds, for the status line, or null.</param>
    /// <param name="textures">Counts the textures the reader finds and decodes, for the status line, or null.</param>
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
        bool skaterPngOnly = false, bool animateNdsSelection = false, bool preferNativePs2Level = false,
        bool animateWibble = false, bool stillFrame = false, LoadTally? meshes = null, LoadTally? textures = null)
    {
        if (entry.DhjLevel is { } handsetTrack)
        {
            return handsetTrack.Prepare(cancellationToken);
        }
        if (entry.DhjWiiCourse is { } wiiCourse)
        {
            return wiiCourse.Prepare(includeLevelObjects, includeCollisionOverlay, encodeCompatibility, cancellationToken);
        }

        var effectiveWorldzoneScale = MeshGuiCoordinateScalePolicy.Resolve(entry.IsPakWorldzone, worldzoneScale);
        // Why the native PS2 level view did not take the row, shown with the preview instead of only in the debugger.
        var levelDecline = MeshPreviewDecline.None;
        string? levelDetail = null;
        if (preferNativePs2Level && Ps2LevelPreviewSource.TryPrepareThaw(entry, preparationSource,
                worldzoneTimeOfDay, effectiveWorldzoneScale, visibilityOverrides, includeLevelObjects, includeCollisionOverlay,
                texturePath, ReadDocument, out levelDecline, out levelDetail, cancellationToken) is { } thaw)
        {
            return thaw;
        }

        var nativePsxOverlay = preferNative && includeCollisionOverlay && !stillFrame && !skaterPngOnly &&
            entry.IsPsx && entry.IsLevelContent && !NgageLevelPreview.IsCandidate(entry, 4, cancellationToken);
        var document = entry.DhjHandsetRider is { } rider ? rider.Build(cancellationToken)
            : entry.NdsSkater is { } skater ? NdsSkaterModel.BuildSelectionPose(skater, cancellationToken, animateNdsSelection)
            : ParseDocument(cancellationToken, includeCollisionOverlay && !nativePsxOverlay);
        cancellationToken.ThrowIfCancellationRequested();
        if (preferNativePs2Level && entry.IsRwBsp && (preparationSource is null || ReferenceEquals(preparationSource, entry.Source)))
        {
            if (includeCollisionOverlay && entry.HasSupportedCollisionOverlayCompanion)
            {
                levelDecline = MeshPreviewDecline.CollisionOverlayShown;
            }
            else if (texturePath is not null)
            {
                levelDecline = MeshPreviewDecline.ExplicitTexturePath;
            }
            else if (GetNativeSourceIdentity(entry) is { } sourceIdentity &&
                Ps2LevelPreviewSource.TryPrepareFoundry(entry, document, sourceIdentity, out levelDecline, out levelDetail,
                    cancellationToken) is { } foundry)
            {
                return foundry;
            }
        }

        if (skaterPngOnly)
        {
            preferNative = entry.IsShopSkater || entry.NdsSkater is not null || entry.PsxSkater is not null ||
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
        if (preferNative && MeshNativePreviewPreparation.Prepare(entry, document, groups, skaterPngOnly,
                gbaInspectionLight, out unsupportedReason, cancellationToken, animateWibble, stillFrame) is { } native)
        {
            if (!nativePsxOverlay)
            {
                return native;
            }

            if (native.IsLivePsxLevel &&
                MeshNativePreviewPreparation.CreatePsxCollisionOverlay(document, preparationSource ?? entry.Source,
                    entry.FileName, cancellationToken) is { } overlay)
            {
                return native with { CollisionOverlay = overlay, ReadCompatibilityDocument = ReadDocument };
            }
        }
        if (!encodeCompatibility)
        {
            return new MeshPreviewResult(null, document.TriangleCount, groups, null, entry.FormatDisplay)
            {
                UnsupportedReason = unsupportedReason,
                NativeDecline = levelDecline,
                NativeDeclineDetail = levelDetail
            };
        }
        if (nativePsxOverlay)
        {
            document = ReadDocument(cancellationToken);
        }
        var (glbBytes, count) = ModelExportService.BuildGlbBytes(document);
        cancellationToken.ThrowIfCancellationRequested();
        return new MeshPreviewResult(glbBytes, count, groups, null,
            $"{entry.FormatDisplay} | {count:N0} triangles | {(glbBytes?.Length ?? 0) / 1024:N0} KB")
        {
            UnsupportedReason = unsupportedReason,
            NativeDecline = levelDecline,
            NativeDeclineDetail = levelDetail
        };

        ModelDocument ReadDocument(CancellationToken token) => ParseDocument(token, includeCollisionOverlay);

        ModelDocument ParseDocument(CancellationToken token, bool withCollision) => Parser.Parse(CreateImportRequest(entry,
            worldzoneTimeOfDay, effectiveWorldzoneScale, visibilityOverrides, includeLevelObjects, xbxSkeletonSelection, withCollision,
            preparationSource, texturePath, ddxPath, ddmTexturePath, skaAnimations, token, thps3SourceRead,
            // Only the still-character route of MeshNativePreviewPreparation.Prepare shows the clip a figure stands in; a
            // skater takes it only when its own character-select clip is not there.
            stillFrame && !skaterPngOnly && (PsxCharacterPreview.IsCandidate(entry) || PsxSkaterPreview.IsCandidate(entry)),
            retainPsxMenuModels: preferNative && !stillFrame && !entry.IsLevelContent,
            prepareNgageOrdering: preferNative && entry.IsPsx && entry.IsLevelContent, meshes: meshes,
            textures: textures));
    }

    /// <summary>Labels the retained input without replacing the exact row used for source navigation.</summary>
    /// <param name="entry">The selected row whose source lease is held through preparation and presentation.</param>
    /// <returns>A loose path or occurrence-qualified archive identity; null for other compatibility inputs.</returns>
    /// <exception cref="ArgumentException">An archive row does not belong to its retained owner.</exception>
    internal static string? GetNativeSourceIdentity(MeshFileEntry entry)
        => MeshNativePreviewPreparation.GetSourceIdentity(entry);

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
        if (entry.DhjLevel is { } handsetTrack)
        {
            return handsetTrack.Export(new MeshExportRequest
            {
                OutputDirectory = outputDir,
                OutputStem = outputStem,
                Format = outputFormat,
                BlenderHelperPath = blenderHelperPath,
                CancellationToken = cancellationToken
            }, onPublished);
        }
        if (entry.DhjHandsetRider is { } rider)
        {
            return rider.Export(new MeshExportRequest
            {
                OutputDirectory = outputDir,
                OutputStem = outputStem,
                Format = outputFormat,
                BlenderHelperPath = blenderHelperPath,
                CancellationToken = cancellationToken
            }, onPublished);
        }
        if (entry.DhjWiiCourse is { } wiiCourse)
        {
            return wiiCourse.Export(new MeshExportRequest
            {
                OutputDirectory = outputDir,
                OutputStem = outputStem,
                Format = outputFormat,
                BlenderHelperPath = blenderHelperPath,
                CancellationToken = cancellationToken
            }, includeLevelObjects, includeCollisionOverlay, onPublished);
        }

        var effectiveWorldzoneScale = MeshGuiCoordinateScalePolicy.Resolve(
            entry.IsPakWorldzone, worldzoneScale);
        var document = entry.NdsSkater is { } skater ? NdsSkaterModel.Build(skater, cancellationToken) : Parser.Parse(CreateImportRequest(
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
    /// <param name="stillPose">Asks for the clip a Spider-Man figure stands in, for one still picture.</param>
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
        CancellationToken cancellationToken = default, Action<string, byte[]>? thps3SourceRead = null, bool stillPose = false,
        bool retainPsxMenuModels = false, bool prepareNgageOrdering = false, LoadTally? meshes = null,
        LoadTally? textures = null)
    {
        var preparedSkeleton = XbxPreparedSkeletonRequest.Create(
            entry.SupportsExplicitXbxSkeleton,
            xbxSkeletonSelection);
        var source = entry.PspRemixPark is { } remix
            ? PspRemixParkCatalog.ResolveMain(remix, cancellationToken)
            : entry.Source;
        var sourceKind = GetSourceKind(entry);
        return new MeshImportRequest
        {
            Meshes = meshes,
            Textures = textures,
            // Read from the row's own source: a thumbnail observer has no folder, and its picture must match the view.
            PsxEngineProfile = sourceKind == ModelSourceKind.Psx
                ? PsxEngineProfileResolver.Resolve(source, cancellationToken)
                : null,
            CancellationToken = cancellationToken,
            Source = entry.IsThps3Skater ? entry.Source : preparationSource ?? source,
            Thps3SkaterId = entry.Thps3SkaterId,
            Thps4PcSkater = entry.Thps4PcSkater,
            ThawXenSkater = entry.ThawXenSkater,
            P8Skater = entry.P8Skater,
            Thps4Ps2Skater = entry.Thps4Ps2Skater,
            Thug2Skater = entry.Thug2Skater,
            PspRemixSkater = entry.PspRemixPortrait is { ModelOwner: not null } pspSkater ? pspSkater : null,
            PsxSkater = entry.PsxSkater,
            PsxStillPose = stillPose,
            PrepareNgageOrdering = prepareNgageOrdering,
            RetainPsxMenuModels = retainPsxMenuModels,
            ZodiacOutfitIndex = entry.ZodiacOutfitIndex,
            ThpsPsxLevel = entry.ThpsPsxLevel,
            Thps3SourceRead = thps3SourceRead,
            TexturePath = texturePath,
            DdxPath = ddxPath,
            DdmTexturePath = ddmTexturePath,
            SkaAnimations = skaAnimations,
            FileName = entry.IsThps3Skater ? entry.Source.EntryName : entry.FileName,
            OutputStem = GetOutputStem(entry),
            SourceKind = sourceKind,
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
        if (entry.IsShopSkater)
        {
            return entry.Thps4Ps2Skater is not null ? ModelSourceKind.Ps2Scene : ModelSourceKind.XbxScene;
        }

        if (entry.IsCol)
        {
            return ModelSourceKind.Collision;
        }

        if (entry.IsNavigation)
        {
            return ModelSourceKind.Navigation;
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

        if (entry.IsZodiacRider)
        {
            return ModelSourceKind.ZodiacRider;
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
