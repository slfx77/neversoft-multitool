using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Documents;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Presentation;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;
using Slfx77.Multitool.WinUI.Images;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool;

/// <summary>Captures admitted DDM, static DFF/PSX v3/v6 and prepared THPS3 rider rest artwork on bounded Shared native workers.</summary>
/// <remarks>
///     Native admission, normal smoothing and material preparation are the same as the existing Models preview.
///     Placed DDMs use the same retained world composition as Models. Unsupported formats remain diagnostic-only;
///     this producer does not render compatibility GLBs.
///     Outer source roots remain retained until native retirement is proven, so a native input lease never becomes
///     the final source releaser. Failed native or source cleanup stops admission and remains retryable on disposal.
/// </remarks>
internal sealed class MeshBrowserThumbnailProducer : IAsyncDisposable
{
    private const int MaximumPixels = 1024;
    private const long Mebibyte = 1024L * 1024;
    private const string Recipe = "nmt-ddm-native-preview-smoothing-materials-v1;static-prop-front:-Z;up:+Y;lower-left;transparent";
    private const string PlacedRecipe = "nmt-ddm-source-display-detail-authored-mips-sphere-queue-d24-background-trg-bank-v4;front:-Z;up:+Y;lower-left;opaque";
    private const string StaticDffRecipe = "nmt-dff-native-static-single-morph-inactive-gs-declared-sampler-observed-companions-v2;static-prop-front:-Z;up:+Y;lower-left;transparent";
    private const string StaticPsxRecipe = "nmt-psx-v6-native-static-source-unlit-display-modulation-opaque-mask-v2;static-prop-front:-Z;up:+Y;lower-left;transparent";
    private const string PacketPsxRecipe = "nmt-psx-v3-native-static-source-unlit-packet-5bit-dither-nearest-opaque-mask-v1;static-prop-front:-Z;up:+Y;lower-left;transparent";
    private const string Thps3RestRecipe = "nmt-gba-thps3-native-parser-rest-first-body-deck-row0-choice0-prepared-page-declared-sampler-v4;rest-artwork-not-engine-idle;front:+Z;up:+Y;lower-left;transparent";
    private readonly ApplicationThumbnailCache? _cache;
    private NativeSceneThumbnailProducer _producer;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<MediaInputOwner> _pendingInputs = [];
    private volatile bool _stopping;
    private bool _disposed;

    /// <summary>Retains the application cache without creating a device or opening any source.</summary>
    /// <param name="cache">Existing per-application 512 MiB storage, or null to omit persistent caching.</param>
    public MeshBrowserThumbnailProducer(ApplicationThumbnailCache? cache)
    {
        _cache = cache;
        _producer = new NativeSceneThumbnailProducer(cache);
    }

    /// <summary>Produces one owned image on a bounded ThumbnailLoader worker, retaining its original source throughout.</summary>
    /// <param name="entry">Original catalog row and its completed source lifetime.</param>
    /// <param name="pixels">Square output size from 1 through 1024 pixels.</param>
    /// <param name="token">The worker token, linked here to the original source generation.</param>
    /// <returns>Real captured pixels, or explicit unsupported-content diagnostics without artwork.</returns>
    /// <remarks>Do not call from the UI thread. Source acquisition, capture and cleanup require no UI dispatch.</remarks>
    public ThumbnailContent Produce(MeshFileEntry entry, int pixels, CancellationToken token)
    {
        try { return ProduceAsync(entry, pixels, token).ConfigureAwait(false).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { throw; }
        catch (Exception error)
        {
            // Retained native/source owners still retire through DisposeAsync; only the display result changes.
            System.Diagnostics.Trace.TraceError("Model thumbnail failed: {0}", error);
            return new ThumbnailContent(null, [DocumentText.Resource("Models.Thumbnail.Failed", error.Message)]);
        }
    }

    /// <summary>Stops admission, drains all preparations, then retires native readers before retrying retained source roots.</summary>
    /// <returns>Completion after every owned native input and source lease has retired.</returns>
    public async ValueTask DisposeAsync()
    {
        _stopping = true;
        await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return;
            }
            await _producer.DisposeAsync().ConfigureAwait(false);
            while (_pendingInputs.Count > 0)
            {
                await ReleaseInputAsync(_pendingInputs[0]).ConfigureAwait(false);
            }
            _disposed = true;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Serializes source preparation and binds exact read fingerprints to one native capture recipe.</summary>
    /// <param name="entry">Immutable scan facts and original source ownership.</param>
    /// <param name="pixels">Bounded output extent.</param>
    /// <param name="cancellationToken">Cancels queued and active work without interrupting retirement.</param>
    /// <returns>Fully owned pixels and retained diagnostics for this exact row.</returns>
    private async Task<ThumbnailContent> ProduceAsync(MeshFileEntry entry, int pixels, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixels);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pixels, MaximumPixels);
        ObjectDisposedException.ThrowIf(_stopping, this);
        using var cancellation = entry.SourceLifetime is { } original
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, original.Snapshot.CancellationToken)
            : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = cancellation.Token;
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_stopping, this);
            token.ThrowIfCancellationRequested();
            var staticPsxCandidate = entry.IsPsx && !entry.IsLevelContent && !entry.IsAnimatableCharacter;
            // Source-family admission stays with the existing adapter after parsing. Other GBA families
            // remain diagnostic-only; this candidate does not select an animation or invent an idle pose.
            var gbaRestCandidate = entry.IsGbaModel && !entry.IsLevelContent;
            if (!entry.IsRwDff && !staticPsxCandidate && !gbaRestCandidate &&
                (entry.Format is not ("DDM" or "DDM (placed)") || entry.IsAnimatableCharacter))
            {
                return Diagnostic(DocumentText.Resource("Models.Thumbnail.UnsupportedFormat"));
            }
            if (entry.SourceLifetime is not { } owner)
            {
                return Diagnostic(DocumentText.Resource("Models.Thumbnail.SourceUnavailable"));
            }

            var inputs = new MediaInputOwner(owner.AcquireLease());
            _pendingInputs.Add(inputs);
            ThumbnailContent result;
            var nativePending = false;
            try
            {
                var reference = GetReference(entry, owner);
                using var observed = new MeshThumbnailIdentitySource(entry.Source, token);
                var prepared = MeshConverterTabFileConverter.PreparePreview(entry,
                    includeLevelObjects: false, includeCollisionOverlay: false, preferNative: true,
                    preparationSource: observed, encodeCompatibility: false, preferNativeWorld: true,
                    cancellationToken: token);
                var scene = prepared.SharedScene;
                var unsupportedReason = prepared.UnsupportedReason;
                if (prepared.NativeWorldCandidate)
                {
                    (scene, unsupportedReason) = await PreparePlacedSceneAsync(prepared, entry, owner, inputs, token)
                        .ConfigureAwait(false);
                }
                // DffSkinnedSceneAdapter delegates skeleton-free documents to the strict static
                // adapter before PreparePreview publishes SharedScene. Reuse that exact admission
                // and copy rather than rebuilding normals/material arrays, but never capture the
                // separately admitted skinned rest route as an idle character portrait.
                var admittedStaticDff = !entry.IsRwDff ||
                    prepared.SourceDocument is { Skeletons.Count: 0, Animations.Count: 0 } &&
                    scene is { Skins.Count: 0, Animations.Count: 0 };
                if (scene is null || !admittedStaticDff)
                {
                    result = Diagnostic(unsupportedReason is { } reason
                        ? DocumentText.Raw(reason)
                        : DocumentText.Resource("Models.Thumbnail.CompatibilityRequired"));
                }
                else
                {
                    var recipe = entry.IsRwDff ? StaticDffRecipe : Recipe;
                    if (entry.IsPsx)
                    {
                        recipe = prepared.SourceDocument?.NativeSource is PsxNativeSource { File.Version: 3 }
                            ? PacketPsxRecipe : StaticPsxRecipe;
                    }
                    if (prepared.NativeWorldCandidate)
                    {
                        recipe = PlacedRecipe;
                    }
                    var isThps3Rest = prepared.SourceDocument?.NativeSource is GbaThps3RiderNativeSource;
                    if (isThps3Rest)
                    {
                        recipe = Thps3RestRecipe;
                    }
                    var schedule = prepared.NativeWorldCandidate ? Rendering.DdmNativeSceneProgram.CreateSchedule(scene) : null;
                    var textures = prepared.NativeWorldCandidate ? Rendering.DdmNativeSceneProgram.CreateTextures(scene) : null;
                    if (prepared.NativeWorldCandidate)
                    {
                        recipe += ";textures:" + DdmNativeMaterial.TextureDigest(scene);
                    }
                    var key = observed.Complete(reference, recipe + ";" + PortraitFraming.RecipeVersion, pixels);
                    var request = CreateRequest(pixels, isThps3Rest ? Vector3.UnitZ : -Vector3.UnitZ,
                        prepared.NativeWorldCandidate, schedule?.Digest, textures?.Digest,
                        prepared.NativeWorldCandidate ? DdmNativeSceneAdapter.Background(scene) : null);
                    nativePending = true;
                    DecodedImage image;
                    try
                    {
                        image = await _producer.GetAsync(key,
                            captureToken => AcquireAsync(scene, inputs, prepared.NativeWorldCandidate,
                                prepared.NativeWorldCandidate ? () => new Rendering.DdmNativeSceneRoute(scene) : prepared.DrawRouteFactory,
                                schedule, textures, captureToken),
                            request, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        // Shared reports cancellation only after successful native retirement; cleanup failures use another exception.
                        nativePending = false;
                        throw;
                    }
                    nativePending = false;
                    token.ThrowIfCancellationRequested();
                    result = new ThumbnailContent(image, scene.Diagnostics.Select(static item => item.Message));
                }
            }
            catch (Exception failure)
            {
                if (DdxCompanionTextureCache.GetRetirement(failure) is { } prerequisites)
                {
                    // Replace the tracked root while holding this gate: failed preparation must retire before
                    // the original source lease, after any native capture has drained.
                    var retainedInputs = new MediaInputOwner(prerequisites, inputs);
                    _pendingInputs[_pendingInputs.IndexOf(inputs)] = retainedInputs;
                    inputs = retainedInputs;
                }
                if (nativePending)
                {
                    // A single capture failure must not prevent later valid artwork when retirement can be proven.
                    try
                    {
                        await _producer.DisposeAsync().ConfigureAwait(false);
                        while (_pendingInputs.Count > 0)
                        {
                            await ReleaseInputAsync(_pendingInputs[0]).ConfigureAwait(false);
                        }
                        // A concurrent pane shutdown closes admission before waiting for this gate.
                        if (!_stopping)
                        {
                            _producer = new NativeSceneThumbnailProducer(_cache);
                        }
                    }
                    catch (Exception cleanup)
                    {
                        _stopping = true;
                        throw new AggregateException(failure, cleanup);
                    }
                }
                else
                {
                    try { await ReleaseInputAsync(inputs).ConfigureAwait(false); }
                    catch (Exception cleanup) { throw new AggregateException(failure, cleanup); }
                }
                throw;
            }
            await ReleaseInputAsync(inputs).ConfigureAwait(false);
            return result;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Composes admitted placements through Shared's composer before transferring any native capture input.</summary>
    /// <param name="prepared">The original parsed document with compatibility encoding disabled.</param>
    /// <param name="entry">The exact source-bearing catalog row.</param>
    /// <param name="owner">The retained catalog supplying generation and cancellation authority.</param>
    /// <param name="inputs">The outer root retained through composition and subsequent native retirement.</param>
    /// <param name="token">Cancels source admission and composition.</param>
    /// <returns>A source-coordinate document including mesh-local offsets, or an explicit capability limitation.</returns>
    private static async Task<(SharedModelDocument? Scene, string? Reason)> PreparePlacedSceneAsync(
        MeshPreviewResult prepared, MeshFileEntry entry, ExploreSourceLifetime owner, MediaInputOwner inputs,
        CancellationToken token)
    {
        if (prepared.SourceDocument is not { } document ||
            MeshConverterTabFileConverter.GetNativeSourceIdentity(entry) is not { } identity)
        {
            return (null, null);
        }
        var lease = inputs.AcquireLease();
        DdmWorldDocumentSource? source = null;
        try
        {
            if (!DdmWorldDocumentSource.TryCreateSourceNative(document, identity, owner.Snapshot.Generation, lease,
                    out source, out var reason, owner.Snapshot.CancellationToken, token))
            {
                return (null, reason);
            }
            return (await source.ComposeDefaultSceneAsync(token).ConfigureAwait(false), null);
        }
        finally
        {
            // This child is never the final input releaser: the tracked outer root remains held through capture.
            if (source is not null)
            {
                await source.DisposeAsync().ConfigureAwait(false);
            }
            else
            {
                await lease.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>Identifies exact nested occurrences or validates a loose file against its retained folder.</summary>
    /// <param name="entry">Original source-bearing row.</param>
    /// <param name="owner">Completed source lifetime retaining that row.</param>
    /// <returns>A stable reference without session generations or ambiguous concatenated identity fields.</returns>
    private static AssetReference GetReference(MeshFileEntry entry, ExploreSourceLifetime owner)
    {
        if (entry.Source is ArchiveAssetSource archive)
        {
            return owner.GetReference(archive);
        }
        if (entry.Source.FileSystemPath is not { } path || owner.Snapshot.Source is not FolderAssetSource folder)
        {
            throw new NotSupportedException("The model source has no supported native thumbnail identity.");
        }
        var relative = Path.GetRelativePath(new Uri(folder.Id).LocalPath, Path.GetFullPath(path));
        // AssetReference rejects rooted paths and upward traversal instead of admitting a foreign file.
        return new AssetReference(folder.Id, relative);
    }

    /// <summary>Transfers a nonfinal child lease only after scene validation, inside the native acquisition factory.</summary>
    /// <param name="scene">Prepared immutable scene from the existing admitted format adapter.</param>
    /// <param name="inputs">Outer root retained until proven native retirement.</param>
    /// <param name="sourceCoordinates">Whether composed placements retain the world presenter's source coordinate policy.</param>
    /// <param name="drawRouteFactory">Optional resource-free application shader factory retained without invocation.</param>
    /// <param name="schedule">Optional original transparent queue bound to the exact composition.</param>
    /// <param name="textures">Optional exact base/detail uses requiring authored filtering.</param>
    /// <param name="token">Current native acquisition cancellation.</param>
    /// <returns>A native input owning the child lease; the outer root retains cleanup responsibility.</returns>
    private static async Task<NativeSceneInput> AcquireAsync(SharedModelDocument scene, MediaInputOwner inputs,
        bool sourceCoordinates, Func<INativeSceneDrawRoute>? drawRouteFactory, NativeSceneDrawSchedule? schedule,
        NativeSceneTextureDeclarations? textures, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var lease = inputs.AcquireLease();
        try
        {
            if (sourceCoordinates)
            {
                return drawRouteFactory is null
                    ? NativeSceneInput.CreateInSourceCoordinates(scene, scene.DefaultSceneIndex, lease)
                    : NativeSceneInput.CreateInSourceCoordinates(scene, drawRouteFactory, scene.DefaultSceneIndex,
                        NativeSceneColorDomain.DisplaySrgbOpaque, lease, schedule, NativeSceneDepthFormat.D24UnormS8, textures);
            }
            return new NativeSceneInput(scene, scene.DefaultSceneIndex, lease) { DrawRouteFactory = drawRouteFactory };
        }
        catch
        {
            // The outer root is still held, so releasing this unclaimed child cannot retire the source.
            await lease.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Removes only successfully retired roots and closes admission after an observable cleanup failure.</summary>
    /// <param name="inputs">The exact root whose capture has retired or whose preparation never reached native code.</param>
    private async Task ReleaseInputAsync(MediaInputOwner inputs)
    {
        try { await inputs.DisposeAsync().ConfigureAwait(false); }
        catch { _stopping = true; throw; }
        _pendingInputs.Remove(inputs);
    }

    /// <summary>Uses Shared's orthographic model framing and explicit native preparation/allocation bounds.</summary>
    /// <param name="pixels">Bounded square image extent.</param>
    /// <param name="front">The admitted source family's normalized front; other static routes retain negative Z.</param>
    /// <param name="sourceDdm">Whether the source program requires opaque display-domain output and integer D24.</param>
    /// <param name="scheduleDigest">The exact declared transparent queue identity.</param>
    /// <param name="textureDigest">The exact selected base/detail binding identity.</param>
    /// <param name="background">Retained authored linear framebuffer clear, or the existing artwork background.</param>
    /// <returns>Static/rest model artwork or opaque source-domain DDM artwork, with no engine-idle or actor-headshot claim.</returns>
    private static NativeSceneCaptureRequest CreateRequest(int pixels, Vector3 front, bool sourceDdm,
        string? scheduleDigest, string? textureDigest, Vector3? background)
    {
        var appearance = new NativeSceneAppearance(new CameraPose(new(0, 0, -5), Vector3.UnitZ, Vector3.UnitY),
            CameraLens.Orthographic(2, .01f, 100), background ?? new Vector3(.04f), Vector3.UnitY, 1, Vector3.One);
        return new NativeSceneCaptureRequest(pixels, pixels, appearance)
        {
            BackgroundAlpha = sourceDdm ? 1 : 0,
            IgnoreOutputAlpha = sourceDdm,
            ColorDomain = sourceDdm ? NativeSceneColorDomain.DisplaySrgbOpaque : NativeSceneColorDomain.LinearLightSrgb,
            DepthFormat = sourceDdm ? NativeSceneDepthFormat.D24UnormS8 : NativeSceneDepthFormat.D32Float,
            DrawScheduleDigest = scheduleDigest,
            ApplicationTextureDigest = textureDigest,
            TimeSeconds = 0,
            LoopClip = false,
            FrameCamera = (bounds, aspect) => PortraitFraming.Create(
                bounds ?? throw new InvalidDataException("The model has no frameable geometry."),
                front, Vector3.UnitY, aspect, .01, region: null,
                orientation: PortraitFramingOrientation.ObjectFrontLowerLeft),
            Preparation = new NativeScenePreparationOptions(256 * Mebibyte, 16 * (int)Mebibyte, 256 * Mebibyte),
            // Shared offscreen capture uses four samples; reserve bounded color/resolve storage.
            Limits = new NativeSceneLimits(256 * (ulong)Mebibyte, 512 * (ulong)Mebibyte, 32 * (ulong)Mebibyte,
                inspectionBytes: 0, presentedNormalBytes: 0, transmissionBytes: 0, multisampleColorBytes: 32 * (ulong)Mebibyte),
            MaximumTargetBytes = 32 * Mebibyte,
            MaximumReadbackBytes = 64 * Mebibyte
        };
    }

    /// <summary>Keeps unsupported artwork explicit and separate from successfully rendered pixels.</summary>
    /// <param name="message">Actual preparation or capability limitation.</param>
    /// <returns>Diagnostic-only content that the shared gallery can expose accessibly.</returns>
    private static ThumbnailContent Diagnostic(DocumentText message) => new(null, [message]);
}
