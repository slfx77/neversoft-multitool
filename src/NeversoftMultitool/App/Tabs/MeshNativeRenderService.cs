using System.Numerics;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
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
        MeshRenderCommand.Validate(options);
        cancellationToken.ThrowIfCancellationRequested();
        var path = Path.GetFullPath(options.Input);
        AssetSource source;
        MediaInputOwner inputs;
        MeshRenderArchiveInput? archiveInput = null;
        if (options.EntryPath is { } entryPath)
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
            if (options.AnimationPath is { } animationPath)
            {
                // Keep the selected original SKA read-shared through native retirement, just like the mesh.
                inputs = new MediaInputOwner(new ExploreArchiveOwner(
                    new FileSystemAssetSource(Path.GetFullPath(animationPath)).OpenRead(cancellationToken)), inputs);
            }
            var outputDirectory = options.Output is null ? Path.GetDirectoryName(path)! : Path.GetFullPath(options.Output);
#pragma warning disable CA2000 // RenderOwnedAsync accepts the capture; earlier failures retire pendingCapture below, retaining failed cleanup for retry.
            pendingCapture = await PrepareAsync(source, inputs.AcquireLease, options, archiveInput, cancellationToken)
                .ConfigureAwait(false);
#pragma warning restore CA2000
            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(outputDirectory);
            var rendering = MeshNativePngRenderer.RenderOwnedAsync(pendingCapture, outputDirectory,
                MeshConverterTabFileScanner.StripCompoundExtension(source.EntryName), options.Size,
                options.Azimuth, options.Elevation, options.ObjectReview, onPublished, cancellationToken);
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
        if (kind is not (MeshFileKind.Ddm or MeshFileKind.RenderWareDff or MeshFileKind.Psx or MeshFileKind.GbaModel))
        {
            throw new NotSupportedException("This original format has no admitted static native mesh capture route. " +
                "Supported candidates are DDM (including admitted placed DDM), DFF, PSX v6, rigid unlit PSX v3 opaque/cutout meshes and carved GBA characters; other map routes are not admitted.");
        }
        if (options.TexturePath is not null && kind != MeshFileKind.RenderWareDff)
        {
            throw new NotSupportedException("--tex applies only to DFF capture. PSX and GBA use their existing beside-source companions.");
        }
        if ((options.DdxPath is not null || options.DdmTexturePath is not null) && kind != MeshFileKind.Ddm)
        {
            throw new NotSupportedException("--ddx and --textures apply only to DDM capture.");
        }
        var entry = MeshConverterTabFileScanner.ScanFile(source, cancellationToken)
            ?? throw new NotSupportedException("The original file or its required companions could not be admitted by the mesh scanner.");
        entry.NativeArchiveInput = archiveInput;
        var placedDdm = kind == MeshFileKind.Ddm && entry.HasPlacedPsxCompanion;
        if ((entry.IsLevelContent && !placedDdm) || MeshGuiRenderPolicy.RequiresNativeCaptureRebuild(placedDdm, entry.IsPakWorldzone,
                entry.HasSupportedLevelObjectCompanion, entry.SupportsExplicitXbxSkeleton,
                entry.HasSupportedCollisionOverlayCompanion))
        {
            throw new NotSupportedException("Native mesh capture accepts static models and admitted placed DDM; other level companions and rebuilt presentations are not admitted.");
        }
        var result = options.AnimationPath is not null
            ? PrepareAnimation(entry, options, cancellationToken)
            : MeshConverterTabFileConverter.PreparePreview(entry, preferNative: true,
                encodeCompatibility: false, preferNativeWorld: placedDdm, texturePath: options.TexturePath,
                ddxPath: options.DdxPath, ddmTexturePath: options.DdmTexturePath, cancellationToken: cancellationToken);
        var sourceCoordinates = placedDdm && result.NativeWorldCandidate;
        var scene = sourceCoordinates
            ? await ComposePlacedSceneAsync(result, entry, acquireSourceLease, cancellationToken).ConfigureAwait(false)
            : result.SharedScene;
        if (scene is null)
        {
            throw new NotSupportedException(result.UnsupportedReason ??
                "The original mesh is outside the currently admitted static native profile.");
        }
        if (scene.Animations.Count != 0 && options.AnimationPath is null && !PsxNativeColourPulse.HasPresentationClock(scene))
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
            sourceCoordinates ? DdmNativeSceneAdapter.Background(scene) ?? Vector3.Zero : Vector3.Zero,
            new Vector3(-0.4f, 0.8f, -0.6f), 0.75f, new Vector3(0.2f));
        var state = new SceneCaptureState(scene.DefaultSceneIndex, options.Size, options.Size,
            appearance.Camera, appearance.Lens, appearance.Background, appearance.LightDirection,
            appearance.Ambient, appearance.LightIntensity, false,
            options.AnimationPath is null ? null : 0, options.AnimationTimeSeconds ?? 0, 0);
        cancellationToken.ThrowIfCancellationRequested();
        return new MeshNativePngCaptureSource(scene, state, source.EntryName, acquireSourceLease,
            sourceCoordinates ? () => new Rendering.DdmNativeSceneRoute(scene) : result.DrawRouteFactory, sourceCoordinates,
            sourceCoordinates ? NativeSceneColorDomain.DisplaySrgbOpaque : result.ColorDomain,
            sourceCoordinates ? Rendering.DdmNativeSceneProgram.CreateSchedule(scene) : null,
            sourceCoordinates ? NativeSceneDepthFormat.D24UnormS8 : NativeSceneDepthFormat.D32Float,
            sourceCoordinates ? Rendering.DdmNativeSceneProgram.CreateTextures(scene) : null,
            animationSource: options.AnimationPath is null ? null : result.SourceDocument);
    }

    /// <summary>Parses an explicitly selected original clip and uses the GUI's exact DFF animation adapter.</summary>
    private static MeshPreviewResult PrepareAnimation(MeshFileEntry entry, MeshRenderOptions options, CancellationToken token)
    {
        if (!entry.IsRwDff)
        {
            throw new NotSupportedException("--animation currently requires a supported original THPS3 DFF skin.");
        }
        token.ThrowIfCancellationRequested();
        var animationPath = Path.GetFullPath(options.AnimationPath!);
        var animation = SkaFile.Parse(new FileSystemAssetSource(animationPath).ReadBytes());
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = entry.Source,
            FileName = entry.FileName,
            OutputStem = Path.GetFileNameWithoutExtension(entry.FileName),
            SourceKind = ModelSourceKind.RenderWareDff,
            TexturePath = options.TexturePath,
            SkaAnimations = [(Path.GetFileNameWithoutExtension(animationPath), animation)],
            CancellationToken = token
        });
        token.ThrowIfCancellationRequested();
        var identity = MeshConverterTabFileConverter.GetNativeSourceIdentity(entry)
            ?? throw new NotSupportedException("The original DFF has no native source identity.");
        if (!DffSkinnedSceneAdapter.TryAdaptForNativePreview(document, identity, out var scene, out var reason, token))
        {
            throw new NotSupportedException(reason);
        }
        if (scene.Animations.Count != 1 || scene.Animations[0].DurationSeconds is not { } duration ||
            (options.AnimationTimeSeconds ?? 0) > duration)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Animation time must be within the authored clip duration.");
        }
        return new MeshPreviewResult(null, document.TriangleCount, document.VisibilityGroups.ToArray(), null, entry.FormatDisplay)
        {
            SharedScene = scene,
            SourceDocument = document,
            DrawRouteFactory = DffPs2SkinSceneAdapter.UsesNativeRoute(scene)
                ? () => new Rendering.DffPs2SkinSceneRoute(scene) : null,
            ColorDomain = DffPs2SkinSceneAdapter.UsesNativeRoute(scene)
                ? NativeSceneColorDomain.DisplaySrgbOpaque : NativeSceneColorDomain.LinearLightSrgb
        };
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
