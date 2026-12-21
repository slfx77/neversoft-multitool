using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Nds;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Rendering;
using NeversoftMultitool.Core.Rendering.Level2d;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Documents;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Presentation;
using Slfx77.Multitool.Media.Images;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;
using Slfx77.Multitool.WinUI.Images;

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
    private const float PspPortraitSeconds = 0.5f;
    private const string Recipe = "nmt-ddm-native-preview-smoothing-materials-v1;static-prop-front:-Z;up:+Y;lower-left;transparent";
    private const string PlacedRecipe = "nmt-ddm-source-display-detail-authored-mips-sphere-queue-d24-background-trg-bank-v4;front:-Z;up:+Y;lower-left;opaque";
    private const string StaticDffRecipe = "nmt-dff-native-static-single-morph-inactive-gs-declared-sampler-observed-companions-v2;static-prop-front:-Z;up:+Y;lower-left;transparent";
    private const string Ps2SkinRestRecipe = "nmt-dff-ps2-skin-rest-gs-tex-d32-v3;portrait;studio;opaque";
    private const string Ps2SkaterIdleRecipe = "nmt-dff-ps2-skater-idle-0.8s-gs-tex-d32-v4;portrait;studio;opaque";
    private const string StaticPsxRecipe = "nmt-psx-v6-native-static-source-unlit-display-modulation-opaque-mask-v3;static-prop-front:-Z;up:+Y;lower-left;transparent";
    private const string PacketPsxRecipe = "nmt-psx-v3-native-static-source-unlit-packet-5bit-dither-nearest-opaque-mask-abr-v2;static-prop-front:-Z;up:+Y;lower-left;transparent";
    private const string PacketPsxV4Recipe = "nmt-psx-v4-native-static-packet-abr-v4;front:+Z;isometric;inspection-fill;transparent";
    private const string NgageLevelRecipe = "nmt-ngage-level-raster-v2;r-intensity;shade-gamma3;c4x16;retail-clut-key;polygon-quads;nclip;opaque-only;front:+Z;isometric;clear-or-transparent";
    private const string NgageOrderedLevelRecipe = "nmt-ngage-level-raster-v3;r-intensity;shade-gamma3;c4x16;retail-clut-key;polygon-quads;nclip;opaque-ordering;front:+Z;isometric;clear-or-transparent";
    private const string PsxSkaterRecipe = "nmt-psx-v4-skater-select-v1;frame0;portrait;studio;opaque";
    private const string Thps2RosterRecipe = "nmt-gba-thps2-roster-v1;frame0;outfit0;portrait";
    private const string GbaMapRecipe = "nmt-gba-map-v2;surface;default-overlays;isometric";
    private const string DhjCourseRecipe = "nmt-gba-dhj-course-v2;polygons;palette;nearest-repeat;opening-perspective";
    private const string NdsMapRecipe = "nmt-nds-level-v3;solid-collision-framing;isometric";
    private const string Thps3RestRecipe = "nmt-gba-thps3-native-parser-rest-first-body-deck-row0-choice0-prepared-page-declared-sampler-v4;rest-artwork-not-engine-idle;front:+Z;up:+Y;lower-left;transparent";
    private readonly ApplicationThumbnailCache? _cache;
    private NativeSceneThumbnailProducer _producer;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<MediaInputOwner> _pendingInputs = [];
    private volatile bool _stopping;
    private bool _disposed;

    private enum PspPortraitMode
    {
        SelectArtwork,
        Posed,
        Gallery
    }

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
        Produce(entry, pixels, PspPortraitMode.SelectArtwork, token);

    /// <summary>Prefers a posed portrait for a qualified PSP model when rendering a Models gallery tile.</summary>
    internal ThumbnailContent ProduceGallery(MeshFileEntry entry, int pixels, CancellationToken token) =>
        Produce(entry, pixels, PspPortraitMode.Gallery, token);

    /// <summary>Captures a PSP skater's head and shoulders from its original animation.</summary>
    internal ThumbnailContent ProducePosedPspPortrait(MeshFileEntry entry, int pixels, CancellationToken token) =>
        Produce(entry, pixels, PspPortraitMode.Posed, token);

    private ThumbnailContent Produce(MeshFileEntry entry, int pixels, PspPortraitMode portraitMode, CancellationToken token)
    {
        try { return ProduceAsync(entry, pixels, portraitMode, token).ConfigureAwait(false).GetAwaiter().GetResult(); }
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
    /// <param name="portraitMode">Selects original art, a strict posed PSP portrait, or the gallery's preference.</param>
    /// <param name="cancellationToken">Cancels queued and active work without interrupting retirement.</param>
    /// <returns>Fully owned pixels and retained diagnostics for this exact row.</returns>
    private async Task<ThumbnailContent> ProduceAsync(MeshFileEntry entry, int pixels, PspPortraitMode portraitMode,
        CancellationToken cancellationToken)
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
            var posedPsp = portraitMode == PspPortraitMode.Posed ||
                           portraitMode == PspPortraitMode.Gallery && entry.PspRemixPortrait is { ModelOwner: not null };
            if (posedPsp && entry.PspRemixPortrait is not { ModelOwner: not null })
            {
                return Diagnostic(DocumentText.Resource("Models.Thumbnail.PspPoseUnavailable"));
            }
            if (!posedPsp && entry.SelectArtworkId is not null)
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
            if (entry.GbcLevelSource is { } gbcLevel)
            {
                if (entry.SourceLifetime is not { } cartridgeOwner)
                {
                    return Diagnostic(DocumentText.Resource("Models.Thumbnail.SourceUnavailable"));
                }
                await using var lease = cartridgeOwner.AcquireLease();
                return new ThumbnailContent(GbcLevelThumbnail.Render(gbcLevel, pixels, token));
            }
            if (entry.DhjWiiCourse is { } course)
            {
                if (entry.SourceLifetime is not { } courseOwner)
                    return Diagnostic(DocumentText.Resource("Models.Thumbnail.SourceUnavailable"));
                await using var lease = courseOwner.AcquireLease();
                return course.MakeThumbnail(pixels, token) is { } artwork
                    ? new ThumbnailContent(artwork) : Diagnostic(DocumentText.Resource("Levels.Thumbnail.MissingParkArt"));
            }
            if (entry.IsPakWorldzone)
            {
                if (entry.SourceLifetime is not { } zoneOwner)
                {
                    return Diagnostic(DocumentText.Resource("Models.Thumbnail.SourceUnavailable"));
                }
                await using var lease = zoneOwner.AcquireLease();
                var scene = new Ps2WorldzoneNativeSource(entry.Source).Prepare(WorldzoneTimeOfDay.Day, 1f, token: token);
                if (scene.Draws.Count == 0)
                {
                    return Diagnostic(DocumentText.Resource("Levels.Thumbnail.MissingParkArt"));
                }
                var frame = ThawWorldzoneRasterizer.Render(scene, Math.Max(16, pixels), -90f, 30f, token);
                if (frame.MissingTextureDraws == scene.Draws.Count)
                {
                    return Diagnostic(DocumentText.Resource("Levels.Thumbnail.MissingParkArt"));
                }
                var image = new DecodedImage(frame.Width, frame.Height, frame.ReadDisplay());
                return new ThumbnailContent(ImageThumbnailFitter.Fit(image, pixels, token));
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
            // A PS1 level file without menu artwork gets an overview drawn from its own geometry.
            var psxLevel = entry.IsPsx && entry.IsLevelContent && !entry.IsAnimatableCharacter;
            // A PS1 character other than a skater is pictured at rest.
            var staticPsxCandidate = entry.IsPsx && (!entry.IsAnimatableCharacter || PsxCharacterPreview.IsCandidate(entry));
            var gbaCandidate = entry.IsGbaLevel || entry.IsHandheldMorphCharacter && !entry.IsLevelContent;
            var isDffModel = entry.IsRwDff || entry.IsThps3Skater;
            var n64Skater = entry.N64SkaterId is not null;
            var isNativePark = entry.IsNativeXboxOrPs3Park;
            if (!entry.IsShopSkater && entry.NdsSkater is null && !n64Skater && !isDffModel && !staticPsxCandidate &&
                !PsxSkaterPreview.IsCandidate(entry) && !gbaCandidate && !entry.IsNdsLevel && entry.DhjLevel is null &&
                entry.DhjHandsetRider is null && !isNativePark &&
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
                // Console parks resolve resources from the concrete source and exact package entry.
                using var observed = posedPsp || entry.IsZodiacRider || entry.DhjHandsetRider is not null || isNativePark
                    ? null : new MeshThumbnailIdentitySource(entry.Source, token);
                var reference = observed is not null && entry.DhjLevel is null ? GetReference(entry, owner) : null;
                var idleSource = entry.IsRwDff
                    ? Thps3SkaterIdleSource.Resolve(entry.Source, entry.Thps3IdleSource, token)
                    : null;
                IReadOnlyList<(string Name, SkaAnimation Animation)>? idle = idleSource is null || observed is null ? null :
                    [(Thps3SkaterIdleSource.ClipName, SkaFile.Parse(observed.ReadAnimation(idleSource)))];
                var prepared = entry.IsZodiacRider
                    ? MeshNativePreviewPreparation.PrepareZodiacThumbnail(entry, token)
                    : MeshConverterTabFileConverter.PreparePreview(entry,
                        includeLevelObjects: false, includeCollisionOverlay: false, preferNative: true,
                        preparationSource: entry.IsNdsLevel || n64Skater ? entry.Source : observed,
                        encodeCompatibility: false, preferNativeWorld: true,
                        skaAnimations: idle, gbaInspectionLight: MeshPreviewLighting.SkaterKey, cancellationToken: token,
                        thps3SourceRead: entry.IsThps3Skater && observed is not null ? observed.ObserveOutfitInput : null,
                        // A tile is one picture: pulsing colours and scrolling textures show as stored.
                        stillFrame: true);
                var scene = prepared.SharedScene;
                var unsupportedReason = prepared.UnsupportedReason;
                if (prepared.NativeWorldCandidate)
                {
                    (scene, unsupportedReason) = await MeshBrowserThumbnailCapture.PreparePlacedSceneAsync(
                            prepared, entry, owner, inputs, token)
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
                else if (posedPsp && (scene.SourceFormat is not (XbxShopSkaterSceneAdapter.RemixFormat or XbxShopSkaterSceneAdapter.P8PspFormat) ||
                    scene.Animations is not [{ DurationSeconds: >= PspPortraitSeconds }]))
                {
                    result = Diagnostic(DocumentText.Resource("Models.Thumbnail.PspPoseUnavailable"));
                }
                else
                {
                    var recipe = scene.SourceFormat == P8SkinSceneAdapter.XenFormat ? Recipe + ";p8-xen-strict-alpha" : Recipe;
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
                        if (prepared.IsNgageLevel)
                        {
                            // A registered N-Gage level region draws through its own route (NgageLevelPreview).
                            recipe = prepared.HasNgageOrdering ? NgageOrderedLevelRecipe : NgageLevelRecipe;
                        }
                    }
                    if (prepared.NativeWorldCandidate)
                    {
                        recipe = PlacedRecipe;
                    }
                    MeshBrowserThumbnailCapture.TryFramePortrait? framePortrait = isSkaterIdle || isPs2SkinRest
                        ? DffPs2SkaterPortrait.TryFrame : null;
                    double? clipTime = isSkaterIdle ? DffPs2SkinSceneAdapter.SkaterIdleThumbnailSeconds : null;
                    if (prepared.HasShopIdle)
                    {
                        framePortrait = XbxShopSkaterPortrait.TryFrame;
                        clipTime = posedPsp ? PspPortraitSeconds : 0;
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
                    if (prepared.HasPsxRestCharacter)
                    {
                        var figure = prepared.HasPsxFigure ? new PsxFigurePortrait(prepared) : null;
                        recipe = PsxThumbnailRecipe.ForStillCharacter(prepared, figure);
                        framePortrait = figure is null ? null : figure.TryFrame;
                        clipTime = prepared.HasPsxRestPose ? 0 : null;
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
                    var textures = prepared.NativeWorldCandidate
                        ? Rendering.DdmNativeSceneProgram.CreateTextures(scene)
                        : prepared.ApplicationTextures;
                    if (prepared.NativeWorldCandidate)
                    {
                        recipe += ";textures:" + DdmNativeMaterial.TextureDigest(scene);
                    }
                    var openingParkCamera = prepared.OpeningParkCamera;
                    if (openingParkCamera is not null)
                    {
                        recipe += ";training-restart-v3";
                    }
                    if (nativeSource is PsxNativeSource { EngineProfile: var engine })
                    {
                        // The disc's executable changes the picture and is read outside the observed source.
                        recipe += $";psx-engine:gate={engine.WibbleSineGate},light={engine.HasDefaultItemLight}";
                        if (engine.SpriteExpansion is { } sprites)
                        {
                            // The executable's sprite constants admit the build's sprite meshes.
                            recipe += $",sprite={sprites.R11}/{sprites.RowZeroNumerator}/{sprites.RowZeroDenominator}";
                        }
                        if (prepared.PsxOrdering?.Table is { } table)
                        {
                            // A level painted in its ordering table's order depends on the executable's rule as well.
                            recipe += $",ordering={table.ThirdSlot}/{table.ClampsNegativeDepth}/{table.ItemBiasBytes}";
                        }
                    }
                    recipe += PsxThumbnailRecipe.SourceSuffix(prepared, entry.FileName) + ";" + NativeSceneThumbnailStyle.RecipeVersion;
                    ThumbnailCacheKey? key;
                    if (reference is null || observed is null || prepared.ApplicationTextures is not null)
                    {
                        // Companion textures can be read outside the source cache observer.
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
                    Task<DecodedImage> Capture(Vector3? background) => _producer.GetAsync(key,
                        captureToken => MeshBrowserThumbnailCapture.AcquireAsync(scene, inputs, colorDomain, prepared.NativeWorldCandidate,
                            prepared.NativeWorldCandidate ? () => new Rendering.DdmNativeSceneRoute(scene) : prepared.InspectionDrawRoute(),
                            schedule, textures, prepared.DisplayBlends, captureToken),
                        MeshBrowserThumbnailCapture.CreateRequest(pixels, front, clipTime, framePortrait,
                            isGbaMap || entry.DhjLevel is not null || isNativePark || psxLevel,
                            (nativeSource as GbaDhjCourseNativeSource)?.GalleryFrame, nativeSource as NdsLevelNativeSource,
                            colorDomain, prepared.NativeWorldCandidate, schedule?.Digest, textures?.Digest, prepared.DisplayBlends?.Digest,
                            background, posedPsp, openingParkCamera),
                        token);
                    nativePending = true;
                    DecodedImage image;
                    try
                    {
                        // A blending PS1 scene and a PS1 figure are drawn opaque, and a PS1 prop super when it blends; two
                        // captures give the tile a transparent background.
                        image = prepared.MatteStillPictures && !prepared.NativeWorldCandidate &&
                                (prepared.HasPsxFigure || prepared.HasPsxRestCharacter && prepared.DisplayBlends is not null ||
                                 framePortrait is null && colorDomain == NativeSceneColorDomain.DisplaySrgbOpaque)
                            ? await MeshBrowserThumbnailCapture.CaptureMatteAsync(background => Capture(background)).ConfigureAwait(false)
                            : await Capture(prepared.NativeWorldCandidate ? DdmNativeSceneAdapter.Background(scene) : null)
                                .ConfigureAwait(false);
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
                if (portraitMode == PspPortraitMode.Gallery && posedPsp && result.Image is null)
                {
                    // A normal native capability decline can still display the original card.
                    // Cancellation and processing or retirement failures follow the existing error path.
                    token.ThrowIfCancellationRequested();
                    result = new ThumbnailContent(SkaterSelectArtwork.Read(entry, pixels, token), result.Diagnostics);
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

    /// <summary>Removes only successfully retired roots and closes admission after an observable cleanup failure.</summary>
    /// <param name="inputs">The exact root whose capture has retired or whose preparation never reached native code.</param>
    private async Task ReleaseInputAsync(MediaInputOwner inputs)
    {
        try { await inputs.DisposeAsync().ConfigureAwait(false); }
        catch { _stopping = true; throw; }
        _pendingInputs.Remove(inputs);
    }

    /// <summary>Keeps unsupported artwork explicit and separate from successfully rendered pixels.</summary>
    /// <param name="message">Actual preparation or capability limitation.</param>
    /// <returns>Diagnostic-only content that the shared gallery can expose accessibly.</returns>
    private static ThumbnailContent Diagnostic(DocumentText message) => new(null, [message]);
}
