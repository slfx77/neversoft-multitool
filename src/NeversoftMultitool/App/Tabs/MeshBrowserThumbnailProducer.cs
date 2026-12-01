using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Nds;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Documents;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;
using Slfx77.Multitool.WinUI.Images;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool;

/// <summary>Renders model portraits, objects and level thumbnails from their prepared native scenes.</summary>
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
    private const float RemixPortraitSeconds = 0.5f;
    private const long Mebibyte = 1024L * 1024;
    private const string Recipe = "nmt-ddm-native-preview-smoothing-materials-v1;static-prop-front:-Z;up:+Y;lower-left;transparent";
    private const string PlacedRecipe = "nmt-ddm-source-display-detail-authored-mips-sphere-queue-d24-background-trg-bank-v4;front:-Z;up:+Y;lower-left;opaque";
    private const string StaticDffRecipe = "nmt-dff-native-static-single-morph-inactive-gs-declared-sampler-observed-companions-v2;static-prop-front:-Z;up:+Y;lower-left;transparent";
    private const string Ps2SkinRestRecipe = "nmt-dff-ps2-skin-rest-gs-tex-d32-v3;portrait;studio;opaque";
    private const string Ps2SkaterIdleRecipe = "nmt-dff-ps2-skater-idle-0.8s-gs-tex-d32-v4;portrait;studio;opaque";
    private const string StaticPsxRecipe = "nmt-psx-v6-native-static-source-unlit-display-modulation-opaque-mask-v2;static-prop-front:-Z;up:+Y;lower-left;transparent";
    private const string PacketPsxRecipe = "nmt-psx-v3-native-static-source-unlit-packet-5bit-dither-nearest-opaque-mask-v1;static-prop-front:-Z;up:+Y;lower-left;transparent";
    private const string PacketPsxV4Recipe = "nmt-psx-v4-native-static-packet-v3;front:+Z;isometric;inspection-fill;transparent";
    private const string PsxSkaterRecipe = "nmt-psx-v4-skater-select-v1;frame0;portrait;studio;opaque";
    private const string Thps2RosterRecipe = "nmt-gba-thps2-roster-v1;frame0;outfit0;portrait";
    private const string GbaMapRecipe = "nmt-gba-map-v2;surface;default-overlays;isometric";
    private const string DhjCourseRecipe = "nmt-gba-dhj-course-v2;polygons;palette;nearest-repeat;opening-perspective";
    private const string NdsMapRecipe = "nmt-nds-level-v2;solid-collision-framing;isometric";
    private const string Thps3RestRecipe = "nmt-gba-thps3-native-parser-rest-first-body-deck-row0-choice0-prepared-page-declared-sampler-v4;rest-artwork-not-engine-idle;front:+Z;up:+Y;lower-left;transparent";
    private readonly ApplicationThumbnailCache? _cache;
    private NativeSceneThumbnailProducer _producer;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<MediaInputOwner> _pendingInputs = [];
    private volatile bool _stopping;
    private bool _disposed;

    private delegate bool TryFramePortrait(ScenePoseWorkspace pose, Bounds3 bounds, float aspect,
        out CameraFrame? frame, CancellationToken token);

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
    public ThumbnailContent Produce(MeshFileEntry entry, int pixels, CancellationToken token) =>
        Produce(entry, pixels, posedRemix: false, token);

    /// <summary>Captures the posed Remix skater's head and shoulders from its original shop animation.</summary>
    internal ThumbnailContent ProducePosedRemixPortrait(MeshFileEntry entry, int pixels, CancellationToken token) =>
        Produce(entry, pixels, posedRemix: true, token);

    private ThumbnailContent Produce(MeshFileEntry entry, int pixels, bool posedRemix, CancellationToken token)
    {
        try { return ProduceAsync(entry, pixels, posedRemix, token).ConfigureAwait(false).GetAwaiter().GetResult(); }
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
    /// <param name="posedRemix">Requests a native Remix shop portrait instead of its select artwork.</param>
    /// <param name="cancellationToken">Cancels queued and active work without interrupting retirement.</param>
    /// <returns>Fully owned pixels and retained diagnostics for this exact row.</returns>
    private async Task<ThumbnailContent> ProduceAsync(MeshFileEntry entry, int pixels, bool posedRemix, CancellationToken cancellationToken)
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
            if (posedRemix && entry.PspRemixPortrait is not { IsProject8: false, Model: not null })
            {
                return Diagnostic(DocumentText.Resource("Models.Thumbnail.RemixPoseUnavailable"));
            }
            if (!posedRemix && entry.SelectArtworkId is not null)
            {
                if (entry.SourceLifetime is not { } portraitOwner)
                {
                    return Diagnostic(DocumentText.Resource("Models.Thumbnail.SourceUnavailable"));
                }
                await using var portraitLease = portraitOwner.AcquireLease();
                return new ThumbnailContent(SkaterSelectArtwork.Read(entry, pixels, token));
            }
            if (entry.HandsetLevel is { } handset)
            {
                await using var lease = entry.SourceLifetime?.AcquireLease();
                return new ThumbnailContent(handset.MakeThumbnail(pixels, token));
            }
            if (entry.IsZodiacLevel || entry.ThpsPsxLevel is not null || entry.Thps3Ps2Park is not null || entry.Thps4PcPark is not null ||
                entry.ThugPs2Park is not null || entry.Thug2XbxPark is not null || entry.PspRemixPark is not null)
            {
                if (entry.SourceLifetime is not { } lifetime)
                {
                    return Diagnostic(DocumentText.Resource("Models.Thumbnail.SourceUnavailable"));
                }
                await using var lease = lifetime.AcquireLease();
                if (entry.PspRemixPark is { } remix)
                {
                    return remix.Artwork is { } sign
                        ? new ThumbnailContent(PspRemixParkArtwork.Read(sign, pixels, token))
                        : Diagnostic(DocumentText.Resource("Levels.Thumbnail.MissingParkArt"));
                }
                if (entry.Thps3Ps2Park is not null)
                {
                    return entry.Thps3Ps2LoadingArtwork is { } thps3Artwork
                        ? new ThumbnailContent(Thps3Ps2LevelArtwork.Read(thps3Artwork, pixels, token))
                        : Diagnostic(DocumentText.Resource("Levels.Thumbnail.MissingParkArt"));
                }
                if (entry.Thug2XbxPark is { } underground2)
                    return underground2.ArtworkPath is { } imagePath
                        ? new ThumbnailContent(Thug2XbxParkArtwork.Read(new FileSystemAssetSource(imagePath), pixels, token))
                        : Diagnostic(DocumentText.Resource("Levels.Thumbnail.MissingParkArt"));
                if (entry.ThugPs2Park is { } underground)
                    return underground.Artwork is { } image
                        ? new ThumbnailContent(ThugPs2ParkArtwork.Read(image, pixels, token))
                        : Diagnostic(DocumentText.Resource("Levels.Thumbnail.MissingParkArt"));
                if (entry.Thps4PcPark is not null)
                    return entry.Thps4PcLoadingArtwork is { } loadingArtwork
                        ? new ThumbnailContent(Thps4PcParkArtwork.Read(loadingArtwork, pixels, token))
                        : Diagnostic(DocumentText.Resource("Levels.Thumbnail.MissingParkArt"));
                if (entry.ThpsPsxLevel is not null)
                    return entry.ThpsPsxMenuArtwork is { } artwork
                        ? new ThumbnailContent(ThpsPsxLevelArtwork.Read(artwork, pixels, token))
                        : Diagnostic(DocumentText.Resource("Levels.Thumbnail.MissingParkArt"));
                return new ThumbnailContent(ZodiacLevelRows.MakeThumbnail(entry, pixels, token));
            }
            var staticPsxCandidate = entry.IsPsx && !entry.IsLevelContent && !entry.IsAnimatableCharacter;
            var gbaCandidate = entry.IsGbaLevel || entry.IsGbaModel && !entry.IsLevelContent;
            var isDffModel = entry.IsRwDff || entry.IsThps3Skater;
            var n64Skater = entry.N64SkaterId is not null;
            if (!entry.IsShopSkater && entry.NdsSkater is null && !n64Skater && !isDffModel && !staticPsxCandidate &&
                !PsxSkaterPreview.IsCandidate(entry) && !gbaCandidate && !entry.IsNdsLevel && entry.DhjLevel is null &&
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
                var reference = entry.DhjLevel is null && !posedRemix ? GetReference(entry, owner) : null;
                using var observed = posedRemix ? null : new MeshThumbnailIdentitySource(entry.Source, token);
                var idleSource = entry.IsRwDff
                    ? Thps3SkaterIdleSource.Resolve(entry.Source, entry.Thps3IdleSource, token)
                    : null;
                IReadOnlyList<(string Name, SkaAnimation Animation)>? idle = idleSource is null || observed is null ? null :
                    [(Thps3SkaterIdleSource.ClipName, SkaFile.Parse(observed.ReadAnimation(idleSource)))];
                var prepared = MeshConverterTabFileConverter.PreparePreview(entry,
                    includeLevelObjects: false, includeCollisionOverlay: false, preferNative: true,
                    preparationSource: entry.IsNdsLevel || n64Skater ? entry.Source : observed,
                    encodeCompatibility: false, preferNativeWorld: true,
                    skaAnimations: idle, gbaInspectionLight: MeshPreviewLighting.SkaterKey, cancellationToken: token,
                    thps3SourceRead: entry.IsThps3Skater && observed is not null ? observed.ObserveOutfitInput : null);
                var scene = prepared.SharedScene;
                var unsupportedReason = prepared.UnsupportedReason;
                if (prepared.NativeWorldCandidate)
                {
                    (scene, unsupportedReason) = await PreparePlacedSceneAsync(prepared, entry, owner, inputs, token)
                        .ConfigureAwait(false);
                }
                var isPs2SkinRest = isDffModel && scene is not null &&
                                    DffPs2SkinSceneAdapter.CanCaptureRestThumbnail(scene);
                var isSkaterIdle = isDffModel && scene is not null && DffPs2SkinSceneAdapter.CanCaptureIdleThumbnail(scene);
                var admittedDff = !isDffModel || isSkaterIdle || isPs2SkinRest || idle is null &&
                    prepared.SourceDocument is { Skeletons.Count: 0, Animations.Count: 0 } &&
                    scene is { Skins.Count: 0, Animations.Count: 0 };
                if (scene is null || !admittedDff)
                {
                    result = Diagnostic(unsupportedReason is { } reason
                        ? DocumentText.Raw(reason)
                        : DocumentText.Resource("Models.Thumbnail.CompatibilityRequired"));
                }
                else if (posedRemix && (!prepared.HasShopIdle || scene.SourceFormat != XbxShopSkaterSceneAdapter.RemixFormat ||
                    scene.Animations is not [{ Name: "Ped_M_Idle1", DurationSeconds: >= RemixPortraitSeconds }]))
                {
                    result = Diagnostic(DocumentText.Resource("Models.Thumbnail.RemixPoseUnavailable"));
                }
                else
                {
                    var recipe = Recipe;
                    if (isDffModel)
                    {
                        recipe = isPs2SkinRest ? Ps2SkinRestRecipe : StaticDffRecipe;
                    }
                    if (isSkaterIdle)
                    {
                        recipe = Ps2SkaterIdleRecipe;
                    }
                    if (entry.Thps3SkaterId is { } skaterId)
                    {
                        recipe += ";outfit-v2=" + skaterId;
                    }
                    if (entry.IsPsx)
                    {
                        recipe = prepared.SourceDocument?.NativeSource switch
                        {
                            PsxNativeSource { File.Version: 3 } => PacketPsxRecipe,
                            PsxNativeSource { File.Version: 4 } => PacketPsxV4Recipe,
                            _ => StaticPsxRecipe
                        };
                    }
                    if (prepared.NativeWorldCandidate)
                    {
                        recipe = PlacedRecipe;
                    }
                    TryFramePortrait? framePortrait = isSkaterIdle || isPs2SkinRest ? DffPs2SkaterPortrait.TryFrame : null;
                    double? clipTime = isSkaterIdle ? DffPs2SkinSceneAdapter.SkaterIdleThumbnailSeconds : null;
                    if (prepared.HasShopIdle)
                    {
                        framePortrait = XbxShopSkaterPortrait.TryFrame;
                        clipTime = posedRemix ? RemixPortraitSeconds : 0;
                    }
                    if (prepared.HasPsxCharacterSelectPose)
                    {
                        recipe = PsxSkaterRecipe;
                        if (entry.PsxSkater is { } psxSkater)
                        {
                            var release = psxSkater.Game.ToString().ToLowerInvariant();
                            recipe = $"{release}-psx-select-v1;slot={psxSkater.SelectSlot};deck={psxSkater.DefaultDeckTexture};frame0";
                        }
                        clipTime = PsxSkaterSelectPose.SampleTimeSeconds;
                        framePortrait = PsxSkaterPortrait.TryFrame;
                    }
                    var nativeSource = prepared.SourceDocument?.NativeSource;
                    var isGbaMap = nativeSource is GbaLevelNativeSource or GbaDhjCourseNativeSource;
                    if (isGbaMap)
                    {
                        recipe = nativeSource is GbaDhjCourseNativeSource ? DhjCourseRecipe : GbaMapRecipe;
                    }
                    if (entry.IsNdsLevel) recipe = NdsMapRecipe;
                    var isThps3Rest = nativeSource is GbaThps3RiderNativeSource { Pro: null };
                    if (isThps3Rest)
                    {
                        recipe = Thps3RestRecipe;
                    }
                    if (prepared.GbaPortrait is { } head)
                    {
                        recipe = nativeSource switch
                        {
                            GbaThps3RiderNativeSource => "nmt-gba-thps3-pro-v1;frame0;portrait;nearest",
                            GbaThps4RiderNativeSource => "nmt-gba-thps4-pro-v1;frame0;portrait;nearest",
                            GbaS3DNativeSource => "nmt-gba-s3d-pro-v2;frame0;portrait;nearest",
                            GbaDhjRiderNativeSource => "nmt-gba-dhj-rider-v1;clip79;frame0;portrait;nearest",
                            _ => Thps2RosterRecipe
                        };
                        framePortrait = head.TryFrame;
                    }
                    if (nativeSource is NdsSkaterNativeSource { Portrait: { } dsPortrait })
                    {
                        recipe = "nmt-sk8land-ds-selection-66;frame0;portrait;nearest";
                        framePortrait = dsPortrait.TryFrame;
                    }
                    if (entry.N64SkaterId is { } outfitId)
                    {
                        framePortrait = new N64SkaterPortrait(outfitId).TryFrame;
                    }
                    var schedule = prepared.NativeWorldCandidate ? Rendering.DdmNativeSceneProgram.CreateSchedule(scene) : null;
                    var textures = prepared.NativeWorldCandidate ? Rendering.DdmNativeSceneProgram.CreateTextures(scene) : null;
                    if (prepared.NativeWorldCandidate)
                    {
                        recipe += ";textures:" + DdmNativeMaterial.TextureDigest(scene);
                    }
                    recipe += ";" + PortraitFraming.RecipeVersion;
                    ThumbnailCacheKey? key;
                    if (reference is null || observed is null)
                    {
                        // These companions are read from the qualified source outside the cache observer.
                        key = null;
                    }
                    else if (entry.IsNdsLevel)
                    {
                        key = _cache?.TryOpen(token) is null ? null :
                            await MeshThumbnailContentKey.ForNdsLevelAsync(entry.Source, reference, recipe, pixels, token)
                                .ConfigureAwait(false);
                    }
                    // These outfits use companions outside the observed source. Reuse the gallery tile for this scan.
                    else key = prepared.HasShopIdle || entry.NdsSkater is not null || n64Skater
                        ? null : observed.Complete(reference, recipe, pixels);
                    var colorDomain = prepared.NativeWorldCandidate ? NativeSceneColorDomain.DisplaySrgbOpaque : prepared.ColorDomain;
                    var front = prepared.FacesPositiveZ || isThps3Rest || n64Skater ? Vector3.UnitZ : -Vector3.UnitZ;
                    var request = CreateRequest(pixels, front, clipTime, framePortrait, isGbaMap || entry.DhjLevel is not null,
                        (nativeSource as GbaDhjCourseNativeSource)?.GalleryFrame, nativeSource as NdsLevelNativeSource,
                        colorDomain, prepared.NativeWorldCandidate, schedule?.Digest, textures?.Digest, prepared.DisplayBlends?.Digest,
                        prepared.NativeWorldCandidate ? DdmNativeSceneAdapter.Background(scene) : null, posedRemix);
                    nativePending = true;
                    DecodedImage image;
                    try
                    {
                        image = await _producer.GetAsync(key,
                            captureToken => AcquireAsync(scene, inputs, colorDomain, prepared.NativeWorldCandidate,
                                prepared.NativeWorldCandidate ? () => new Rendering.DdmNativeSceneRoute(scene) : prepared.InspectionDrawRoute(),
                                schedule, textures, prepared.DisplayBlends, captureToken),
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
                    var diagnostics = scene.Diagnostics.Select(static item => item.Message);
                    result = new ThumbnailContent(image, isPs2SkinRest
                        ? diagnostics.Append(DocumentText.Resource("Models.Thumbnail.RestWithoutIdle")) : diagnostics);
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
    /// <param name="colorDomain">Target required by the prepared scene's draw route.</param>
    /// <param name="sourceCoordinates">Whether composed placements retain the world presenter's source coordinate policy.</param>
    /// <param name="drawRouteFactory">Optional resource-free application shader factory retained without invocation.</param>
    /// <param name="schedule">Optional original transparent queue bound to the exact composition.</param>
    /// <param name="textures">Optional exact base/detail uses requiring authored filtering.</param>
    /// <param name="displayBlends">Materials whose source blend mode operates in display space.</param>
    /// <param name="token">Current native acquisition cancellation.</param>
    /// <returns>A native input owning the child lease; the outer root retains cleanup responsibility.</returns>
    private static async Task<NativeSceneInput> AcquireAsync(SharedModelDocument scene, MediaInputOwner inputs,
        NativeSceneColorDomain colorDomain, bool sourceCoordinates, Func<INativeSceneDrawRoute>? drawRouteFactory,
        NativeSceneDrawSchedule? schedule, NativeSceneTextureDeclarations? textures, NativeSceneDisplayBlends? displayBlends,
        CancellationToken token)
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
                        colorDomain, lease, schedule, NativeSceneDepthFormat.D24UnormS8, textures);
            }
            return new NativeSceneInput(scene, scene.DefaultSceneIndex, lease)
            {
                DrawRouteFactory = drawRouteFactory,
                ColorDomain = colorDomain,
                DisplayBlends = displayBlends
            };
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
    /// <param name="clipTime">Time in the selected original clip, or null for rest geometry.</param>
    /// <param name="framePortrait">Optional camera fitted to the selected character's source geometry.</param>
    /// <param name="levelOverview">Frames a level overview from above at an isometric angle.</param>
    /// <param name="courseOpening">Perspective thumbnail of the original polygon course's opening stretch.</param>
    /// <param name="ndsLevel">DS level whose solid collision surfaces can frame the park.</param>
    /// <param name="colorDomain">Target required by the prepared scene's draw route.</param>
    /// <param name="sourceDdm">Whether the source program requires integer D24.</param>
    /// <param name="scheduleDigest">The exact declared transparent queue identity.</param>
    /// <param name="textureDigest">The exact selected base/detail binding identity.</param>
    /// <param name="displayBlendsDigest">Identity of the materials using display-space blending.</param>
    /// <param name="background">Retained authored linear framebuffer clear, or the existing artwork background.</param>
    /// <param name="requireHeadFrame">Requires a camera fitted to the sampled skater head.</param>
    /// <returns>A square model-artwork request framed at the sampled pose.</returns>
    private static NativeSceneCaptureRequest CreateRequest(int pixels, Vector3 front, double? clipTime,
        TryFramePortrait? framePortrait, bool levelOverview, GbaDhjCourseGalleryFrame? courseOpening,
        NdsLevelNativeSource? ndsLevel, NativeSceneColorDomain colorDomain, bool sourceDdm,
        string? scheduleDigest, string? textureDigest, string? displayBlendsDigest, Vector3? background, bool requireHeadFrame)
    {
        CameraFrame? skaterFrame = null;
        var portrait = framePortrait is not null;
        var appearance = new NativeSceneAppearance(new CameraPose(new(0, 0, -5), Vector3.UnitZ, Vector3.UnitY),
            CameraLens.Orthographic(2, .01f, 100), background ?? new Vector3(portrait ? .15f : .04f),
            portrait ? MeshPreviewLighting.SkaterKey : Vector3.UnitY,
            portrait ? MeshPreviewLighting.KeyIntensity : 1, portrait ? MeshPreviewLighting.Fill : Vector3.One);
        return new NativeSceneCaptureRequest(pixels, pixels, appearance)
        {
            BackgroundAlpha = portrait || colorDomain == NativeSceneColorDomain.DisplaySrgbOpaque ? 1 : 0,
            IgnoreOutputAlpha = colorDomain == NativeSceneColorDomain.DisplaySrgbOpaque || displayBlendsDigest is not null,
            ColorDomain = colorDomain,
            DepthFormat = sourceDdm ? NativeSceneDepthFormat.D24UnormS8 : NativeSceneDepthFormat.D32Float,
            DrawScheduleDigest = scheduleDigest,
            ApplicationTextureDigest = textureDigest,
            DisplayBlendsDigest = displayBlendsDigest,
            ClipIndex = clipTime.HasValue ? 0 : null,
            TimeSeconds = clipTime.GetValueOrDefault(),
            LoopClip = false,
            MeasureBounds = ndsLevel?.ParkBounds is { } park ? (_, _) => park :
                framePortrait is not null ? (pose, token) =>
            {
                var bounds = ScenePoseBounds.Measure(pose, cancellationToken: token);
                if (bounds is not null)
                {
                    var framed = framePortrait(pose, bounds, 1f, out skaterFrame, token);
                    if (requireHeadFrame && !framed)
                    {
                        throw new InvalidDataException("The posed Remix skater has no frameable head surface.");
                    }
                }
                return bounds;
            }
            : null,
            FrameCamera = (bounds, aspect) =>
            {
                if (bounds is null)
                {
                    throw new InvalidDataException("The model has no frameable geometry.");
                }
                if (courseOpening is not null) return courseOpening.Create(bounds, aspect);
                if (levelOverview || ndsLevel is not null)
                {
                    return CameraFraming.Orthographic(bounds, Vector3.One, Vector3.UnitY, aspect, .01);
                }
                return skaterFrame ?? PortraitFraming.Create(bounds, front, Vector3.UnitY, aspect, .01, region: null,
                    orientation: portrait ? PortraitFramingOrientation.CharacterFacingRight : PortraitFramingOrientation.ObjectFrontLowerLeft);
            },
            Preparation = new NativeScenePreparationOptions(256 * Mebibyte, 16 * (int)Mebibyte, 256 * Mebibyte),
            // The PS2 skin route transforms source normals even in its rest pose. The renderer
            // allocates that workspace only for routes that use it.
            Limits = new NativeSceneLimits(256 * (ulong)Mebibyte, 512 * (ulong)Mebibyte, 32 * (ulong)Mebibyte,
                inspectionBytes: 0, presentedNormalBytes: 32 * Mebibyte, transmissionBytes: 0, multisampleColorBytes: 32 * (ulong)Mebibyte),
            MaximumTargetBytes = 32 * Mebibyte,
            MaximumReadbackBytes = 64 * Mebibyte
        };
    }

    /// <summary>Keeps unsupported artwork explicit and separate from successfully rendered pixels.</summary>
    /// <param name="message">Actual preparation or capability limitation.</param>
    /// <returns>Diagnostic-only content that the shared gallery can expose accessibly.</returns>
    private static ThumbnailContent Diagnostic(DocumentText message) => new(null, [message]);
}
