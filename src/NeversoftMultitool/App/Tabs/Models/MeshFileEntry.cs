using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Collision;
using NeversoftMultitool.Core.Formats.Gbc;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Nds;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Script;
using NeversoftMultitool.Core.Rendering.Level2d;

namespace NeversoftMultitool;

public class MeshFileEntry : BaseFileEntry
{
    private bool _isChecked;
    private int _triangleCount;
    private XbxSkeletonSelection? _xbxSkeletonSelection;

    public required string FileName { get; init; }
    public required string FilePath { get; init; }
    public required string Format { get; init; }
    public required int ObjectCount { get; init; }
    public required int MeshCount { get; init; }

    // Read bytes + resolve companions uniformly — filesystem or archive-backed.
    // Converter goes through this instead of opening FilePath directly.
    public required AssetSource Source { get; init; }

    /// <summary>The matching idle clip in the sibling PRE retained by this archive scan.</summary>
    internal AssetSource? Thps3IdleSource { get; set; }

    /// <summary>A named roster selection within the original profile script held by Source.</summary>
    internal string? Thps3SkaterId { get; init; }

    /// <summary>The original PlayStation player-select record naming this outfit and animation.</summary>
    internal ThpsPsxRoster.Entry? PsxSkater { get; set; }

    /// <summary>The display name authored in the biography for this original Spider-Man model.</summary>
    internal PsxSpiderManCharacterBio.Entry? PsxCharacterBio { get; set; }

    /// <summary>The matching single-player park in the original THPS PlayStation level menu.</summary>
    internal ThpsPsxLevelCatalog.Entry? ThpsPsxLevel { get; set; }
    internal AssetSource? ThpsPsxMenuArtwork { get; set; }

    /// <summary>The in-game name the disc executable's level table gives this geometry file; it only labels the row.</summary>
    internal PsxLevelName? PsxLevelName { get; set; }

    /// <summary>The original THPS3 PS2 menu entry over this exact loose or archive world.</summary>
    internal Thps3Ps2ParkCatalog.Park? Thps3Ps2Park { get; set; }
    internal AssetSource? Thps3Ps2LoadingArtwork { get; set; }
    internal bool IsThps3Ps2ParkComponent { get; set; }

    /// <summary>The THPS4 Windows park whose manifest resolves to this row's original main scene.</summary>
    internal Thps4PcParkCatalog.Park? Thps4PcPark { get; set; }
    internal AssetSource? Thps4PcLoadingArtwork { get; set; }
    internal bool IsThps4PcParkComponent { get; set; }

    /// <summary>The original Underground PS2 manifest row and its loading image from the same source.</summary>
    internal ThugPs2ParkCatalog.Park? ThugPs2Park { get; set; }
    internal bool IsThugPs2ParkComponent { get; set; }

    /// <summary>The authored THUG2 Xbox or Windows park whose actual scene remains this row's source.</summary>
    internal IThug2XbxPark? Thug2XbxPark { get; set; }
    internal bool IsThug2XbxParkComponent { get; set; }

    /// <summary>The original Remix menu record naming this main scene; mesh counts are deferred until opening.</summary>
    internal PspRemixParkCatalog.Park? PspRemixPark { get; set; }
    internal bool IsPspRemixParkComponent { get; init; }
    private bool HasDeferredMeshCounts => PspRemixPark is not null || IsPspRemixParkComponent ||
                                          SelectArtworkId is not null || NdsSkater is not null || IsZodiacRider ||
                                          DhjLevel is not null || DhjHandsetRider is not null || DhjWiiCourse is not null;

    /// <summary>An original 2D frontend select image, independent of skinned model and rig admission.</summary>
    internal PspRemixSkaterPortraits.Actor? PspRemixPortrait { get; init; }

    internal GbcSkaterCards.Actor? GbcSelectCard { get; init; }
    internal J2meRiderRows.Selection? J2meRider { get; init; }
    internal bool IsJ2meRider => J2meRider is not null;
    internal string? SelectArtworkId => GbcSelectCard?.Id ?? PspRemixPortrait?.Id ??
        (IsJ2meRider ? "rider" : null);
    internal bool IsArtworkOnlySkater => GbcSelectCard is not null || PspRemixPortrait is { ModelOwner: null } ||
        IsJ2meRider;

    /// <summary>The playable profile referencing this exact DS cartridge geometry member.</summary>
    internal NdsSkaterCatalog.Entry? NdsSkater { get; init; }

    internal bool HasIndexedNdsSkaterClips => NdsSkater?.IndexedFrameCounts is { Count: > 0 };

    /// <summary>The original Nintendo 64 outfit identifier on its model row.</summary>
    internal string? N64SkaterId { get; init; }

    /// <summary>The source occurrence retained by an export even if another scan replaces this row during a picker.</summary>
    internal string? ScannedSkaterIdentity { get; set; }

    internal Thps4PcSkaterCatalog.Entry? Thps4PcSkater { get; init; }
    internal bool HasThps4PcShopClips => Thps4PcSkater is { Prop: null, ShopClips.Count: > 0 };
    internal bool HasProject8PspSelectorActions => PspRemixPortrait is { Project8PortraitModel: not null };
    internal ThawXenSkaterCatalog.Entry? ThawXenSkater { get; init; }
    internal P8SkaterCatalog.Entry? P8Skater { get; init; }
    internal Thps4Ps2ShopSelection? Thps4Ps2Skater { get; init; }
    internal Thug2XbxSkaterSelection? Thug2Skater { get; init; }
    internal bool IsShopSkater => Thps4PcSkater is not null || Thps4Ps2Skater is not null ||
        Thug2Skater is not null || ThawXenSkater is not null || P8Skater is not null || PspRemixPortrait?.ModelOwner is not null;
    internal string? NamedSkaterId => Thps3SkaterId ?? Thps4PcSkater?.Id ?? Thps4Ps2Skater?.Entry.Id ??
        Thug2Skater?.Profile.Id ?? ThawXenSkater?.Id ?? P8Skater?.Id ?? PspRemixPortrait?.Model?.Profile.Id ??
        (PspRemixPortrait is { Project8PortraitModel: not null } psp ? psp.Id : null);
    internal bool IsThps3Skater => Thps3SkaterId is not null;

    /// <summary>The completed Explore catalog retaining original source and nested archive identities.</summary>
    /// <remarks>Consumers acquire a lease before asynchronous reading; this borrowed reference does not own cleanup.</remarks>
    internal ExploreSourceLifetime? SourceLifetime { get; set; }

    /// <summary>The exact CLI archive input borrowed for native identity while the capture owner retains its source lease.</summary>
    /// <remarks>The row does not acquire or dispose this owner; native capture retains it through its existing input lifetime.</remarks>
    internal MeshRenderArchiveInput? NativeArchiveInput { get; set; }

    // Display path relative to the browsed root. Falls back to FileName for
    // single-file inputs or when the scanner didn't populate it.
    public string RelativePath { get; init; } = "";

    protected override string ProcessingVerb => "Converting...";

    // Internal: scan-time hint for DDM placed-level detection.
    // Archive sources may set this false even if a sibling exists in the archive; we
    // only surface "DDM (placed)" when the scanner actually sees a matching PSX entry.
    internal bool HasPlacedPsxCompanion { get; init; }

    // Internal: PS2 scene sub-format routing
    internal Ps2SceneSubFormat Ps2SubFormat { get; init; }

    // Internal: PSX structure flag used by the animation panel. Older flat
    // supers (Apocalypse / THPS1) have no HIER table but are still animated
    // characters, so PsxIsSuperModel is the authoritative character gate.
    internal bool PsxIsSuperModel { get; init; }

    // Raw format classification is stable across archive/folder names and is
    // used for format-scale viewer tuning (notably Apocalypse v3 levels).
    internal PsxMeshFormatRevision PsxFormatRevision { get; init; }

    /// <summary>True only for a parsed standalone pickup region recognized by the existing game model signatures.</summary>
    internal bool PsxIsKnownItemsBank { get; init; }

    /// <summary>
    ///     Largest bounding radius across a carved N64 bundle's meshes, from its
    ///     <c>bounds.bin</c>; 0 when absent or the bundle is an authored-empty
    ///     stub. The MEASUREMENT is stored rather than a verdict so
    ///     <c>N64BundleClassifier</c> stays the single testable authority —
    ///     App code is excluded from the cross-platform target and cannot be
    ///     covered by tests.
    /// </summary>
    internal float N64MaxBoundsRadius { get; init; }

    /// <summary>
    ///     True only when the shell/render-bank pair passes the bounded N64
    ///     animation gate: embedded 0x2A/0x2C plus unique, in-range placements
    ///     under either the structurally proven global-joint rules or an exact
    ///     payload's proven placement-relative profile.
    /// </summary>
    internal bool N64HasEmbeddedAnimations { get; init; }

    // True only when the scanner found a companion that the current parser can
    // assemble with this mesh. Unsupported formats remain false even if they
    // happen to use a similarly named sibling file.
    internal bool HasSupportedLevelObjectCompanion
    {
        get => field || Thps3Ps2Park?.Main.HasStartupObjectFiles == true;
        init;
    }

    /// <summary>
    ///     Scan-time content verdict for the manual Xbox/PC/GameCube skeleton
    ///     control. The sector flag is authoritative; filename suffixes only
    ///     route the parser and do not prove that a scene carries skin records.
    /// </summary>
    internal bool XbxHasSkinnedSectors { get; init; }

    /// <summary>
    ///     Immutable scan-time proof that this is the exact THAW Xbox 360 native
    ///     skin layout. A .xen suffix alone never enables a Xen rig picker.
    /// </summary>
    internal bool IsThawXenSkin { get; init; }

    /// <summary>An original THAW Xbox 360 primary park scene with its own texture bank.</summary>
    internal bool IsThawXenPark { get; init; }
    internal bool IsWiiZoneScene { get; init; }
    internal bool IsP8Ps3Park { get; init; }

    /// <summary>The Havok collision capability resolved during the GUI scan.</summary>
    internal bool HasSupportedConsoleHavokOverlay { private get; set; }

    internal bool IsP8XenPark { get; init; }
    internal bool IsProvingGroundPs3Park { get; init; }
    internal bool IsProvingGroundPs3Prop { get; init; }
    internal bool IsProvingGroundXenPark { get; init; }
    internal bool IsProvingGroundXenProp { get; init; }
    internal bool IsProvingGroundProp => IsProvingGroundPs3Prop || IsProvingGroundXenProp;
    internal bool IsConsoleHavokPark => IsP8Ps3Park || IsP8XenPark || IsProvingGroundPs3Park || IsProvingGroundXenPark;
    internal bool IsNativeXboxOrPs3Park => IsThawXenPark || IsConsoleHavokPark;

    /// <summary>
    ///     Immutable scan-time proof for the descriptor-bearing Project 8 /
    ///     Proving Ground Xbox 360 native skin profile. This enables only manual
    ///     mesh-rig binding; later animation discovery remains deliberately closed.
    /// </summary>
    internal bool IsLaterXenSkin { get; init; }

    /// <summary>
    ///     Immutable scan-time proof for the descriptor-bearing Project 8 PS3
    ///     native skin plus its exact same-owner VRAM companion.
    /// </summary>
    internal bool IsLaterPs3Skin { get; init; }

    /// <summary>
    ///     Per-entry, fully parsed manual skeleton selection. Replacing this
    ///     single immutable record keeps preview and batch snapshots coherent.
    /// </summary>
    internal XbxSkeletonSelection? XbxSkeletonSelection
    {
        get => _xbxSkeletonSelection;
        set
        {
            if (ReferenceEquals(_xbxSkeletonSelection, value))
            {
                return;
            }

            _xbxSkeletonSelection = value;
            SkeletonBoneCount = null;
            SkeletonProbed = false;
        }
    }

    internal bool IsPlacedLevel => HasPlacedPsxCompanion;

    /// <summary>
    ///     This row's scan facts, projected for <see cref="MeshLevelPolicy" />.
    ///     The rule lives in Core because App code is excluded from the
    ///     cross-platform target and cannot be covered by tests.
    /// </summary>
    internal MeshLevelFacts LevelFacts => new(
        FileName,
        FilePath,
        RelativePath,
        IsPsx,
        IsN64Model,
        IsPs2Geom,
        PsxIsSuperModel,
        PsxFormatRevision,
        Ps2SubFormat,
        HasPlacedPsxCompanion,
        HasSupportedLevelObjectCompanion,
        N64MaxBoundsRadius,
        ObjectCount,
        IsNdsLevel || IsNdsCollision,
        IsGbcLevel,
        PsxIsKnownItemsBank)
    {
        IsZodiacLevel = IsZodiacLevel,
        IsHandsetLevel = HandsetLevel is not null || DhjLevel is not null,
        IsDownhillJamCourse = IsDownhillJamCourse,
        IsThpsPsxPark = ThpsPsxLevel is not null,
        IsThps3Ps2ParkComponent = IsThps3Ps2ParkComponent,
        IsThps4PcParkComponent = IsThps4PcParkComponent,
        IsThugPs2ParkComponent = IsThugPs2ParkComponent,
        IsThug2XbxParkComponent = IsThug2XbxParkComponent,
        IsPspRemixParkComponent = IsPspRemixParkComponent,
        IsThawXenPark = IsThawXenPark,
        IsWiiZoneScene = IsWiiZoneScene,
        IsP8Ps3Park = IsP8Ps3Park,
        IsP8XenPark = IsP8XenPark,
        IsProvingGroundPs3Park = IsProvingGroundPs3Park,
        IsProvingGroundXenPark = IsProvingGroundXenPark
    };

    /// <summary>True when this row is level-scale content (see <see cref="MeshLevelPolicy" />).</summary>
    internal bool IsLevelContent => MeshLevelPolicy.IsLevelContent(LevelFacts);

    internal bool IsPsx => Format == "PSX";
    internal bool IsN64Model => Format == "N64";
    internal bool IsGbaLevel => Format == "GBA Level";
    internal bool IsDownhillJamCourse { get; init; }
    internal string? BrowserName
    {
        get => PsxCharacterBio?.Name ?? ThpsPsxLevel?.Name ?? Thps3Ps2Park?.Name ?? Thps4PcPark?.Name ??
            ThugPs2Park?.Name ?? Thug2XbxPark?.Name ?? PspRemixPark?.Name ?? field;
        init;
    }
    internal bool IsZodiacLevel => Format == ZodiacLevelRows.Format;
    internal bool IsZodiacRider => Format == ZodiacRiderRows.Format;
    internal int ZodiacOutfitIndex { get; init; }
    internal bool IsImageOnlyLevel => IsGbcLevel || IsZodiacLevel || HandsetLevel is not null;
    internal HandsetLevel2DSource? HandsetLevel { get; init; }
    internal DhjLevelRows.Selection? DhjLevel { get; init; }
    internal DhjHandsetRiderRows.Selection? DhjHandsetRider { get; init; }
    internal DhjWiiCourseRows.Selection? DhjWiiCourse { get; init; }
    internal bool IsGbcLevel => GbcLevelSource != null;
    internal GbcLevel2DSource? GbcLevelSource { get; init; }
    internal bool IsGbaModel => Format == "GBA Character";
    internal bool IsHandheldMorphCharacter => IsGbaModel || IsZodiacRider;
    internal bool IsNdsGeometry => Format == "DS";

    /// <summary>A content-validated native PSP static-world container.</summary>
    internal bool IsPspLevel => XbxSceneFormatPolicy.IsPspLevel(Format);

    /// <summary>A whole DS level — a synthetic row over one model set, not one file.</summary>
    internal bool IsNdsLevel => Format == "DS Level";

    /// <summary>A DS level's collision world — the surface it is skated on.</summary>
    internal bool IsNdsCollision => Format == "DS Collision";

    /// <summary>Set by the scanner when the model's clip library is non-empty.</summary>
    internal bool NdsHasClips { get; init; }

    internal bool IsRwDff => Format == "RW DFF";
    internal bool IsRwBsp => Format == "RW BSP";
    internal bool IsCol => Format is "COL" or HavokCollisionFile.DisplayFormat;
    internal bool IsNavigation => Format == QbNavigationMesh.DisplayFormat;

    internal bool IsPakWorldzone => Ps2SubFormat == Ps2SceneSubFormat.PakWorldzone;

    /// <summary>
    ///     True only for an inline or exact-owner collision surface whose
    ///     coordinate contract is proven. NGC scenes additionally require an
    ///     exact source-order render-pool binding; N64 bundles require the
    ///     measured world-scale role and complete active matrix ownership.
    /// </summary>
    internal bool HasSupportedCollisionOverlayCompanion =>
        IsConsoleHavokPark ? HasSupportedConsoleHavokOverlay : HasSupportedResolverCompanion;

    /// <summary>The resolver's answer, once it has been asked: 0 not asked, 1 no, 2 yes.</summary>
    private int _resolverCompanionAnswer;

    /// <summary>
    ///     The resolver's answer for this entry, asked once. For a PlayStation level the resolver reads and parses
    ///     the whole file, and the tabs read this for every checked row on each selection, so the answer is kept:
    ///     the source, the file name and the source kind never change after the entry is created.
    /// </summary>
    private bool HasSupportedResolverCompanion
    {
        get
        {
            var answer = Volatile.Read(ref _resolverCompanionAnswer);
            if (answer == 0)
            {
                answer = CollisionOverlayResolver.HasSupportedCompanion(Source, FileName, OverlaySourceKind) ? 2 : 1;
                Volatile.Write(ref _resolverCompanionAnswer, answer);
            }

            return answer == 2;
        }
    }

    /// <summary>
    ///     The source kind the overlay resolver is asked about. First match wins, so
    ///     the order here is the precedence: a placed PSX companion is a DDM before
    ///     the entry's own format is considered.
    /// </summary>
    private ModelSourceKind OverlaySourceKind
    {
        get
        {
            if (HasPlacedPsxCompanion)
            {
                return ModelSourceKind.Ddm;
            }

            if (IsPsx)
            {
                return ModelSourceKind.Psx;
            }

            if (IsN64Model)
            {
                return ModelSourceKind.N64Model;
            }

            if (IsRwBsp)
            {
                return ModelSourceKind.RenderWareBsp;
            }

            if (IsPs2Geom)
            {
                return ModelSourceKind.Ps2Geom;
            }

            if (IsXbxScene)
            {
                return ModelSourceKind.XbxScene;
            }

            return IsNdsLevel ? ModelSourceKind.NdsLevel : ModelSourceKind.Generic;
        }
    }

    // Skeleton resolution cache for the Animations panel (probed once per entry).
    internal int? SkeletonBoneCount { get; set; }
    internal bool SkeletonProbed { get; set; }

    /// <summary>
    ///     Exact native animation domain retained with the click-time mesh rig.
    ///     Later Xen/PS3 rows require matching exact source-rig provenance as a
    ///     separate gate before any animation can be attached.
    /// </summary>
    internal SkaCharacterAnimationTargetDomain ExactXbxAnimationTarget =>
        SkaCharacterAnimationPolicy.ResolveExactXbxTarget(
            IsThawXenSkin,
            IsLaterXenSkin,
            IsLaterPs3Skin,
            XbxSkeletonSelection?.SourceEntryName,
            XbxSkeletonSelection?.IsExactThawXen == true,
            XbxSkeletonSelection?.IsExactLaterXen == true,
            XbxSkeletonSelection?.IsExactLaterPs3 == true);

    internal bool HasExactThawXenAnimationRig =>
        ExactXbxAnimationTarget == SkaCharacterAnimationTargetDomain.ThawXen;

    internal bool HasExactXbxAnimationRig =>
        ExactXbxAnimationTarget != SkaCharacterAnimationTargetDomain.None;

    /// <summary>
    ///     Only an automatically retained physical-CUT ownership proof enables
    ///     PSP animation discovery. PAK and manually selected rigs do not inherit it.
    /// </summary>
    internal bool HasAuthoredPspCutAnimationRig =>
        Format.StartsWith("PSP (", StringComparison.Ordinal)
        && XbxHasSkinnedSectors
        && XbxSkeletonSelection?.IsAuthoredPspCut == true;

    internal bool SupportsAnimationSourceRig =>
        SkaCharacterAnimationPolicy.SupportsSourceRig(
            IsPs2Scene,
            HasExactXbxAnimationRig);

    /// <summary>
    ///     Formats that can drive the Animations panel: skinned meshes with a
    ///     resolvable skeleton (was the Character Preview tab's filter).
    /// </summary>
    internal bool IsAnimatableCharacter =>
        IsRwDff
        || (IsPs2Scene && Ps2SubFormat is Ps2SceneSubFormat.ThawSkin
            or Ps2SceneSubFormat.PakSkin
            or Ps2SceneSubFormat.Standard)
        || (IsPsx && PsxIsSuperModel)
        || (IsN64Model && N64HasEmbeddedAnimations)
        // Every GBA character shares the one skater mesh, so the ROM's clips
        // always match the rig; discovery still fails closed on a ROM that
        // carries no model complex.
        || IsHandheldMorphCharacter
        || HasThps4PcShopClips
        || HasProject8PspSelectorActions
        || HasIndexedNdsSkaterClips
        || (IsNdsGeometry && NdsHasClips)
        || HasExactXbxAnimationRig
        || HasAuthoredPspCutAnimationRig;

    internal bool IsPs2Scene => Format is "PS2 (THPS4)" or "PS2 (THUG)"
        or "PS2 (THUG2)" or "PS2 (THAW)" or "PS2 (pre-compiled)";

    internal bool IsPs2Geom => Format == "PS2 GEOM";

    internal bool IsXbxScene => XbxSceneFormatPolicy.IsSceneFormat(Format);

    internal bool SupportsExplicitXbxSkeleton =>
        XbxSkeletonEligibility.Supports(
            Format,
            XbxHasSkinnedSectors,
            IsThawXenSkin,
            IsLaterXenSkin,
            IsLaterPs3Skin);

    public string FormatDisplay => Format;
    public string ObjectsDisplay => HasDeferredMeshCounts ? "" : ObjectCount.ToString("N0");
    public string MeshesDisplay => HasDeferredMeshCounts || NamedSkaterId is not null ? "" : MeshCount.ToString("N0");

    /// <summary>Included in batch Convert / Render runs (default: everything).</summary>
    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (_isChecked == value)
            {
                return;
            }

            _isChecked = value;
            OnPropertyChanged();
        }
    }

    public int TriangleCount
    {
        get => _triangleCount;
        set
        {
            _triangleCount = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(TrianglesDisplay));
        }
    }

    public string TrianglesDisplay => _triangleCount > 0 ? _triangleCount.ToString("N0") : "";
}
