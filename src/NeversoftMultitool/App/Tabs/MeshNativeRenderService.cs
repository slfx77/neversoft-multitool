using System.Numerics;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Mesh.Detection;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Presentation;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool;

/// <summary>Prepares one original loose mesh or exact archive member for native PNG capture, without UI initialization.</summary>
internal static class MeshNativeRenderService
{
    /// <summary>Retains the original file through preparation, native capture retirement and completed PNG publication.</summary>
    internal static async Task RenderAsync(MeshRenderOptions options, Action<string> onPublished,
        CancellationToken cancellationToken)
    {
        MeshRenderCommand.Validate(options, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var path = Path.GetFullPath(options.Input);
        AssetSource source;
        MediaInputOwner inputs;
        MeshRenderArchiveInput? archiveInput = null;
        MeshFileEntry? selected = null;
        PspRemixParkCatalog.Park? pspPark = null;
        string? retainedSkaterId = null;
        Thps3SkaterInstall? retainedInstallation = null;
        if (options.NdsActionIndex.HasValue)
        {
            (selected, inputs) = NdsSkaterRenderInput.TryOpen(path, options.SkaterId!, cancellationToken)
                ?? throw new InvalidDataException(CliHelp.Get("CLI.MeshSkater.MissingNdsRoster"));
            source = selected.Source;
        }
        else if (options.LevelName is { } levelName && MeshRenderCommand.IsLevelCartridge(path))
        {
            (selected, inputs) = await CartridgeLevelRenderInput.OpenAsync(path, levelName, cancellationToken).ConfigureAwait(false);
            source = selected.Source;
        }
        else if (options.LevelName is { } trackName && DhjLevelRows.Select(path, trackName, cancellationToken) is { } track)
        {
            selected = track;
            source = track.Source;
            inputs = new MediaInputOwner(new ExploreArchiveOwner(source.OpenRead(cancellationToken)));
        }
        else if (options.LevelName is { } folderLevel && NamedParkRenderInput.IsNdsFolderCandidate(path, cancellationToken) &&
                 !NamedParkRenderInput.IsCandidate(path, cancellationToken) && !NamedParkRenderInput.IsPspCandidate(path))
        {
            (selected, inputs) = await CartridgeLevelRenderInput.OpenAsync(path, folderLevel, cancellationToken)
                .ConfigureAwait(false);
            source = selected.Source;
        }
        else if (options.LevelName is not null || (options.EntryPath is null && options.SkaterId is null
            && NamedParkRenderInput.IsScenePackage(path, cancellationToken)))
        {
            (source, archiveInput, inputs, pspPark) = NamedParkRenderInput.Open(path, options.LevelName, cancellationToken);
        }
        else if (options.SkaterId is { } id && SkaterMeshCommand.FindPlayStationRoster(path) is { } executable)
        {
            (selected, inputs) = await PsxSkaterRenderInput.OpenAsync(executable, id, cancellationToken).ConfigureAwait(false);
            source = selected.Source;
        }
        else if (options.SkaterId is { } ngageId && NgageSkaterCatalog.FindArchivePath(path) is { } ngageArchive)
        {
            (selected, inputs) = NgageSkaterRows.OpenForCapture(ngageArchive, ngageId, cancellationToken);
            source = selected.Source;
        }
        else if (options.SkaterId is { } shopId && FindShopSkater(path, shopId, cancellationToken) is { } shopSkater)
        {
            selected = shopSkater;
            source = selected.Source;
            inputs = new MediaInputOwner(new ExploreArchiveOwner(source.OpenRead(cancellationToken)));
        }
        else if (options.SkaterId is { } ps2Id && options.EntryPath is null &&
                 Thps4Ps2SkaterRows.TrySelect(path, ps2Id, cancellationToken) is { } ps2Shop)
        {
            (selected, inputs) = ps2Shop;
            source = selected.Source;
        }
        else if (options.SkaterId is { } thps3Id && options.EntryPath is null &&
                 Thps3SkaterInstall.TryOpen(path, cancellationToken) is { } installation)
        {
            source = installation.Profile;
            inputs = new MediaInputOwner(new ExploreArchiveOwner(installation));
            retainedSkaterId = thps3Id;
            retainedInstallation = installation;
        }
        else if (options.SkaterId is { } dsId && options.EntryPath is null &&
                 MeshRenderCommand.IsNdsRosterInput(path, cancellationToken) &&
                 NdsSkaterRenderInput.TryOpen(path, dsId, cancellationToken) is { } dsSkater)
        {
            (selected, inputs) = dsSkater;
            source = selected.Source;
        }
        else if (options.SkaterId is { } gbaId && options.EntryPath is null &&
                 GbaSkaterRoster.HasCandidate(path, cancellationToken))
        {
            if (options.AnimationTimeSeconds is not null)
            {
                throw new ArgumentException(CliHelp.Get("CLI.Console.MeshRender.GbaSkaterStaticPose"), nameof(options));
            }
            (selected, inputs) = GbaSkaterRenderInput.Open(path, gbaId, cancellationToken);
            source = selected.Source;
        }
        else if (options.SkaterId is { } n64Id && options.EntryPath is null &&
                 N64SkaterExportCommand.FindCartridge(path, cancellationToken) is { } cartridge)
        {
            MeshRenderCommand.ValidateN64SkaterOptions(options);
            (selected, inputs, var canonicalId) = N64SkaterRenderInput.Open(cartridge, n64Id, cancellationToken);
            source = selected.Source;
            options = options with { SkaterId = canonicalId };
        }
        else if (options.SkaterId is not null && options.EntryPath is null &&
                 (Directory.Exists(path) || path.EndsWith(".nds", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidDataException(CliHelp.Get("CLI.MeshSkater.MissingNdsRoster"));
        }
        else if (options.EntryPath is { } entryPath)
        {
            archiveInput = MeshRenderArchiveInput.Open(path, entryPath, CliHelp.Catalog, cancellationToken);
            source = archiveInput.Source;
            inputs = new MediaInputOwner(archiveInput);
        }
        else
        {
            source = new FileSystemAssetSource(path);
            // The read-shared original handle prevents replacement while scanner, parser and capture own this identity.
            inputs = new MediaInputOwner(new ExploreArchiveOwner(source.OpenRead(cancellationToken)));
        }
        // Archive readers retain their original handles and owner-relative companion policy through native retirement.
        // Prepared documents own their decoded/encoded companion arrays; no companion is reopened during capture.
        MeshNativePngCaptureSource? pendingCapture = null;
        Exception? failure = null;
        try
        {
            if (pspPark is not null)
            {
                selected = PspRemixLevelRows.Create(source, pspPark, source.DisplayName);
                selected.NativeArchiveInput = archiveInput;
            }
            if (retainedInstallation is { } roster && retainedSkaterId is { } profileSkaterId)
            {
                selected = SelectSkater(source, profileSkaterId, cancellationToken);
                if (source is ArchiveAssetSource archived)
                {
                    var reference = roster.GetReference(archived);
                    selected.ScannedSkaterIdentity = $"{reference.SourceId}::{reference.OccurrenceId}::{reference.Path}::skater/{selected.Thps3SkaterId}";
                }
            }
            if (options.AnimationPath is { } animationPath)
            {
                // Keep the selected original SKA read-shared through native retirement, just like the mesh.
                inputs = new MediaInputOwner(new ExploreArchiveOwner(
                    new FileSystemAssetSource(Path.GetFullPath(animationPath)).OpenRead(cancellationToken)), inputs);
            }
            string outputDirectory;
            if (options.Output is { } output)
            {
                outputDirectory = Path.GetFullPath(output);
            }
            else
            {
                outputDirectory = Directory.Exists(path) ? path : Path.GetDirectoryName(path)!;
            }
#pragma warning disable CA2000 // RenderOwnedAsync accepts the capture; earlier failures retire pendingCapture below, retaining failed cleanup for retry.
            pendingCapture = selected is null
                ? await PrepareAsync(source, inputs.AcquireLease, options, archiveInput, cancellationToken).ConfigureAwait(false)
                : await PrepareEntryAsync(selected, inputs.AcquireLease, options, cancellationToken).ConfigureAwait(false);
#pragma warning restore CA2000
            cancellationToken.ThrowIfCancellationRequested();
            var nativeCamera = options.NativeCamera?.PrepareNativeLevel(pendingCapture.Document.SourceFormat);
            if (nativeCamera is null && !options.ObjectReview && options.Azimuth is null && !options.ExplicitElevation &&
                pendingCapture.OpeningParkCamera is { } openingPark)
            {
                nativeCamera = new MeshNativePngCapturePlanResult(options.Size, options.Size, openingPark);
            }
            Directory.CreateDirectory(outputDirectory);
            var rendering = MeshNativePngRenderer.RenderOwnedAsync(pendingCapture, outputDirectory,
                options.GetOutputStem(pendingCapture.Name), options.Size,
                options.Azimuth, options.Elevation, options.ObjectReview, onPublished, nativeCamera, cancellationToken);
            pendingCapture = null; // RenderOwnedAsync now retires native capture before this source.
            await rendering.ConfigureAwait(false);
        }
        catch (Exception error)
        {
            failure = error;
            if (pendingCapture is not null)
            {
                failure = await MeshNativePngRenderer.RetireInputsAsync(new MediaInputOwner(pendingCapture), failure)
                    .ConfigureAwait(false);
            }
            if (DdxCompanionTextureCache.GetRetirement(failure!) is { } pending)
            {
                // A failed capture/reader must drain before the final original-file root is released.
                inputs = new MediaInputOwner(pending, inputs);
            }
        }
        failure = await MeshNativePngRenderer.RetireInputsAsync(inputs, failure).ConfigureAwait(false);
        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
        }
    }

    /// <summary>Uses the GUI's exact scanner, parser, adapters and material admission, without a compatibility encode.</summary>
    /// <param name="source">The retained original source supplied by the capture input owner.</param>
    /// <param name="acquireSourceLease">Acquires the existing input lease for native work that outlives preparation.</param>
    /// <param name="options">The captured CLI selection and view options.</param>
    /// <param name="archiveInput">The borrowed exact archive owner, required for archive occurrence identity.</param>
    /// <param name="cancellationToken">Cancels preparation without bypassing source retirement.</param>
    /// <returns>The prepared native source retaining its existing capture lease factory.</returns>
    internal static async Task<MeshNativePngCaptureSource> PrepareAsync(AssetSource source, Func<MediaInputLease> acquireSourceLease,
        MeshRenderOptions options, MeshRenderArchiveInput? archiveInput, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (source is ArchiveAssetSource archive)
        {
            ArgumentNullException.ThrowIfNull(archiveInput);
            _ = archiveInput.GetReference(archive);
        }
        else if (archiveInput is not null)
        {
            throw new ArgumentException("A retained archive input requires its original archive source.", nameof(archiveInput));
        }
        var kind = MeshTypeDetector.DetectByName(source.EntryName).Kind;
        var rigidSceneCandidate = kind == MeshFileKind.XbxScene &&
            (source.EntryName.EndsWith(".scn.xbx", StringComparison.OrdinalIgnoreCase) || NamedParkRenderInput.IsThps4Scene(source.EntryName) ||
             ThawXenRigidSceneFile.IsSceneName(source.EntryName) || source.EntryName.EndsWith(".mdl.ps3", StringComparison.OrdinalIgnoreCase) ||
             source.EntryName.EndsWith(".scn.ps3", StringComparison.OrdinalIgnoreCase) || P8XenParkSource.IsMain(source, cancellationToken) ||
             ProvingGroundXenParkSource.Resolve(source, cancellationToken) is not null ||
             ProvingGroundXenPropSource.Resolve(source, cancellationToken) is not null);
        var skinCandidate = kind == MeshFileKind.XbxScene && (NextGenSceneFile.IsLaterPs3SkinFileName(source.EntryName)
            || NextGenSceneFile.IsThawXenSkinFileName(source.EntryName));
        if (options.SkaterId is null && !rigidSceneCandidate && !skinCandidate
            && kind is not (MeshFileKind.Ddm or MeshFileKind.RenderWareDff or MeshFileKind.Psx or MeshFileKind.N64Model
                or MeshFileKind.GbaModel or MeshFileKind.GbaLevel or MeshFileKind.Navigation))
        {
            throw new NotSupportedException("Native PNG rendering does not support this mesh format.");
        }
        if (kind == MeshFileKind.N64Model && options.AnimationPath is not null)
        {
            throw new NotSupportedException("Native Nintendo 64 PNG capture supports rigid models only.");
        }
        if (options.TexturePath is not null && kind != MeshFileKind.RenderWareDff)
        {
            throw new NotSupportedException("--tex applies only to DFF capture. PSX and GBA use their existing beside-source companions.");
        }
        if ((options.DdxPath is not null || options.DdmTexturePath is not null) && kind != MeshFileKind.Ddm)
        {
            throw new NotSupportedException("--ddx and --textures apply only to DDM capture.");
        }
        var entry = options.SkaterId is { } id
            ? SelectSkater(source, id, cancellationToken)
            : MeshConverterTabFileScanner.ScanFile(source, cancellationToken) ??
                throw new NotSupportedException("The original file or its required companions could not be admitted by the mesh scanner.");
        if (rigidSceneCandidate && entry.Thug2XbxPark is null && entry.Thps4PcPark is null &&
            !entry.IsNativeXboxOrPs3Park && !entry.IsProvingGroundProp)
        {
            throw new NotSupportedException(CliHelp.Get("CLI.Console.MeshRender.ParkRequiresMain"));
        }
        entry.NativeArchiveInput = archiveInput;
        return await PrepareEntryAsync(entry, acquireSourceLease, options, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Resolves a skater ID to the gallery row for the selected install or roster package.</summary>
    private static MeshFileEntry? FindShopSkater(string path, string id, CancellationToken token)
    {
        if (P8SkaterCatalog.Find(path, token) is { } project8)
        {
            var actor = SkaterMeshCommand.SelectProject8Skater(project8, id);
            return P8SkaterRows.Create(project8, actor, Path.GetDirectoryName(project8.ProfilePath)!);
        }
        if (ThawXenSkaterCatalog.Find(path, token) is { } wasteland)
        {
            var actor = wasteland.FindEntry(id)
                ?? throw new InvalidDataException(CliHelp.Format("CLI.Console.MeshRender.UnknownSkaterId", id));
            return ThawXenSkaterRows.Create(wasteland, actor, Path.GetDirectoryName(wasteland.ProfilePath)!);
        }
        if (Thps4PcSkaterCatalog.Find(path, token) is { } windows)
        {
            var actor = windows.Entries.FirstOrDefault(entry => entry.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidDataException(CliHelp.Format("CLI.Console.MeshRender.UnknownSkaterId", id));
            return Thps4PcSkaterRows.Create(windows, actor, Path.GetDirectoryName(windows.ProfilePath)!);
        }
        if (SkaterMeshCommand.ReadPspRoster(path, token) is { } pspRoster)
        {
            var actor = SkaterMeshCommand.SelectPspSkater(pspRoster, id);
            return PspRemixSkaterRows.Create(actor);
        }
        if (Thug2XbxSkaterCatalog.Read(path, token) is { } underground)
        {
            var actor = underground.FindFixedSkater(id)
                ?? throw new InvalidDataException(CliHelp.Format("CLI.Console.MeshRender.UnknownSkaterId", id));
            return Thug2XbxSkaterRows.Create(underground, actor, underground.DataDirectory);
        }
        return null;
    }

    private static MeshFileEntry SelectSkater(AssetSource source, string id, CancellationToken cancellationToken) =>
        Thps3SkaterRows.Read(source, source.EntryName, cancellationToken).SingleOrDefault(row =>
            string.Equals(row.Thps3SkaterId, id, StringComparison.OrdinalIgnoreCase) &&
            MeshRenderCommand.IsValidSkaterId(row.Thps3SkaterId)) ??
        throw new InvalidDataException(CliHelp.Format(CliHelp.Catalog, "CLI.Console.MeshRender.UnknownSkaterId", id));

    /// <summary>Prepares the original selected row, including its retained archive occurrence and gameplay outfit.</summary>
    private static async Task<MeshNativePngCaptureSource> PrepareEntryAsync(MeshFileEntry entry,
        Func<MediaInputLease> acquireSourceLease, MeshRenderOptions options, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var psxLevel = entry.IsPsx && entry.IsLevelContent;
        if (options.IncludeCollisionOverlay && !psxLevel && !entry.IsConsoleHavokPark)
        {
            throw new NotSupportedException(MeshRenderCommand.CollisionOverlayRequiresSupportedLevel);
        }
        var placedDdm = entry.HasPlacedPsxCompanion && MeshTypeDetector.DetectByName(entry.Source.EntryName).Kind == MeshFileKind.Ddm;
        // A PS1 level file draws through the packet route with its placed objects, sky layers and clear, less what the
        // native level leaves out and names. What else it cannot draw is refused with its reason.
        if (!psxLevel && !entry.IsNdsLevel && entry.DhjLevel is null && !entry.IsNativeXboxOrPs3Park &&
            entry.PspRemixPark is null && entry.Thug2XbxPark is null && entry.Thps4PcPark is null &&
            ((entry.IsLevelContent && !placedDdm && !entry.IsGbaLevel) || MeshGuiRenderPolicy.RequiresNativeCaptureRebuild(placedDdm, entry.IsPakWorldzone,
                entry.HasSupportedLevelObjectCompanion, entry.SupportsExplicitXbxSkeleton && !entry.IsLaterPs3Skin && !entry.IsLaterXenSkin,
                entry.HasSupportedCollisionOverlayCompanion)))
        {
            throw new NotSupportedException(CliHelp.Get("CLI.Console.MeshRender.NativeLevelSources"));
        }
        var result = options.NdsActionIndex is { } clip
            ? NdsSkaterRenderInput.PrepareAction(entry, clip, cancellationToken)
            : options.AnimationPath is not null ? PrepareAnimation(entry, options, cancellationToken)
            : MeshConverterTabFileConverter.PreparePreview(entry, preferNative: true,
                includeLevelObjects: options.IncludeLevelObjects,
                includeCollisionOverlay: options.IncludeCollisionOverlay && !psxLevel,
                encodeCompatibility: false, preferNativeWorld: placedDdm, texturePath: options.TexturePath,
                ddxPath: options.DdxPath, ddmTexturePath: options.DdmTexturePath,
                gbaInspectionLight: options.ObjectReview ? MeshPreviewLighting.SkaterKey : null, cancellationToken: cancellationToken,
                animateNdsSelection: entry.NdsSkater is not null && options.AnimationTimeSeconds > 0,
                // A PNG is one picture: PS1 colour pulses and scrolling textures show as stored.
                stillFrame: true);
        if (options.IncludeCollisionOverlay && psxLevel)
        {
            result = PreparePsxCollisionCapture(entry, result, cancellationToken);
        }
        else if (options.IncludeCollisionOverlay && !MeshNativePreviewPreparation.HasPreparedCollisionOverlay(result))
        {
            throw new NotSupportedException(result.UnsupportedReason ?? MeshRenderCommand.CollisionOverlayRequiresConsoleHavokPark);
        }
        return await CreateCaptureAsync(entry, result, acquireSourceLease, options, cancellationToken).ConfigureAwait(false);
    }

    private static MeshPreviewResult PreparePsxCollisionCapture(MeshFileEntry entry, MeshPreviewResult result,
        CancellationToken token)
    {
        if (result is not { UsesSharedPsxPackets: true, PsxOrdering: not null, SourceDocument: { } document })
        {
            throw new NotSupportedException(result.UnsupportedReason ?? MeshRenderCommand.CollisionOverlayRequiresSupportedLevel);
        }

        var batches = PsxCollisionWireframe.Build(document, entry.Source, entry.FileName, token);
        if (batches.Count == 0)
        {
            throw new NotSupportedException(MeshRenderCommand.CollisionOverlayRequiresSupportedLevel);
        }

        var vertices = batches.SelectMany(static batch => batch.Vertices).ToArray();
        var colors = batches.Select(static batch => new NativeSceneCollisionColorRun(batch.Vertices.Length, batch.Color)).ToArray();
        return result with { CollisionOverlay = NativeSceneCollisionOverlay.FromColorRuns(vertices, colors) };
    }

    private static async Task<MeshNativePngCaptureSource> CreateCaptureAsync(MeshFileEntry entry, MeshPreviewResult result,
        Func<MediaInputLease> acquireSourceLease, MeshRenderOptions options, CancellationToken cancellationToken)
    {
        var sourceCoordinates = result.NativeWorldCandidate;
        var scene = sourceCoordinates
            ? await ComposePlacedSceneAsync(result, entry, acquireSourceLease, cancellationToken).ConfigureAwait(false)
            : result.SharedScene;
        if (scene is null)
        {
            throw new NotSupportedException(result.UnsupportedReason ??
                "The original mesh is outside the currently admitted static native profile.");
        }
        var useGameplayIdle = entry.IsThps3Skater && options.AnimationPath is null;
        if (useGameplayIdle && !DffPs2SkinSceneAdapter.CanCaptureIdleThumbnail(scene))
            throw new NotSupportedException(CliHelp.Get("CLI.Console.MeshRender.MissingSkaterIdle"));
        var hasDffPose = useGameplayIdle || options.AnimationPath is not null;
        if (options.NdsActionIndex.HasValue && !result.HasNdsSelectionAnimation)
        {
            throw new NotSupportedException(CliHelp.Get("CLI.Console.MeshRender.NdsActionUnavailable"));
        }
        if (entry.NdsSkater is { } dsActor && options.AnimationTimeSeconds > 0 && !result.HasNdsSelectionAnimation)
            throw new NotSupportedException(CliHelp.Format("CLI.Console.MeshRender.NdsMissingSelectionPose", dsActor.Id));
        var hasRosterClip = result.HasRosterPose || result.HasNdsSelectionAnimation;
        // A PNG of a PS1 figure shows the first frame of the clip it stands in.
        var hasRestPose = result.HasPsxRestPose;
        if (scene.Animations.Count != 0 && !hasDffPose && !hasRosterClip && !hasRestPose &&
            !PsxNativeColourPulse.HasPresentationClock(scene))
        {
            throw new NotSupportedException("Native mesh PNG capture requires rest geometry or the admitted surface-color clock.");
        }
        if (!sourceCoordinates)
        {
            NativeSceneMaterialAdmission.Validate(scene, scene.DefaultSceneIndex, cancellationToken);
        }
        // Capture reframes each view through MeshNativePngCapturePlan. Only scene identity and these default
        // Shared presenter lighting values are consumed from this initial state; no viewport pixels are borrowed.
        var appearance = new NativeSceneAppearance(
            CameraPose.LookAt(new Vector3(0, 0, -1), Vector3.Zero, Vector3.UnitY),
            CameraLens.Perspective(MathF.PI / 3, 0.01f, 10),
            sourceCoordinates ? DdmNativeSceneAdapter.Background(scene) ?? Vector3.Zero : result.Backdrop ?? Vector3.Zero,
            new Vector3(-0.4f, 0.8f, -0.6f), 0.75f, new Vector3(0.2f));
        double? duration = scene.Animations.Count == 1 ||
            (scene.SourceFormat == XbxShopSkaterSceneAdapter.P8PspFormat && scene.Animations.Count == 2)
            ? scene.Animations[0].DurationSeconds : null;
        var clipTime = hasDffPose ? options.ResolveDffPoseTime(duration)
            : hasRosterClip ? options.ResolveRosterPoseTime(duration) : 0;
        var state = new SceneCaptureState(scene.DefaultSceneIndex, options.Size, options.Size,
            appearance.Camera, appearance.Lens, appearance.Background, appearance.LightDirection,
            appearance.Ambient, appearance.LightIntensity, false,
            hasDffPose || hasRosterClip || hasRestPose ? 0 : null, clipTime, 0);
        cancellationToken.ThrowIfCancellationRequested();
        var captureName = entry.NdsSkater?.Id ?? entry.NamedSkaterId ??
            (entry.IsNdsLevel || entry.DhjLevel is not null ? entry.FileName : entry.Source.EntryName);
        if (entry.IsN64Model && options.SkaterId is { } n64Id)
        {
            captureName = n64Id;
        }
        return new MeshNativePngCaptureSource(scene, state, captureName, acquireSourceLease,
            sourceCoordinates ? () => new Rendering.DdmNativeSceneRoute(scene) :
                options.ObjectReview ? result.InspectionDrawRoute() : result.DrawRouteFactory, sourceCoordinates,
            sourceCoordinates ? NativeSceneColorDomain.DisplaySrgbOpaque : result.ColorDomain,
            sourceCoordinates ? Rendering.DdmNativeSceneProgram.CreateSchedule(scene) : null,
            sourceCoordinates ? NativeSceneDepthFormat.D24UnormS8 : NativeSceneDepthFormat.D32Float,
            sourceCoordinates ? Rendering.DdmNativeSceneProgram.CreateTextures(scene) : null,
            animationSource: hasDffPose ? result.SourceDocument : null,
            preparedPreview: result)
        {
            // A PS1 prop super keeps the fixed light of a static prop.
            LightFromCamera = result.HasRosterPose || result.HasPsxFigure || DffPs2SkinSceneAdapter.UsesNativeRoute(scene),
            GbaPortrait = result.GbaPortrait,
            NdsPortrait = result.NdsPortrait
        };
    }

    /// <summary>Captures the native scene prepared for this checked model or course.</summary>
    internal static Task<MeshNativePngCaptureSource> PrepareCheckedEntryAsync(MeshFileEntry entry, MeshPreviewResult result,
        int size, float? azimuth, float elevation, bool objectReview, CancellationToken token)
    {
        if (entry.NamedSkaterId is not null && entry.SourceLifetime is null)
            throw new InvalidOperationException("A retained skater roster row is required.");
        var options = new MeshRenderOptions(entry.Source.DisplayName, null, size, azimuth, elevation,
            objectReview ? "object-review" : null, null, null, null)
        { SkaterId = entry.NamedSkaterId };
        // The GUI export workflow already holds the original scan lease through the picker, every render, and
        // native retirement. The document owns its decoded arrays; a later scan cannot supply this row's inputs.
        return CreateCaptureAsync(entry, result, static () => MediaInputLease.Own(), options, token);
    }

    /// <summary>Parses an explicitly selected original clip and uses the GUI's exact DFF animation adapter.</summary>
    private static MeshPreviewResult PrepareAnimation(MeshFileEntry entry, MeshRenderOptions options, CancellationToken token)
    {
        if (!entry.IsRwDff && !entry.IsThps3Skater)
        {
            throw new NotSupportedException("--animation currently requires a supported original THPS3 DFF skin.");
        }
        token.ThrowIfCancellationRequested();
        var animationPath = Path.GetFullPath(options.AnimationPath!);
        var animation = SkaFile.Parse(new FileSystemAssetSource(animationPath).ReadBytes());
        return MeshConverterTabFileConverter.PreparePreview(entry, encodeCompatibility: false,
            texturePath: options.TexturePath, skaAnimations: [(Path.GetFileNameWithoutExtension(animationPath), animation)],
            cancellationToken: token);
    }

    /// <summary>Composes the native world's exact placements while the command retains the final original-input root.</summary>
    /// <param name="prepared">The original parser result, without a compatibility encode.</param>
    /// <param name="entry">The scanned source and its exact companion identity.</param>
    /// <param name="acquireSourceLease">Acquires a nonfinal lease from the command's still-open input root.</param>
    /// <param name="cancellationToken">Cancels this command's preparation and world generation.</param>
    /// <returns>The immutable scene preserving world coordinates, placement order and shared geometry.</returns>
    private static async Task<SharedModelDocument> ComposePlacedSceneAsync(MeshPreviewResult prepared,
        MeshFileEntry entry, Func<MediaInputLease> acquireSourceLease, CancellationToken cancellationToken)
    {
        if (prepared.SourceDocument is not { } document ||
            MeshConverterTabFileConverter.GetNativeSourceIdentity(entry) is not { } identity)
        {
            throw new NotSupportedException("The placed DDM source has no complete native world identity.");
        }
        var lease = acquireSourceLease();
        DdmWorldDocumentSource? world = null;
        SharedModelDocument? scene = null;
        Exception? failure = null;
        try
        {
            // One command owns one original generation; no browser or replacement session is manufactured.
#pragma warning disable CA2000 // The world (or untransferred lease) is retired below through MediaInputOwner; failed retirement retains that exact owner for retry.
            if (!DdmWorldDocumentSource.TryCreateSourceNative(document, identity, 1, lease, out world, out var reason,
                    cancellationToken, cancellationToken))
            {
                throw new NotSupportedException(reason ?? "The placed DDM is outside the admitted native world profile.");
            }
#pragma warning restore CA2000
            scene = await world.ComposeDefaultSceneAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            failure = error;
        }
        // As in thumbnail preparation, this lease is never the final input releaser. Preserve any failed
        // world retirement before RenderAsync can release the original-file root.
        failure = await MeshNativePngRenderer.RetireInputsAsync(
            new MediaInputOwner((IAsyncDisposable?)world ?? lease), failure).ConfigureAwait(false);
        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
        }
        return scene!;
    }
}
