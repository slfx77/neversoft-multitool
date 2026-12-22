using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Nds;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using Slfx77.Multitool.Core.Workflows;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

public sealed class MeshImportRequest
{
    /// <summary>
    ///     Cancels container-scale import work. Parsers that do not yet perform
    ///     long-running composition may ignore it; DS level composition observes
    ///     it while cataloguing textures, grouping pieces, and writing the scene.
    /// </summary>
    public CancellationToken CancellationToken { get; init; }

    /// <summary>
    ///     Counts the meshes of the load for the window's status line, or null when nobody shows them. A reader adds
    ///     a mesh to the total when it finds one and counts it once it is built; one add per mesh, from any thread.
    /// </summary>
    public LoadTally? Meshes { get; init; }

    /// <summary>Counts the textures of the load for the window's status line, as <see cref="Meshes" /> does.</summary>
    public LoadTally? Textures { get; init; }

    public required AssetSource Source { get; init; }
    public required string FileName { get; init; }
    public required string OutputStem { get; init; }
    public required ModelSourceKind SourceKind { get; init; }
    /// <summary>Selects an authored THPS3 PS2 outfit from the source profile script.</summary>
    public string? Thps3SkaterId { get; init; }
    internal Thps4Ps2ShopSelection? Thps4Ps2Skater { get; init; }
    internal Thps4PcSkaterCatalog.Entry? Thps4PcSkater { get; init; }
    internal string? Thps4PcShopClip { get; init; }
    internal ThawXenSkaterCatalog.Entry? ThawXenSkater { get; init; }
    internal P8SkaterCatalog.Entry? P8Skater { get; init; }
    internal Thug2XbxSkaterSelection? Thug2Skater { get; init; }
    internal PspRemixSkaterPortraits.Actor? PspRemixSkater { get; init; }
    internal string? PspProject8SelectorAction { get; init; }
    /// <summary>The selected PlayStation roster record, including the stock deck and opening animation.</summary>
    internal ThpsPsxRoster.Entry? PsxSkater { get; init; }
    /// <summary>The selected park from the original PlayStation game's level table.</summary>
    internal ThpsPsxLevelCatalog.Entry? ThpsPsxLevel { get; init; }
    /// <summary>Observes the same original inputs consumed by a named skater's gallery tile.</summary>
    internal Action<string, byte[]>? Thps3SourceRead { get; init; }
    public Ps2SceneSubFormat Ps2SubFormat { get; init; }
    public bool HasPlacedPsxCompanion { get; init; }
    public string? TexturePath { get; init; }
    public string? SkeletonPath { get; init; }
    public string? DdxPath { get; init; }
    public string? PsxPath { get; init; }
    public string? DdmTexturePath { get; init; }
    public bool PsxFlatSkeleton { get; init; }

    /// <summary>
    ///     Optional PS1 light-rig preset name (see <c>PsxEngineLight.Presets</c>).
    ///     Lit faces of static items are shaded as the console draws them: with
    ///     this rig when set, otherwise with the game's default item rig when the
    ///     game's executable carries it (<c>PsxEngineLight.ForStaticItems</c>);
    ///     without either they keep their authored colours. Characters are shaded
    ///     only when a rig is named; otherwise their lit faces keep their authored
    ///     colours for the viewer to light, because a character's rig belongs to
    ///     the game object that owns it.
    /// </summary>
    public string? PsxLightPreset { get; init; }

    /// <summary>
    ///     The engine facts of the game's executable for a PSX import. Null reads
    ///     them from the executable of the disc the source comes from
    ///     (<see cref="PsxEngineProfileResolver" />); a caller or test that
    ///     already knows them supplies them here.
    /// </summary>
    internal PsxEngineProfile? PsxEngineProfile { get; init; }

    /// <summary>Records the retail N-Gage ordering inputs for a native region preview, without changing ordinary exports.</summary>
    internal bool PrepareNgageOrdering { get; init; }

    /// <summary>
    ///     Gives a Spider-Man figure the clip it stands in when the game shows
    ///     it (<see cref="PsxSpiderManIdlePose" />), for one still picture.
    ///     Ignored when clips are requested or the file has a pose of its own.
    ///     The Models viewer and exports leave it unset and keep the stored pose.
    /// </summary>
    internal bool PsxStillPose { get; init; }

    /// <summary>Retains each mutually exclusive rigid PS1 menu model so a live preview can switch between them.</summary>
    internal bool RetainPsxMenuModels { get; init; }

    /// <summary>
    ///     Explicit N-Gage startup bank selection, gated by the exact original TRG
    ///     revision. Null preserves ordinary filename-based companion behavior.
    /// </summary>
    public NgageStartupSelection? NgageStartupSelection { get; init; }

    public IReadOnlySet<int>? PsxFlatBoneIndices { get; init; }

    /// <summary>
    ///     Optional visibility selections keyed by
    ///     <see cref="ModelVisibilityGroup.Id" />. Missing and unknown keys are
    ///     ignored, so a caller can retain selections while changing assets.
    ///     The parser uses each source-authored default when this is null or a
    ///     group has no entry.
    /// </summary>
    public IReadOnlyDictionary<string, bool>? VisibilityOverrides { get; init; }

    /// <summary>
    ///     Include supported level-object companions when the selected level has
    ///     one. This includes Spider-Man PSX <c>*_g.psx</c> object banks and
    ///     proven THPS traffic supers; script-created traffic remains behind its
    ///     generated, default-disabled visibility snapshot.
    /// </summary>
    public bool IncludeLevelObjects { get; init; } = true;

    /// <summary>
    ///     Compose a proven collision surface into a supported level scene.
    ///     Inline PSX-lineage level faces and THPS3 BSP triangle flags need no second
    ///     file. Companion pairing remains deliberately conservative: same
    ///     directory/archive owner, one unambiguous platform-compatible payload,
    ///     THPS2X's complete DDM/PSX authored-level marker set, or a structurally
    ///     proven NGC external render-scene position pool. DS levels additionally
    ///     require the cart-recovered, case-sensitive set name and the exact
    ///     canonical same-container LWC name/CRC owner.
    /// </summary>
    public bool IncludeCollisionOverlay { get; init; }

    public WorldzoneTimeOfDay WorldzoneTimeOfDay { get; init; } =
        WorldzoneTimeOfDay.All;

    public float WorldzoneScale { get; init; } = 1f;

    /// <summary>
    ///     When set, worldzone conversion writes triage diagnostics into this
    ///     directory: per-leaf rejection reasons, emitted-leaf GS state with
    ///     texture-resolution tags, and the texture catalog's debug dump.
    ///     Null (the default) changes nothing — pure opt-in diagnostics.
    /// </summary>
    public string? WorldzoneDebugDirectory { get; init; }

    /// <summary>
    ///     Options for embedding PSX character animations. A verified player-select clip uses default
    ///     options for ordinary model import. Supplying either slot list disables automatic clip selection.
    /// </summary>
    public PsxAnimationOptions? PsxAnimationOptions { get; init; }

    /// <summary>
    ///     Pre-decoded PSX animation slots passed in by the caller (CLI / GUI).
    ///     Decoupling decode from populate lets the caller report per-slot
    ///     diagnostics (layout, decode failures) before the IR is built.
    /// </summary>
    public IReadOnlyList<(string Name, PsxAnimation Animation)>? PsxDecodedAnimations { get; init; }

    /// <summary>
    ///     Rich PSX animation entries with optional per-clip metadata. When set,
    ///     this takes precedence over <see cref="PsxDecodedAnimations" />.
    /// </summary>
    public IReadOnlyList<PsxAnimationClip>? PsxAnimationClips { get; init; }

    /// <summary>
    ///     Optional exact embedded N64 0x2A/0x2C slot selection. Null or empty
    ///     keeps ordinary export static; a concrete list is used by the GUI
    ///     Animations pane for selected-clip output. N64 animation remains
    ///     fail-closed unless geometry proves global G_MTX addressing or a
    ///     complete payload profile proves placement-relative addressing.
    /// </summary>
    public IReadOnlyList<int>? N64AnimationIndices { get; init; }

    /// <summary>
    ///     Explicit CLI opt-in for every eligible embedded N64 0x2A/0x2C slot.
    ///     Kept separate from <see cref="N64AnimationIndices" /> so null and
    ///     empty never acquire overloaded meanings.
    /// </summary>
    public bool IncludeAllN64Animations { get; init; }

    /// <summary>
    ///     Selects the RunAnim one-shot clamp instead of the default CycleAnim
    ///     wrap when expanding tween-compressed N64 clips. Scoped to N64 because
    ///     PSX callers pre-decode and carry the same choice on
    ///     <see cref="Core.Formats.Animation.PsxAnimationOptions.OneShot" />.
    ///     Reaches only DIRECT (0x2A) clips — compressed 0x2C slots store every
    ///     frame and have no end-of-clip branch to select.
    /// </summary>
    public bool N64AnimationOneShot { get; init; }

    /// <summary>
    ///     Optional exact GBA skater clip selection (indices into the ROM's clip
    ///     table). Null or empty keeps ordinary export static and byte-identical;
    ///     a concrete list is used by the GUI Animations pane for selected-clip
    ///     output. Out-of-range or authored-empty indices are skipped fail-closed.
    /// </summary>
    public IReadOnlyList<int>? GbaAnimationIndices { get; init; }

    /// <summary>
    ///     Explicit CLI opt-in for every non-empty GBA skater clip. Kept separate
    ///     from <see cref="GbaAnimationIndices" /> so null and empty never acquire
    ///     overloaded meanings.
    /// </summary>
    public bool IncludeAllGbaAnimations { get; init; }

    /// <summary>One original S3D rider clip in the selected Zodiac archive.</summary>
    public int? ZodiacAnimationIndex { get; init; }

    /// <summary>Original Zodiac full-outfit table index. Defaults to the retail Hawk appearance.</summary>
    internal int ZodiacOutfitIndex { get; init; }

    /// <summary>
    ///     Pre-decoded SKA animation slots, populated into <see cref="ModelDocument.Animations" />
    ///     by the PS2 Scene and RW DFF parsers. Null = no animations to embed.
    /// </summary>
    public IReadOnlyList<(string Name, SkaAnimation Animation)>? SkaAnimations { get; init; }

    /// <summary>
    ///     Authored numeric camera-segment selections for a skin in one physical
    ///     Remix CUT. The parser revalidates CIF2 skin/rig/clip ownership; these
    ///     are not indices into every SKA in the container. Each selected clip
    ///     exports its authored global-time window rebased to zero, not a stitched
    ///     cutscene. Missing object slots remain absent.
    /// </summary>
    public IReadOnlyList<int>? PspCutAnimationIndices { get; init; }

    /// <summary>Embed every exact local clip owned by the selected Remix CUT skin.</summary>
    public bool IncludeAllPspCutAnimations { get; init; }

    /// <summary>
    ///     Optional exact-QbKey mapping from the skeleton that authored
    ///     <see cref="SkaAnimations" /> to the target mesh skeleton. This map is
    ///     created explicitly by a CLI or GUI caller; null retains the existing
    ///     same-rig index binding.
    /// </summary>
    public SkaQbKeyBoneMap? SkaQbKeyBoneMap { get; init; }

    /// <summary>
    ///     Exact source-rig provenance for later native animation binding. A
    ///     later Xen or Project 8 PS3 target requires the platform-matching flag
    ///     together with an exact QbKey map; track count alone never authorizes
    ///     the Project 8 v0x28 animation route.
    /// </summary>
    public string? SkaSourceSkeletonSourceName { get; init; }

    public bool SkaSourceSkeletonIsExactLaterXen { get; init; }
    public bool SkaSourceSkeletonIsExactLaterPs3 { get; init; }

    /// <summary>
    ///     Optional pre-loaded skeleton override for PS2 Scene or XbxScene parsing.
    ///     When set, the parser uses this instead of re-loading from
    ///     <see cref="SkeletonPath" />.
    ///     Lets callers like <c>SkaCommand</c> apply THPS4 V1 default-pose enrichment
    ///     upstream and preserve it through the parser.
    /// </summary>
    public Ps2Skeleton? PreparedSkeleton { get; init; }

    /// <summary>
    ///     Provenance for a pre-parsed manual mesh rig. Next-generation rigs are
    ///     trusted only when the caller records their source name and the exact,
    ///     platform-specific content verdict; an unannotated prepared rig retains
    ///     the legacy Xbox/PC/GC rule.
    /// </summary>
    public string? PreparedSkeletonSourceName { get; init; }

    public bool PreparedSkeletonIsExactThawXen { get; init; }
    public bool PreparedSkeletonIsExactLaterXen { get; init; }
    public bool PreparedSkeletonIsExactLaterPs3 { get; init; }

    /// <summary>
    ///     Which of a DS model's clips to bake, by their index in its own library.
    ///     Kept separate from the N64 and GBA lists so null and empty never acquire
    ///     overloaded meanings across platforms.
    /// </summary>
    public IReadOnlyList<int>? NdsAnimationIndices { get; init; }

    internal NdsSkaterCatalog.Entry? NdsSkater { get; init; }
    internal int? NdsSkaterClipIndex { get; init; }

    /// <summary>Bake every applicable clip the model's library holds.</summary>
    public bool IncludeAllNdsAnimations { get; init; }
}
