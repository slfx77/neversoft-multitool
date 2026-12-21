using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Nds;
using NeversoftMultitool.Core.Rendering;
using Slfx77.Multitool.Core.Presentation;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;

namespace NeversoftMultitool;

/// <summary>One owned preparation result published only by its current preview request.</summary>
/// <param name="GlbBytes">Compatibility-renderer payload, or null when no geometry was produced.</param>
/// <param name="Triangles">The original conversion's triangle count.</param>
/// <param name="VisibilityGroups">Source-authored visibility options in their original order.</param>
/// <param name="Error">An explicit conversion diagnostic for an empty result.</param>
/// <param name="Description">The current result's display summary.</param>
internal sealed record MeshPreviewResult(byte[]? GlbBytes, int Triangles,
    IReadOnlyList<ModelVisibilityGroup>? VisibilityGroups, string? Error, string Description)
{
    /// <summary>Owned normalized arrays admitted for native preview, including supported source animation, without encoding a GLB.</summary>
    public Slfx77.Multitool.Core.Models.ModelDocument? SharedScene { get; init; }

    /// <summary>Gets an optional resource-free factory creating a fresh native draw-route owner for the exact shared scene.</summary>
    /// <remarks>Preview and independent captures retain this delegate without invoking it before native preparation.</remarks>
    public Func<INativeSceneDrawRoute>? DrawRouteFactory { get; init; }

    /// <summary>Original texture bindings required by the application draw route for this scene.</summary>
    internal NativeSceneTextureDeclarations? ApplicationTextures { get; init; }

    /// <summary>The same output color domain used by the native preview and its independent captures.</summary>
    public NativeSceneColorDomain ColorDomain { get; init; }

    /// <summary>A display-space scene whose still pictures get a transparent background from two opaque captures.</summary>
    internal bool MatteStillPictures { get; init; }

    /// <summary>Identifies a skater paired with its verified PlayStation character-select clip.</summary>
    public bool HasPsxCharacterSelectPose { get; init; }

    internal bool HasShopIdle => SharedScene is { } scene && XbxShopSkaterSceneAdapter.UsesNativeRoute(scene);
    /// <summary>
    ///     Identifies a PlayStation character pictured still: in the pose its parts are stored in, or at the first frame
    ///     of the clip it stands in (<see cref="HasPsxRestPose" />).
    /// </summary>
    internal bool HasPsxRestCharacter { get; init; }

    /// <summary>
    ///     A still PlayStation character that is a figure, pictured like a portrait; any other, such as a turret, is
    ///     pictured like a static prop (<see cref="PsxCharacterSubject.IsFigure" />).
    /// </summary>
    internal bool HasPsxFigure { get; init; }

    /// <summary>
    ///     A still PlayStation prop whose faces all show only from behind, so it is pictured from negative Z
    ///     (<see cref="PsxPropFront.ShowsOnlyItsBack" />).
    /// </summary>
    internal bool PsxPropShowsOnlyItsBack { get; init; }

    /// <summary>
    ///     A PlayStation skater pictured still because it has no character-select clip of its own (THPS1's January
    ///     prototype). Its file stands it facing negative Z, toes toward -Z, which the import turns to positive Z.
    /// </summary>
    internal bool HasPsxRestSkater { get; init; }

    /// <summary>A PlayStation figure or skater playing a clip chosen in the Animations panel.</summary>
    internal bool HasPsxAnimatedCharacter { get; init; }

    /// <summary>Whether the clip plays once and holds its end, as the source family's end-of-clip policy says.</summary>
    internal bool PlaysClipOnce { get; init; }

    /// <summary>The parts the native picture leaves out, by name, shown beside it; empty when everything is drawn.</summary>
    internal IReadOnlyList<string> NotDrawn { get; init; } = [];

    /// <summary>
    ///     The framebuffer clear a PS1 level names (<see cref="PsxSceneSky.Backdrop" />), as linear RGB, or null; its still
    ///     pictures are opaque on it, as the game's frame is.
    /// </summary>
    internal System.Numerics.Vector3? Backdrop { get; init; }

    /// <summary>
    ///     The ordering-table records a PS1 level or park is painted by, or null when depth decides; the browser's
    ///     inspection route draws with them as the viewer's route does.
    /// </summary>
    internal PsxSceneOrdering? PsxOrdering { get; init; }

    /// <summary>Whether the prepared level uses Shared's PS1 packet route.</summary>
    internal bool UsesSharedPsxPackets => PsxPacketDrawRouteFactory is not null;

    /// <summary>Whether this is an interactive level using the original packet colors and ordering.</summary>
    internal bool IsLivePsxLevel { get; init; }

    /// <summary>Visible scenery bounds for the interactive level's first view.</summary>
    internal PsxLevelOpeningFraming? PsxLevelFraming { get; init; }

    /// <summary>Optional derived collision lines for an explicitly requested native capture.</summary>
    internal NativeSceneCollisionOverlay? CollisionOverlay { get; init; }

    /// <summary>
    ///     A registered N-Gage level region drawn through its own route (<see cref="NgageLevelPreview" />); the browser
    ///     draws it with that route too, without the PS1 inspection fill.
    /// </summary>
    internal bool IsNgageLevel { get; init; }
    internal bool HasNgageOrdering { get; init; }

    /// <summary>A still PlayStation character posed by the one clip it stands in, sampled at its start.</summary>
    internal bool HasPsxRestPose => HasPsxRestCharacter && SharedScene is { Animations.Count: 1 };

    internal bool HasRosterPose => HasPsxCharacterSelectPose || HasShopIdle;
    internal bool HasNdsSelectionAnimation => SourceDocument?.NativeSource is NdsSkaterNativeSource { SelectionClip: not null };

    internal bool CanCaptureRosterPose(Slfx77.Multitool.Core.Models.ModelDocument scene, SceneCaptureState state) =>
        (HasRosterPose || HasNdsSelectionAnimation || HasPsxRestPose) && ReferenceEquals(SharedScene, scene) &&
        state.AnimationLayers is not { Count: > 0 } && state.ClipIndex is { } index &&
        (uint)index < (uint)scene.Animations.Count &&
        (scene.SourceFormat == XbxShopSkaterSceneAdapter.P8PspFormat || index == 0 && scene.Animations.Count == 1) &&
        scene.Animations[index].DurationSeconds is { } duration && state.ClipTimeSeconds >= 0 && state.ClipTimeSeconds <= duration;

    /// <summary>Opening full-body orientation sampled on the Models worker for this skater's original clip.</summary>
    public Slfx77.Multitool.Core.Presentation.CameraPose? OpeningSkaterCamera { get; init; }

    /// <summary>Opening subject bounds for a posed skater whose board is animated away from the body.</summary>
    public Slfx77.Multitool.Core.Presentation.Bounds3? OpeningSkaterBounds { get; init; }

    /// <summary>World-space course bounds derived from an original park script during preview preparation.</summary>
    internal Bounds3? ParkFocus { get; init; }
    internal PspProject8ParkFocus? Project8Park { get; init; }
    internal CameraFrame? OpeningParkCamera => (SourceDocument?.NativeSource as XbxSceneNativeSource)?.OpeningParkCamera;

    /// <summary>Materials that blend over an opaque background in display space.</summary>
    public NativeSceneDisplayBlends? DisplayBlends { get; init; }

    /// <summary>Owned original parser output retained only when compatibility or capture may need a lazy GLB.</summary>
    public ModelDocument? SourceDocument { get; init; }

    /// <summary>Rebuilds preview-only additions for compatibility under the current source lease.</summary>
    internal Func<CancellationToken, ModelDocument>? ReadCompatibilityDocument { get; init; }

    internal GbaSkaterPortrait? GbaPortrait => GbaSkaterPortrait.FromSource(SourceDocument?.NativeSource);
    internal NdsSkaterPortrait? NdsPortrait => (SourceDocument?.NativeSource as NdsSkaterNativeSource)?.Portrait;

    /// <summary>
    ///     These skater and PS1 model adapters present their front along positive Z, except a PS1 prop that shows only
    ///     from behind.
    /// </summary>
    public bool FacesPositiveZ => HasShopIdle || HasPsxRestSkater ||
        SourceDocument?.NativeSource is GbaModelNativeSource ||
        (SourceDocument?.NativeSource is PsxNativeSource { File.Version: 4 } && !PsxPropShowsOnlyItsBack) ||
        SharedScene is { } scene && DffPs2SkinSceneAdapter.UsesNativeRoute(scene);

    /// <summary>Adds a display-only fill to prelit v4 artwork in the browser.</summary>
    public Func<INativeSceneDrawRoute>? InspectionDrawRoute(ScenePs1GpuViewerSettings? viewerSettings = null) =>
        PsxPacketDrawRouteFactory?.Invoke(viewerSettings,
            !IsLivePsxLevel && SourceDocument?.NativeSource is PsxNativeSource { File.Version: 4 }) ??
        (!IsNgageLevel && !HasPsxCharacterSelectPose && !HasPsxRestCharacter && !HasPsxAnimatedCharacter &&
        SourceDocument?.NativeSource is PsxNativeSource { File.Version: 4 } && SharedScene is { } scene
            ? () => new Rendering.PsxV6StaticSceneRoute(scene, 4, inspectionFill: true, ordering: PsxOrdering)
            : DrawRouteFactory);

    internal Func<ScenePs1GpuViewerSettings?, bool, Func<INativeSceneDrawRoute>>? PsxPacketDrawRouteFactory { get; init; }

    /// <summary>Requests placed-DDM capability admission before lazily encoding a compatibility preview.</summary>
    public bool NativeWorldCandidate { get; init; }

    /// <summary>Original PS2 frame data prepared for the native Levels renderer.</summary>
    internal Ps2LevelPreviewSource? Ps2Level { get; init; }

    /// <summary>The explicit capability reason for keeping the compatibility renderer.</summary>
    public string? UnsupportedReason { get; init; }

    /// <summary>Why the native PS2 level view did not take this Levels row; shown with the other reasons.</summary>
    internal MeshPreviewDecline NativeDecline { get; init; }

    /// <summary>The reader's message or the BSP route's reason that goes with <see cref="NativeDecline" />.</summary>
    internal string? NativeDeclineDetail { get; init; }
}
