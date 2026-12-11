using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     The scan-time facts a level verdict is drawn from, projected out of the
///     GUI's row model so the rule itself can live in Core.
/// </summary>
/// <remarks>
///     <c>App/**</c> is excluded from the cross-platform target and the test project
///     builds <c>net10.0</c> only, so a predicate that stays in App cannot be tested
///     at all. This mirrors <see cref="XbxSkeletonEligibility" /> and
///     <c>MeshGuiFileFilterPolicy</c>.
/// </remarks>
public readonly record struct MeshLevelFacts(
    string FileName,
    string FilePath,
    string RelativePath,
    bool IsPsx,
    bool IsN64Model,
    bool IsPs2Geom,
    bool PsxIsSuperModel,
    PsxMeshFormatRevision PsxFormatRevision,
    Ps2SceneSubFormat Ps2SubFormat,
    bool HasPlacedPsxCompanion,
    bool HasSupportedLevelObjectCompanion,
    float N64MaxBoundsRadius,
    int ObjectCount,
    bool IsNdsLevel = false,
    bool IsGbcLevel = false,
    bool PsxIsKnownItemsBank = false)
{
    /// <summary>A park surface from the original Zodiac scene archive.</summary>
    public bool IsZodiacLevel { get; init; }

    /// <summary>A verified image-based scene from an original handset game resource set.</summary>
    public bool IsHandsetLevel { get; init; }

    /// <summary>The original THPS1 or THPS2 PlayStation menu identifies this terrain, including loose geometry alone.</summary>
    public bool IsThpsPsxPark { get; init; }

    /// <summary>An original sky or duplicate BSP represented by its selected THPS3 PS2 menu park.</summary>
    public bool IsThps3Ps2ParkComponent { get; init; }

    /// <summary>A separately inspectable scene in the identified THPS4 PC park installation, such as its sky or editor shell.</summary>
    public bool IsThps4PcParkComponent { get; init; }

    /// <summary>An independently browsable GEOM represented in Levels by the catalogued Underground PS2 park.</summary>
    public bool IsThugPs2ParkComponent { get; init; }

    /// <summary>A sky or alternate scene copy represented in Levels by the same installation's selected THUG2 park.</summary>
    public bool IsThug2XbxParkComponent { get; init; }

    /// <summary>A sky, shell, network scene or extra WAD occurrence represented by a Remix menu park.</summary>
    public bool IsPspRemixParkComponent { get; init; }

    /// <summary>The original THAW Xbox 360 worldzone package identifies this member as its main terrain.</summary>
    public bool IsThawXenPark { get; init; }

    /// <summary>The original Wii zone PAK identifies this GX member as its main terrain.</summary>
    public bool IsWiiZoneScene { get; init; }

    /// <summary>The original Project 8 PS3 package identifies this member as its main terrain.</summary>
    public bool IsP8Ps3Park { get; init; }

    /// <summary>The original Project 8 Xbox 360 package identifies this rigid scene as its main park.</summary>
    public bool IsP8XenPark { get; init; }

    /// <summary>A Proving Ground PS3 region identified by its original package and main scene.</summary>
    public bool IsProvingGroundPs3Park { get; init; }

    /// <summary>A Proving Ground Xbox 360 region identified by its original package and main scene.</summary>
    public bool IsProvingGroundXenPark { get; init; }

    /// <summary>A Visual Impact polygon course with its original coordinate scale.</summary>
    public bool IsDownhillJamCourse { get; init; }

    /// <summary>THAW <c>.pak.ps2</c> worldzones are levels by sub-format.</summary>
    public bool IsPakWorldzone => Ps2SubFormat == Ps2SceneSubFormat.PakWorldzone;
}
