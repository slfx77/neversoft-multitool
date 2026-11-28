using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene.Geom;

/// <summary>
///     Name-driven time-of-day classification (2026-08-18): THAW's TOD system
///     toggles nodes whose authored names carry NightOn_NN / NightOff_NN
///     markers (the QB corpus's TOD_NightOn_NN / TOD_NightOff_NN groups). The
///     retired additive-blend heuristic contradicted those tags in both
///     directions. Checksums below are real worldzone node names resolved via
///     the QbKey tables (harvested from the THAW debug archives).
/// </summary>
public sealed class Ps2WorldzoneTimeOfDayTests(TestPaths paths)
{
    private const string ThawPs2Build = "Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)";

    // Z_HO_Nighton_01_stores_Billboard_glow — note the mixed-case authored tag.
    private const uint NightOnChecksum = 0x9B6319CF;

    // Z_HO_NightOff_01_HO_stores_shadows — a DAYTIME light shadow.
    private const uint NightOffChecksum = 0x89792312;

    // Z_HO_HO_stores_night_salon — a storefront NAMED "night salon"; the bare
    // "night" substring must NOT classify it (it is always-on geometry).
    private const uint NightSalonChecksum = 0x95B7C2F6;

    // Z_SM_NightOn_02_Palm_Lights_01 — non-additive night content the old
    // additive heuristic kept in Day exports.
    private const uint PalmLightsChecksum = 0x40151BA6;

    [Theory]
    [InlineData(NightOnChecksum, Ps2GeomRenderLayer.NightOverlay)]
    [InlineData(PalmLightsChecksum, Ps2GeomRenderLayer.NightOverlay)]
    [InlineData(NightOffChecksum, Ps2GeomRenderLayer.DayOverlay)]
    [InlineData(NightSalonChecksum, Ps2GeomRenderLayer.Base)]
    [InlineData(0u, Ps2GeomRenderLayer.Base)]
    public void ClassifyWorldzoneRenderLayer_FollowsAuthoredNameTags(
        uint checksum, Ps2GeomRenderLayer expected)
    {
        var leaf = MakeLeaf(checksum);
        Assert.Equal(expected, Ps2GeomRenderSemantics.ClassifyWorldzoneRenderLayer(leaf));
    }

    [Theory]
    [InlineData("TOD_NightOn_08", Ps2GeomRenderLayer.NightOverlay)]
    [InlineData("TOD_NightOff_01", Ps2GeomRenderLayer.DayOverlay)]
    // Morning/Afternoon/Evening phases are not representable in the Day/Night
    // binary — such nodes stay in every export.
    [InlineData("TOD_MorningOn_01", Ps2GeomRenderLayer.Base)]
    [InlineData("TOD_AfternoonOff_02", Ps2GeomRenderLayer.Base)]
    public void ClassifyWorldzoneRenderLayer_AuthoredTodGateOverridesTheNameRule(
        string todGroup, Ps2GeomRenderLayer expected)
    {
        // The leaf name says "night salon" (a storefront → Base by name), so a
        // non-Base result proves the createdfromtod gate took precedence.
        var leaf = MakeLeaf(NightSalonChecksum);
        var gates = new Ps2WorldzoneNodeGates(
            false,
            0,
            QbKey.HashLower(todGroup),
            false);
        Assert.Equal(expected, Ps2GeomRenderSemantics.ClassifyWorldzoneRenderLayer(leaf, gates));
    }

    [Fact]
    public void ClassifyWorldzoneRenderLayer_WithoutATodGate_FallsBackToTheNameRule()
    {
        var leaf = MakeLeaf(NightOnChecksum);
        var ungated = new Ps2WorldzoneNodeGates(true, 0, 0, false);
        Assert.Equal(Ps2GeomRenderLayer.NightOverlay,
            Ps2GeomRenderSemantics.ClassifyWorldzoneRenderLayer(leaf, ungated));
        Assert.Equal(Ps2GeomRenderLayer.NightOverlay,
            Ps2GeomRenderSemantics.ClassifyWorldzoneRenderLayer(leaf, null));
    }

    [Fact]
    public void AdditiveBlendAloneNoLongerClassifiesNightOverlay()
    {
        // Additive GS blend (A=Cs B=0 C=As D=Cd = 0x48-class) with no name:
        // always-on effect (interior lights, steam, graffiti) — stays Base.
        var leaf = new Ps2GeomLeaf
        {
            Checksum = 0,
            DmaAlpha1 = 0x48,
            Vertices = []
        };
        Assert.Equal(Ps2GeomRenderLayer.Base,
            Ps2GeomRenderSemantics.ClassifyWorldzoneRenderLayer(leaf));
    }

    /// <summary>
    ///     Original Santa Monica OBJECT-to-leaf links identify the lamps independently
    ///     of their flattened MDL ordering. Their NodeArray entries author opposite TOD groups.
    /// </summary>
    [CorpusFact]
    public void ZSm_DayAndNightExports_SelectThePhysicalLampsOwnedByTheirTodSectors()
    {
        var pakPath = paths.FindSampleFile(ThawPs2Build, "z_sm.pak.ps2");
        Assert.SkipWhen(pakPath == null, "THAW PS2 z_sm.pak.ps2 sample not available");

        var pakBytes = File.ReadAllBytes(pakPath);
        var (all, allGroups) = ConvertDocument(pakBytes, "z_sm.pak.ps2", WorldzoneTimeOfDay.All);
        var (day, _) = ConvertDocument(pakBytes, "z_sm.pak.ps2", WorldzoneTimeOfDay.Day);
        var (night, _) = ConvertDocument(pakBytes, "z_sm.pak.ps2", WorldzoneTimeOfDay.Night);
        Assert.Subset(all, day);
        Assert.Subset(all, night);
        // 0FD57EF7 BeachPassageLampPost_Lamp01 and 14D27D2E PierRampLampPost_Lamp: TOD_NightOff_07.
        foreach (var lamp in (ReadOnlySpan<int>)[735, 736])
        {
            var mesh = $"003A11E0_world_leaf_{lamp:D5}";
            Assert.Contains(mesh, day);
            Assert.DoesNotContain(mesh, night);
        }
        // 8ACBB62F PierThreeLampPost02_GroundGlo: its name says NightOn_07 but the original gate is TOD_NightOn_01.
        const string glow = "003A11E0_world_leaf_03062";
        Assert.Contains(glow, night);
        Assert.DoesNotContain(glow, day);
        const string pier = "003A11E0_world_leaf_01589";
        Assert.Contains(pier, day);
        Assert.Contains(pier, night);
        Assert.Contains(allGroups, static group =>
            group is { Id: "thaw.variant.nodeflag_z_sm_ferrisaframe_before", IsEnabled: false });
    }

    /// <summary>
    ///     The E7 report ("multiple object setups loaded simultaneously"):
    ///     z_bh's City Hall ships PRE and POST wrecking-ball states that both
    ///     rendered at once. The standalone park starts with both states
    ///     disabled. Selecting one visibility group restores that state.
    /// </summary>
    [CorpusFact]
    public void ZBh_StoryVariantStates_AreExclusiveAndRestorable()
    {
        var pakPath = paths.FindSampleFile(ThawPs2Build, "z_bh.pak.ps2");
        Assert.SkipWhen(pakPath == null, "THAW PS2 z_bh.pak.ps2 sample not available");

        var pakBytes = File.ReadAllBytes(pakPath);
        var (defaultMeshes, defaultGroups) = ConvertDocument(pakBytes, "z_bh.pak.ps2", WorldzoneTimeOfDay.Day);
        const string preBase = "003B2920_world_leaf_00112";  // F662A2EB, pre_ball_base: CITYHALLPRE.
        const string postBase = "003B2920_world_leaf_00129"; // 4A100E21, post_ball_base: CITYHALLPOST.
        const string pool = "003B2920_world_leaf_00205";     // 14FAF73E, pool_Post_06c: CITYHALLDURING.
        Assert.DoesNotContain(preBase, defaultMeshes);
        Assert.DoesNotContain(postBase, defaultMeshes);
        Assert.Contains(defaultGroups, static group =>
            group is { Id: "thaw.variant.nodeflag_z_bh_cityhallpost", IsEnabled: false });

        var (postMeshes, postGroups) = ConvertDocument(pakBytes, "z_bh.pak.ps2",
            WorldzoneTimeOfDay.Day,
            new Dictionary<string, bool> { ["thaw.variant.nodeflag_z_bh_cityhallpost"] = true });
        Assert.Contains(postBase, postMeshes);
        Assert.Contains("003B2920_world_leaf_02246", postMeshes); // 7C63CE77, gassign_broke_02: CITYHALLPOST.
        Assert.DoesNotContain(preBase, postMeshes);
        Assert.DoesNotContain(pool, postMeshes);
        Assert.Contains(postGroups, static group =>
            group is { Id: "thaw.variant.nodeflag_z_bh_cityhallpost", IsEnabled: true });
    }

    private static (HashSet<string> MeshNames, IReadOnlyList<ModelVisibilityGroup> Groups)
        ConvertDocument(
            byte[] pakBytes,
            string sourceName,
            WorldzoneTimeOfDay timeOfDay,
            Dictionary<string, bool>? visibilityOverrides = null)
    {
        var document = new ModelDocument { Name = $"{sourceName}_{timeOfDay}" };
        Ps2WorldzoneGeometryWriter.PopulatePs2Worldzone(
            document, pakBytes, sourceName,
            null, null, null, null, null,
            timeOfDay, 1f,
            visibilityOverrides: visibilityOverrides);
        return (document.Meshes.Select(static mesh => mesh.Name).ToHashSet(StringComparer.Ordinal), document.VisibilityGroups);
    }

    private static Ps2GeomLeaf MakeLeaf(uint checksum)
    {
        return new Ps2GeomLeaf
        {
            Checksum = checksum,
            Vertices = []
        };
    }
}
