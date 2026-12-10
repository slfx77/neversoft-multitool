// SPDX-License-Identifier: 0BSD

using Slfx77.Multitool.Core.Media;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Presentation;
using Slfx77.Multitool.Media.Processes;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool;

/// <summary>Retains one admitted immutable native model and its exact original source across an independent PNG action.</summary>
/// <remarks>
///     The document owns its encoded image, material and geometry data; this source never borrows prepared viewport
///     pixels. Keep its root open throughout all captures, then retire the native capture owner before disposing
///     this source. Per-view native inputs hold nonfinal references; the final root retains failed source cleanup
///     for an explicit retry. Capture admission and final retirement are serialized by the existing export action.
/// </remarks>
internal sealed class MeshNativePngCaptureSource : IAsyncDisposable
{
    private readonly MediaInputOwner _inputs;

    /// <summary>Validates immutable capture facts before acquiring one exact original source lease.</summary>
    /// <param name="document">The already admitted scene owning its source arrays and encoded images.</param>
    /// <param name="state">Immutable state copied from the exact acknowledged rigid native presentation and surface clock.</param>
    /// <param name="name">The output name captured before any picker or asynchronous work.</param>
    /// <param name="acquireSourceLease">Synchronously acquires the already selected original source, without rebinding.</param>
    /// <param name="drawRouteFactory">Optional resource-free factory creating a fresh draw-route owner for each native capture.</param>
    /// <param name="useSourceCoordinates">Whether placement and camera values retain the native world's exact source coordinate domain.</param>
    /// <param name="colorDomain">The retained source blend/output domain.</param>
    /// <param name="drawSchedule">Optional authored transparent ordering bound to the same document.</param>
    /// <param name="depthFormat">The source depth format used by color and inspection.</param>
    /// <param name="applicationTextures">Selected original image/sampler uses prepared before native acquisition.</param>
    /// <param name="animationSource">The exact original DFF/SKA document when capturing one admitted animated pose.</param>
    /// <param name="preparedPreview">The prepared preview supplies display blending, optional course bounds and the admitted roster pose.</param>
    /// <exception cref="ArgumentNullException">The document, captured state or source factory is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The scene ordinal is outside the document.</exception>
    /// <exception cref="ArgumentException">The captured name is blank, or the state selects unsupported animation.</exception>
    /// <exception cref="InvalidOperationException">The source factory returns no lease or its scan is incomplete.</exception>
    /// <exception cref="ObjectDisposedException">The original source has begun retirement.</exception>
    /// <exception cref="OperationCanceledException">Source replacement wins before source acquisition.</exception>
    internal MeshNativePngCaptureSource(SharedModelDocument document, SceneCaptureState state, string name,
        Func<MediaInputLease> acquireSourceLease, Func<INativeSceneDrawRoute>? drawRouteFactory = null,
        bool useSourceCoordinates = false, NativeSceneColorDomain colorDomain = NativeSceneColorDomain.LinearLightSrgb,
        NativeSceneDrawSchedule? drawSchedule = null, NativeSceneDepthFormat depthFormat = NativeSceneDepthFormat.D32Float,
        NativeSceneTextureDeclarations? applicationTextures = null,
        ModelDocument? animationSource = null, MeshPreviewResult? preparedPreview = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(acquireSourceLease);
        if ((uint)state.SceneIndex >= (uint)document.Scenes.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(state));
        }
        if (!PsxNativeColourPulse.CanCapture(document, state) &&
            !DffSkaAnimationAdmission.CanCapture(animationSource, document, state) &&
            preparedPreview?.CanCaptureRosterPose(document, state) != true)
        {
            throw new ArgumentException("This animation state cannot be captured with the selected native model.", nameof(state));
        }

        Document = document;
        State = state;
        Name = name;
        DrawRouteFactory = drawRouteFactory;
        UsesSourceCoordinates = useSourceCoordinates;
        ColorDomain = colorDomain;
        DrawSchedule = drawSchedule;
        DepthFormat = depthFormat;
        ApplicationTextures = applicationTextures ??
            (ReferenceEquals(document, preparedPreview?.SharedScene) ? preparedPreview?.ApplicationTextures : null);
        DisplayBlends = preparedPreview?.DisplayBlends;
        CollisionOverlay = ReferenceEquals(document, preparedPreview?.SharedScene) ? preparedPreview?.CollisionOverlay : null;
        // Only an opaque capture needs the matte; a transparent one already carries its coverage.
        MatteStillPictures = preparedPreview is { MatteStillPictures: true } && !useSourceCoordinates &&
            ReferenceEquals(document, preparedPreview.SharedScene) &&
            (colorDomain == NativeSceneColorDomain.DisplaySrgbOpaque || preparedPreview.DisplayBlends is not null);
        OpaqueBackground = preparedPreview is { Backdrop: not null } && ReferenceEquals(document, preparedPreview.SharedScene);
        ParkFocus = preparedPreview?.ParkFocus;
        Project8Park = preparedPreview?.Project8Park;
        OpeningParkCamera = preparedPreview?.OpeningParkCamera;
        HasPsxCharacterSelectPose = preparedPreview is { HasPsxCharacterSelectPose: true } && preparedPreview.CanCaptureRosterPose(document, state);
        HasPsxRestCharacter = preparedPreview is { HasPsxRestCharacter: true } && ReferenceEquals(document, preparedPreview.SharedScene);
        DefaultAzimuth = HasPsxRestCharacter && preparedPreview is { PsxPropShowsOnlyItsBack: true }
            ? PsxPropFront.BackAzimuth : null;
        _inputs = new MediaInputOwner(acquireSourceLease() ??
            throw new InvalidOperationException("The original PNG capture source supplied no lease."));
    }

    /// <summary>Gets the exact immutable document retained independently of the preview request.</summary>
    internal SharedModelDocument Document { get; }

    /// <summary>Gets the exact immutable route factory retained without invoking it or acquiring graphics resources.</summary>
    internal Func<INativeSceneDrawRoute>? DrawRouteFactory { get; }

    /// <summary>Gets whether capture and framing preserve exact world coordinates, including unknown physical units.</summary>
    internal bool UsesSourceCoordinates { get; }

    /// <summary>Gets the exact color and blend domain.</summary>
    internal NativeSceneColorDomain ColorDomain { get; }
    /// <summary>Gets the immutable authored transparent queue.</summary>
    internal NativeSceneDrawSchedule? DrawSchedule { get; }
    /// <summary>Gets the exact depth target format.</summary>
    internal NativeSceneDepthFormat DepthFormat { get; }
    /// <summary>Gets source-bound base/detail texture uses without native resources.</summary>
    internal NativeSceneTextureDeclarations? ApplicationTextures { get; }
    internal NativeSceneDisplayBlends? DisplayBlends { get; }
    internal NativeSceneCollisionOverlay? CollisionOverlay { get; }

    /// <summary>Gets whether a PNG of this display-space scene recovers a transparent background from two opaque captures.</summary>
    internal bool MatteStillPictures { get; }
    /// <summary>Gets whether the picture is opaque on the colour its PS1 level clears the frame to.</summary>
    internal bool OpaqueBackground { get; }
    /// <summary>Gets the original park subject used to frame each requested capture angle.</summary>
    internal Bounds3? ParkFocus { get; }
    internal PspProject8ParkFocus? Project8Park { get; }
    internal CameraFrame? OpeningParkCamera { get; }
    internal bool HasPsxCharacterSelectPose { get; }

    /// <summary>Gets whether this is a PlayStation character pictured at rest, whose materials keep their packet gain.</summary>
    internal bool HasPsxRestCharacter { get; }

    /// <summary>
    ///     Gets the orbit angle a picture takes when none is asked for, or null for the usual front: a PlayStation prop
    ///     whose faces show only from behind is pictured from there.
    /// </summary>
    internal float? DefaultAzimuth { get; }
    /// <summary>Original cartridge face points measured on the captured full-body pose.</summary>
    internal GbaSkaterPortrait? GbaPortrait { get; init; }
    internal NdsSkaterPortrait? NdsPortrait { get; init; }

    /// <summary>Gets immutable acknowledged lighting and scene identity; no native pixels or resources are borrowed.</summary>
    internal SceneCaptureState State { get; }

    /// <summary>Places the command's studio light relative to each requested camera on a PS2 skater.</summary>
    internal bool LightFromCamera { get; init; }

    /// <summary>Gets the original presented scene ordinal retained for every fresh native input.</summary>
    internal int SceneIndex => State.SceneIndex;

    /// <summary>Gets the captured output name, unaffected by later selection, language or source changes.</summary>
    internal string Name { get; }

    /// <summary>Creates a fresh single-use native input with an independent lease on the same original source.</summary>
    /// <param name="token">The independent export token; later browsing cancellation is not linked.</param>
    /// <returns>An input retaining the captured coordinate policy and transferring its lease only after validation succeeds.</returns>
    /// <exception cref="ObjectDisposedException">Final capture-source retirement has begun.</exception>
    /// <exception cref="OperationCanceledException">The export was canceled before admission.</exception>
    /// <exception cref="AggregateException">Input construction and release both fail; the original failure retains the failed lease.</exception>
    /// <remarks>No decoding, document copying, route-factory invocation or native allocation occurs here. The caller must drain all native
    /// inputs before releasing this root; fresh inputs never reacquire a canceled browsing source.</remarks>
    internal async Task<NativeSceneInput> AcquireAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var lease = _inputs.AcquireLease();
        try
        {
            if (UsesSourceCoordinates)
            {
                return DrawRouteFactory is { } factory
                    ? NativeSceneInput.CreateInSourceCoordinates(Document, factory, SceneIndex, ColorDomain, lease, DrawSchedule, DepthFormat, ApplicationTextures)
                    : NativeSceneInput.CreateInSourceCoordinates(Document, SceneIndex, lease);
            }
            return new NativeSceneInput(Document, SceneIndex, lease)
            {
                DrawRouteFactory = DrawRouteFactory,
                ColorDomain = ColorDomain,
                DrawSchedule = DrawSchedule,
                DepthFormat = DepthFormat,
                ApplicationTextures = ApplicationTextures,
                DisplayBlends = DisplayBlends,
                CollisionOverlay = CollisionOverlay
            };
        }
        catch (Exception failure)
        {
            try
            {
                await lease.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception cleanup)
            {
                failure.Data[StreamingMediaProcess.RetirementDataKey] = lease;
                throw new AggregateException("Native PNG input preparation and source release failed.", failure, cleanup);
            }
            throw;
        }
    }

    /// <summary>Closes per-view admission and retires the exact original source after all native readers drain.</summary>
    /// <returns>The existing ordered release attempt; failed final source cleanup remains retryable on this root.</returns>
    /// <remarks>The owning export action retires its NativeSceneCapture first. Do not release this root while a
    /// capture input is active; an outstanding final lease would then own actual retirement and its retries.</remarks>
    public ValueTask DisposeAsync() => _inputs.DisposeAsync();
}
