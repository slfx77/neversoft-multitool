using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Detection;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skin;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Formats.Mesh.Nds;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;

namespace NeversoftMultitool;

/// <summary>
///     Builds animated GLB output for the Character Preview tab. Routes both
///     PS2 skinned scenes and THPS3 RW DFF characters through the unified
///     <see cref="MeshModelParser" /> + <see cref="GltfModelExporter" /> pipeline,
///     attaching parsed SKA animations via <c>MeshImportRequest.SkaAnimations</c>.
///     PSX characters use the same pipeline with <c>PsxDecodedAnimations</c>;
///     conservatively gated N64 shells route selected embedded 0x2A/0x2C indices.
/// </summary>
internal static class CharacterAnimationConverter
{
    /// <summary>
    ///     Build an animated GLB from a character + N animations. Returns bytes
    ///     in memory (no temp files). Caller writes to disk as needed.
    /// </summary>
    public static Result BuildAnimatedGlb(
        MeshFileEntry character,
        IReadOnlyList<AnimationProbe> animations,
        IReadOnlyDictionary<string, bool>? visibilityOverrides = null,
        SkaAnimationSourceRig? animationSourceRig = null,
        bool oneShot = false,
        XbxSkeletonSelection? retainedXbxTargetRig = null,
        CancellationToken cancellationToken = default)
    {
        var (document, error) = BuildDocument(
            character,
            animations,
            visibilityOverrides,
            animationSourceRig,
            oneShot,
            retainedXbxTargetRig,
            cancellationToken);
        if (document == null)
        {
            return new Result(null, 0, error);
        }

        var (glbBytes, triangles) = new GltfModelExporter().BuildGlbBytes(document);
        if (triangles == 0 || glbBytes == null)
        {
            return new Result(null, 0, "Mesh has no triangles after skinning.");
        }

        return new Result(glbBytes, triangles, null)
        {
            VisibilityGroups = document.VisibilityGroups.ToArray()
        };
    }

    /// <summary>
    ///     Build the animated model document for a character + N animations.
    ///     The document feeds either exporter (GLB via
    ///     <see cref="GltfModelExporter" />, .blend via
    ///     <see cref="ModelExportService" />).
    ///     <paramref name="oneShot" /> selects the tween end-of-clip branch for
    ///     the two families that store one: PSX banks and N64 direct (0x2A)
    ///     clips. SKA-based PS2/RW characters store every frame and ignore it.
    /// </summary>
    public static DocumentResult BuildDocument(
        MeshFileEntry character,
        IReadOnlyList<AnimationProbe> animations,
        IReadOnlyDictionary<string, bool>? visibilityOverrides = null,
        SkaAnimationSourceRig? animationSourceRig = null,
        bool oneShot = false,
        XbxSkeletonSelection? retainedXbxTargetRig = null,
        CancellationToken cancellationToken = default)
    {
        if (animations.Count == 0)
        {
            return new DocumentResult(null, "No animations selected.");
        }

        if (character.HasThps4PcShopClips && character.Thps4PcSkater is { } actor)
        {
            if (animations is not [{ Source: Thps4PcShopAnimationSource source }] ||
                !ReferenceEquals(source.Character, character) ||
                !ReferenceEquals(actor.FindShopClip(source.Clip.Name), source.Clip))
            {
                return new DocumentResult(null, "Choose one authored shop clip for this character.");
            }

            return new DocumentResult(Thps4PcSkaterModel.Load(actor, cancellationToken, source.Clip.Name), null);
        }
        if (character.PspRemixPortrait is { Project8PortraitModel: not null } psp)
        {
            if (animations is not [{ Source: Project8PspSelectorAnimationSource source }] ||
                !ReferenceEquals(source.Character, character) ||
                PspProject8SkaterMotion.FindSelectorAction(source.Name) is not { } name)
            {
                return new DocumentResult(null, "Choose one original PSP selector action for this skater.");
            }
            return new DocumentResult(PspProject8SkaterPortraitModel.Build(psp, cancellationToken, name), null);
        }

        // Capture the immutable mesh-rig selection once. A GUI clear/replace can
        // happen while this document is built on a worker; provenance and bone
        // data must describe the same click-time selection throughout.
        var xbxSkeletonSelection = retainedXbxTargetRig ?? character.XbxSkeletonSelection;
        var xbxTarget = SkaCharacterAnimationPolicy.ResolveExactXbxTarget(
            character.IsThawXenSkin,
            character.IsLaterXenSkin,
            character.IsLaterPs3Skin,
            xbxSkeletonSelection?.SourceEntryName,
            xbxSkeletonSelection?.IsExactThawXen == true,
            xbxSkeletonSelection?.IsExactLaterXen == true,
            xbxSkeletonSelection?.IsExactLaterPs3 == true);
        var hasExactXbxTarget = xbxTarget != SkaCharacterAnimationTargetDomain.None;

        if (animationSourceRig != null
            && !SkaCharacterAnimationPolicy.SupportsSourceRig(
                character.IsPs2Scene, hasExactXbxTarget))
        {
            return new DocumentResult(null,
                "An explicit animation source rig is supported only for PS2-scene characters "
                + "or an exact native Xbox 360/PS3 skin with its exact mesh rig.");
        }

        if (!SkaCharacterAnimationPolicy.HasCompatibleExactLaterSourceRig(
                xbxTarget, animationSourceRig))
        {
            return new DocumentResult(null,
                "Later native targets using Project 8 animation require a platform-matching "
                + "exact later animation "
                + "source rig; target-rig track-count matching is not accepted.");
        }

        if (character.IsRwDff)
        {
            return BuildRwDff(character, animations, visibilityOverrides);
        }

        if (character.IsPs2Scene)
        {
            return BuildPs2Scene(
                character, animations, visibilityOverrides, animationSourceRig);
        }

        if (character.Format.StartsWith("PSP (", StringComparison.Ordinal)
            && xbxSkeletonSelection?.IsAuthoredPspCut == true)
        {
            return BuildPsp(character, xbxSkeletonSelection, animations, visibilityOverrides);
        }

        if (hasExactXbxTarget)
        {
            return BuildNextGenScene(
                character,
                xbxSkeletonSelection!,
                xbxTarget,
                animations,
                visibilityOverrides,
                animationSourceRig);
        }

        if (character is { IsN64Model: true, N64HasEmbeddedAnimations: true })
        {
            return BuildN64(character, animations, oneShot);
        }

        if (character.IsHandheldMorphCharacter)
        {
            return BuildHandheldMorph(character, animations, cancellationToken);
        }

        if (character.NdsSkater is not null)
        {
            return animations is [var selected]
                ? BuildNamedNdsAction(character, selected, cancellationToken)
                : new DocumentResult(null, "Choose one original indexed clip for this DS skater.");
        }

        if (character.IsNdsGeometry)
        {
            return BuildNds(character, animations);
        }

        if (character is { IsPsx: true, PsxIsSuperModel: true })
        {
            return BuildPsx(character, animations, visibilityOverrides, oneShot);
        }

        return new DocumentResult(null,
            $"Animated preview not supported for {character.FormatDisplay}.");
    }

    /// <summary>
    ///     Resolve the skeleton bone count for a character (used to filter the
    ///     animation list). Returns null when no skeleton is found.
    /// </summary>
    public static int? GetSkeletonBoneCount(
        MeshFileEntry character, XbxSkeletonSelection? retainedXbxTargetRig = null)
    {
        try
        {
            var xbxSkeletonSelection = retainedXbxTargetRig ?? character.XbxSkeletonSelection;
            if (character.ExactXbxAnimationTarget != SkaCharacterAnimationTargetDomain.None
                || character.Format.StartsWith("PSP (", StringComparison.Ordinal)
                && xbxSkeletonSelection?.IsAuthoredPspCut == true)
            {
                return xbxSkeletonSelection!.Skeleton.Bones.Length;
            }

            if (character.IsRwDff)
            {
                var clump = RwDffFile.Parse(character.Source.ReadBytes());
                var skin = clump.Atomics.FirstOrDefault(a => a.SkinData != null)?.SkinData;
                return skin?.NumBones;
            }

            if (character.IsPs2Scene)
            {
                var stem = MeshConverterTabFileScanner.StripCompoundExtension(character.FileName);
                var skel = MeshConverterTabFileConverter.TryLoadPs2Skeleton(character, stem);
                return skel?.Bones.Length;
            }

            if (character is { IsPsx: true, PsxIsSuperModel: true })
            {
                // PSX supers use Objects as bones. Apocalypse / THPS1 flat
                // supers have all-root joints rather than a HIER table.
                return character.ObjectCount;
            }

            if (character is { IsN64Model: true, N64HasEmbeddedAnimations: true })
            {
                return character.ObjectCount;
            }

            if (character.IsGbaModel)
            {
                // A GBA rider is a morph model with no skeleton; the pane's rig
                // size is its vertex count, and every clip fits it.
                var rom = character.Source.TryReadCompanion(GbaLevelCarver.RomEntryName);
                return rom == null ? null : GbaRiderClips.TryGetVertexCount(rom, character.Source.ReadBytes());
            }

            if (character.IsNdsGeometry)
            {
                // The DS engine has no skeleton: bones are the matrices the display
                // list actually uses, identified by provenance in the writer.
                var data = character.Source.ReadBytes();
                return NdsGeometryFile.TryParseValidated(data, out var geometry)
                    ? NdsGxInterpreter.RunInterpreter(data, geometry).UsedMatrices.Count
                    : null;
            }
        }
        catch
        {
            // Skeleton load can fail for many reasons (corrupt file, missing
            // companion, etc.) — surface as "unknown" so the discovery layer
            // doesn't filter every anim out.
        }

        return null;
    }

    private static DocumentResult BuildPsp(
        MeshFileEntry character,
        XbxSkeletonSelection targetRig,
        IReadOnlyList<AnimationProbe> animations,
        IReadOnlyDictionary<string, bool>? visibilityOverrides)
    {
        if (!targetRig.IsAuthoredPspCut
            || character.Source is not ArchiveAssetSource characterSource
            || !PspCutAnimationCatalog.TryRead(characterSource.Backend, out var catalog)
            || catalog == null)
        {
            return new DocumentResult(null,
                "PSP animation requires an authored skin and rig from the same physical CUT.");
        }

        var owned = catalog.Clips.Where(clip =>
            PspCutAnimationCatalog.MatchesSkin(characterSource, clip.Owner)
            && string.Equals(clip.Owner.SkeletonEntryName, targetRig.SourceEntryName,
                StringComparison.OrdinalIgnoreCase)).ToArray();
        var indices = new List<int>();
        foreach (var probe in animations)
        {
            // Preserve exact source identity as well as the numeric segment.
            // A probe from another object/archive cannot borrow a matching rig
            // size or reuse an index from this object's owned sequence.
            if (probe.PspCutSegmentIndex is not { } index || index < 0
                                                          || probe.Source is not ArchiveAssetSource clipSource
                                                          || !ReferenceEquals(clipSource.Backend,
                                                              characterSource.Backend)
                                                          || !owned.Any(clip => clip.Segment.Index == index
                                                              && ReferenceEquals(clip.Entry, clipSource.Entry)))
            {
                return new DocumentResult(null,
                    "A selected PSP animation segment does not belong to this CUT object.");
            }

            if (!indices.Contains(index))
            {
                indices.Add(index);
            }
        }

        if (indices.Count == 0)
        {
            return new DocumentResult(null, "No owned PSP CUT animation segments were selected.");
        }

        var fileName = Path.GetFileName(character.Source.FileSystemPath ?? character.FileName);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = character.Source,
            FileName = fileName,
            OutputStem = MeshConverterTabFileScanner.StripCompoundExtension(character.FileName),
            SourceKind = ModelSourceKind.XbxScene,
            PreparedSkeleton = targetRig.Skeleton,
            PreparedSkeletonSourceName = targetRig.SourceEntryName,
            PspCutAnimationIndices = indices,
            VisibilityOverrides = visibilityOverrides
        });
        return document.Animations.Count > 0
            ? new DocumentResult(document, null)
            : new DocumentResult(null, "The selected owned PSP CUT segments did not decode.");
    }

    private static DocumentResult BuildNextGenScene(
        MeshFileEntry character,
        XbxSkeletonSelection targetRig,
        SkaCharacterAnimationTargetDomain targetDomain,
        IReadOnlyList<AnimationProbe> animations,
        IReadOnlyDictionary<string, bool>? visibilityOverrides,
        SkaAnimationSourceRig? animationSourceRig)
    {
        SkaAnimationBindingPlan bindingPlan;
        try
        {
            bindingPlan = SkaAnimationBindingPlan.Create(targetRig.Skeleton, animationSourceRig);
        }
        catch (InvalidDataException ex)
        {
            return new DocumentResult(null,
                $"Animation rig cannot bind to this character: {ex.Message}");
        }

        if (SkaCharacterAnimationPolicy.RequiresExactLaterSourceRig(targetDomain)
            && (bindingPlan.BoneMap is not { } laterBoneMap
                || laterBoneMap.MappedBoneCount != laterBoneMap.SourceBoneCount))
        {
            return new DocumentResult(null,
                "This later-native Project 8 animation route requires every source-rig QbKey "
                + "and parent edge "
                + "to map to the target rig; partial retargeting is not accepted.");
        }

        var stem = MeshConverterTabFileScanner.StripCompoundExtension(character.FileName);
        var named = new List<(string Name, SkaAnimation Animation)>();
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var probe in animations)
        {
            var animation = TryParseAnimation(probe);
            if (animation == null ||
                !bindingPlan.MatchesTrackCount(animation.BoneTracks.Length) ||
                (SkaCharacterAnimationPolicy.RequiresExactLaterSourceRig(targetDomain)
                 && (!animation.IsNextGenWrappedFormat || animation.Version != 0x28)))
            {
                continue;
            }

            var animationName = AnimationExportName.ForMesh(
                stem, StripAnimExtension(probe.ResolvedDisplayName), usedNames);
            named.Add((animationName, animation));
        }

        if (named.Count == 0)
        {
            return new DocumentResult(null, "No animations matched the character's skeleton.");
        }

        var fileName = Path.GetFileName(character.Source.FileSystemPath ?? character.FileName);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = character.Source,
            FileName = fileName,
            OutputStem = stem,
            SourceKind = ModelSourceKind.XbxScene,
            PreparedSkeleton = targetRig.Skeleton,
            PreparedSkeletonSourceName = targetRig.SourceEntryName,
            PreparedSkeletonIsExactThawXen = targetRig.IsExactThawXen,
            PreparedSkeletonIsExactLaterXen = targetRig.IsExactLaterXen,
            PreparedSkeletonIsExactLaterPs3 = targetRig.IsExactLaterPs3,
            SkaSourceSkeletonSourceName = animationSourceRig?.SourceEntryName,
            SkaSourceSkeletonIsExactLaterXen = animationSourceRig?.IsExactLaterXen == true,
            SkaSourceSkeletonIsExactLaterPs3 = animationSourceRig?.IsExactLaterPs3 == true,
            SkaAnimations = named,
            SkaQbKeyBoneMap = bindingPlan.BoneMap,
            VisibilityOverrides = visibilityOverrides
        });

        return document.Animations.Count > 0
            ? new DocumentResult(document, null)
            : new DocumentResult(null,
                "The selected animations did not bind to the exact native mesh rig.");
    }

    private static DocumentResult BuildN64(
        MeshFileEntry character,
        IReadOnlyList<AnimationProbe> animations,
        bool oneShot)
    {
        var indices = animations
            .Select(static probe => probe.Source)
            .OfType<N64AnimationSource>()
            .Where(source => ReferenceEquals(source.ModelSource, character.Source))
            .Select(static source => source.AnimationIndex)
            .Distinct()
            .ToArray();
        if (indices.Length == 0)
        {
            return new DocumentResult(null, "No embedded N64 animation slots were selected.");
        }

        var fileName = Path.GetFileName(character.Source.FileSystemPath ?? character.FileName);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = character.Source,
            FileName = fileName,
            OutputStem = MeshTypeDetector.GetN64BundleStem(fileName),
            SourceKind = ModelSourceKind.N64Model,
            N64AnimationIndices = indices,
            N64AnimationOneShot = oneShot
        });

        return document.Animations.Count > 0
            ? new DocumentResult(document, null)
            : new DocumentResult(null, "The selected N64 animation slots did not decode.");
    }

    /// <summary>
    ///     The GBA clips a probe selection names, in pane order.
    /// </summary>
    public static IReadOnlyList<int> GbaClipIndices(
        MeshFileEntry character, IReadOnlyList<AnimationProbe> animations)
    {
        return animations
            .Select(static probe => probe.Source)
            .OfType<GbaAnimationSource>()
            .Where(source => ReferenceEquals(source.ModelSource, character.Source))
            .Select(static source => source.ClipIndex)
            .Distinct()
            .ToArray();
    }

    /// <summary>
    ///     Builds ONE GBA clip. The skater animates by morphing, and a glTF
    ///     weights track addresses every target of the mesh, so a document
    ///     carries one clip — callers wanting several build several.
    /// </summary>
    /// <param name="character">Original selected model and borrowed ROM companion source.</param>
    /// <param name="clipIndex">Exact selected native clip index.</param>
    /// <returns>The complete single-clip document, or the original diagnostic when no animation was decoded.</returns>
    /// <exception cref="Exception">Original parser failures propagate to the owning workflow.</exception>
    public static DocumentResult BuildGbaClip(MeshFileEntry character, int clipIndex,
        CancellationToken token = default)
    {
        var fileName = Path.GetFileName(character.Source.FileSystemPath ?? character.FileName);
        var document = GbaClipExportOperation.BuildDocument(character.Source, fileName,
            MeshTypeDetector.GetStem(fileName), clipIndex, token,
            character.IsZodiacRider ? ModelSourceKind.ZodiacRider : ModelSourceKind.GbaModel,
            character.ZodiacOutfitIndex);

        return document.Animations.Count > 0 || character.IsZodiacRider
            ? new DocumentResult(document, null)
            : new DocumentResult(null, "The selected GBA animation clip did not decode.");
    }

    private static DocumentResult BuildHandheldMorph(
        MeshFileEntry character,
        IReadOnlyList<AnimationProbe> animations,
        CancellationToken token)
    {
        var indices = GbaClipIndices(character, animations);
        return indices.Count == 0
            ? new DocumentResult(null, "No animation clips from this source were selected.")
            : BuildGbaClip(character, indices[0], token);
    }

    /// <summary>Builds one original indexed action with the named DS skater's body and board.</summary>
    /// <param name="actor">The exact named row retained by the caller's source lease.</param>
    /// <param name="probe">One deferred clip from that row's original model source.</param>
    /// <param name="token">Cancels source reads and model construction.</param>
    /// <returns>The complete composed document, or a diagnostic for a foreign selection.</returns>
    internal static DocumentResult BuildNamedNdsAction(MeshFileEntry actor, AnimationProbe probe,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (actor.NdsSkater is not { } skater || !ReferenceEquals(actor.Source, skater.Source) ||
            probe.Source is not NdsAnimationSource source || !ReferenceEquals(source.ModelSource, actor.Source))
        {
            return new DocumentResult(null, "Choose one original indexed clip for this DS skater.");
        }
        return new DocumentResult(NdsSkaterModel.Build(skater, token, source.ClipIndex), null);
    }

    /// <summary>
    ///     The DS clips a probe selection names, in pane order.
    /// </summary>
    public static IReadOnlyList<int> NdsClipIndices(
        MeshFileEntry character, IReadOnlyList<AnimationProbe> animations)
    {
        return animations
            .Select(static probe => probe.Source)
            .OfType<NdsAnimationSource>()
            .Where(source => ReferenceEquals(source.ModelSource, character.Source))
            .Select(static source => source.ClipIndex)
            .Distinct()
            .ToArray();
    }

    /// <summary>
    ///     Builds a DS model carrying the selected clips. Unlike GBA morph targets,
    ///     DS clips are ordinary skinned tracks over the display list's matrices, so
    ///     several fit in one document.
    /// </summary>
    private static DocumentResult BuildNds(
        MeshFileEntry character,
        IReadOnlyList<AnimationProbe> animations)
    {
        var indices = NdsClipIndices(character, animations);
        if (indices.Count == 0)
        {
            return new DocumentResult(null, "No DS animation clips were selected.");
        }

        var fileName = Path.GetFileName(character.Source.FileSystemPath ?? character.FileName);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = character.Source,
            FileName = fileName,
            OutputStem = MeshTypeDetector.GetStem(fileName),
            SourceKind = ModelSourceKind.NdsModel,
            NdsAnimationIndices = indices
        });

        return document.Animations.Count == 0
            ? new DocumentResult(null, "The selected DS clips do not apply to this model.")
            : new DocumentResult(document, null);
    }

    private static DocumentResult BuildPs2Scene(
        MeshFileEntry character,
        IReadOnlyList<AnimationProbe> animations,
        IReadOnlyDictionary<string, bool>? visibilityOverrides,
        SkaAnimationSourceRig? animationSourceRig)
    {
        var stem = MeshConverterTabFileScanner.StripCompoundExtension(character.FileName);
        var skeleton = MeshConverterTabFileConverter.TryLoadPs2Skeleton(character, stem);
        if (skeleton == null)
        {
            return new DocumentResult(null, "No skeleton found for this character.");
        }

        // V1 (THPS4) skeletons have no native bind pose; enrich from a default
        // animation in the same archetype subtree if available.
        if (skeleton.Version == 1)
        {
            var defaultAnim = TryFindDefaultPoseAnim(character, animations[0]);
            if (defaultAnim != null && defaultAnim.BoneTracks.Length == skeleton.Bones.Length)
            {
                skeleton = Ps2SkeletonDefaultPose.EnrichWithDefaultPose(skeleton, defaultAnim);
            }
        }

        SkaAnimationBindingPlan bindingPlan;
        try
        {
            bindingPlan = SkaAnimationBindingPlan.Create(skeleton, animationSourceRig);
        }
        catch (InvalidDataException ex)
        {
            return new DocumentResult(null, $"Animation rig cannot bind to this character: {ex.Message}");
        }

        var named = new List<(string Name, SkaAnimation Animation)>();
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var probe in animations)
        {
            var anim = TryParseAnimation(probe);
            if (anim == null)
            {
                continue;
            }

            if (!bindingPlan.MatchesTrackCount(anim.BoneTracks.Length))
            {
                continue;
            }

            var animationName = AnimationExportName.ForMesh(
                stem, StripAnimExtension(probe.ResolvedDisplayName), usedNames);
            named.Add((animationName, anim));
        }

        if (named.Count == 0)
        {
            return new DocumentResult(null, "No animations matched the character's skeleton.");
        }

        var fileName = Path.GetFileName(character.Source.FileSystemPath ?? character.FileName);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = character.Source,
            FileName = fileName,
            OutputStem = stem,
            SourceKind = ModelSourceKind.Ps2Scene,
            Ps2SubFormat = character.Ps2SubFormat,
            PreparedSkeleton = skeleton,
            SkaAnimations = named,
            SkaQbKeyBoneMap = bindingPlan.BoneMap,
            VisibilityOverrides = visibilityOverrides
        });

        return new DocumentResult(document, null);
    }

    private static DocumentResult BuildRwDff(
        MeshFileEntry character,
        IReadOnlyList<AnimationProbe> animations,
        IReadOnlyDictionary<string, bool>? visibilityOverrides)
    {
        var clump = RwDffFile.Parse(character.Source.ReadBytes());
        var skin = clump.Atomics.FirstOrDefault(a => a.SkinData != null)?.SkinData;
        if (skin == null)
        {
            return new DocumentResult(null, "DFF clump is not skinned.");
        }

        var fileName = Path.GetFileName(character.Source.FileSystemPath ?? character.FileName);
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var named = new List<(string Name, SkaAnimation Animation)>();
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var probe in animations)
        {
            var anim = TryParseAnimation(probe);
            if (anim == null)
            {
                continue;
            }

            if (anim.BoneTracks.Length != skin.NumBones)
            {
                continue;
            }

            var animationName = AnimationExportName.ForMesh(
                stem, StripAnimExtension(probe.ResolvedDisplayName), usedNames);
            named.Add((animationName, anim));
        }

        if (named.Count == 0)
        {
            return new DocumentResult(null, "No animations matched the character's bone count.");
        }

        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = character.Source,
            FileName = fileName,
            OutputStem = stem,
            SourceKind = ModelSourceKind.RenderWareDff,
            SkaAnimations = named,
            VisibilityOverrides = visibilityOverrides
        });

        return new DocumentResult(document, null);
    }

    private static DocumentResult BuildPsx(
        MeshFileEntry character,
        IReadOnlyList<AnimationProbe> animations,
        IReadOnlyDictionary<string, bool>? visibilityOverrides,
        bool oneShot)
    {
        var data = character.Source.ReadBytes();
        var psxFile = PsxMeshFile.Parse(data);
        if (psxFile == null)
        {
            return new DocumentResult(null, "PSX file has no parseable mesh data.");
        }

        if (!psxFile.IsSuperModel)
        {
            return new DocumentResult(null, "PSX file is not a character super model.");
        }

        // Translation channels compose through the hierarchy that ships with
        // the anim data, so clips from an external bank (e.g. sk2anim.psx)
        // carry that bank's parent table. Cache per bank — probes from the
        // same bank share it.
        var stem = MeshConverterTabFileScanner.StripCompoundExtension(character.FileName);
        var parentsByBank = new Dictionary<AssetSource, int[]?>();
        var clips = new List<PsxAnimationClip>();
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var probe in animations)
        {
            if (probe.Source is not PsxAnimationSource psxSource)
            {
                continue;
            }

            try
            {
                var animation = psxSource.Decode(oneShot);
                if (animation.BoneCount != psxFile.Objects.Count)
                {
                    continue;
                }

                if (!parentsByBank.TryGetValue(psxSource.BankSource, out var parents))
                {
                    parents = PsxAnimationBank.TryBuildSourceParentIndices(
                        psxSource.BankSource, psxFile.Objects.Count, psxSource.BoneRemap);
                    parentsByBank[psxSource.BankSource] = parents;
                }

                var animationName = AnimationExportName.ForMesh(
                    stem, probe.ResolvedDisplayName, usedNames);
                clips.Add(new PsxAnimationClip(animationName, animation, parents));
            }
            catch
            {
                // Single anim failed — keep going so the rest can still preview.
            }
        }

        if (clips.Count == 0)
        {
            return new DocumentResult(null, "No animations decoded successfully for this PSX character.");
        }

        var fileName = Path.GetFileName(character.Source.FileSystemPath ?? character.FileName);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = character.Source,
            FileName = fileName,
            OutputStem = Path.GetFileNameWithoutExtension(fileName),
            SourceKind = ModelSourceKind.Psx,
            PsxSkater = character.PsxSkater,
            PsxAnimationOptions = new PsxAnimationOptions(
                Fps: PsxAnimationBank.DefaultPreviewFps, OneShot: oneShot),
            PsxAnimationClips = clips,
            VisibilityOverrides = visibilityOverrides
        });

        return new DocumentResult(document, null);
    }

    private static SkaAnimation? TryParseAnimation(AnimationProbe probe)
    {
        try
        {
            var bytes = probe.Source.ReadBytes();

            var table = SkaFile.RequiresCompressionTable(bytes)
                ? probe.Source switch
                {
                    ArchiveAssetSource archiveSource =>
                        SkaArchiveCompressionTableResolver.TryResolve(archiveSource),
                    { FileSystemPath: { } fsPath } => SkaCommand.FindCompressTable(fsPath),
                    _ => null
                }
                : null;

            return Thps4PcDatAnimationFile.IsCandidateFileName(probe.Source.EntryName)
                ? Thps4PcDatAnimationFile.ParseExact(bytes, table)
                : SkaFile.ParseExportableCharacterAnimation(bytes, table);
        }
        catch
        {
            return null;
        }
    }

    private static SkaAnimation? TryFindDefaultPoseAnim(
        MeshFileEntry character, AnimationProbe seedAnim)
    {
        // V1 default-pose enrichment requires a filesystem-backed character (so
        // we can walk ancestor dirs for {archetype}/default.ska.ps2). Archive-
        // backed characters fall back to identity bind pose.
        var skinFsPath = character.Source.FileSystemPath;
        var animFsPath = seedAnim.Source.FileSystemPath;
        if (skinFsPath == null || animFsPath == null)
        {
            return null;
        }

        try
        {
            var defaultPath = SkaCommand.FindDefaultPoseFile(skinFsPath, animFsPath);
            if (defaultPath == null)
            {
                return null;
            }

            var bytes = File.ReadAllBytes(defaultPath);
            var table = SkaCommand.FindCompressTable(defaultPath);
            return Thps4PcDatAnimationFile.IsCandidateFileName(defaultPath)
                ? Thps4PcDatAnimationFile.ParseExact(bytes, table)
                : SkaFile.ParseExportableCharacterAnimation(bytes, table);
        }
        catch
        {
            return null;
        }
    }

    private static string StripAnimExtension(string fileName)
    {
        return SkaCommand.GetOutputStem(fileName);
    }

    public sealed record Result(byte[]? GlbBytes, int Triangles, string? Error)
    {
        public IReadOnlyList<ModelVisibilityGroup> VisibilityGroups { get; init; } = [];
    }

    public sealed record DocumentResult(ModelDocument? Document, string? Error);
}
