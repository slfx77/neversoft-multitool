using NeversoftMultitool.Core.Formats.Mesh;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     Pins ordered scan eligibility for Levels and Meshes &amp; Characters,
///     including DDM rows intentionally available in both browsers.
/// </summary>
public sealed class MeshScanSlicingTests
{
    /// <summary>Explicit cartridge-level facts do not require a filename to remain exclusive to Levels.</summary>
    /// <param name="isGbc">Whether the synthesized level belongs to a Game Boy Color cartridge.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnnamedCartridgeLevelsRetainExplicitClassification(bool isGbc)
    {
        var facts = default(MeshLevelFacts) with { IsGbcLevel = isGbc, IsNdsLevel = !isGbc };
        var original = facts;

        Assert.True(MeshScanSlicing.Includes(MeshScanSlice.All, facts));
        Assert.True(MeshScanSlicing.Includes(MeshScanSlice.Levels, facts));
        Assert.False(MeshScanSlicing.Includes(MeshScanSlice.Models, facts));
        Assert.Equal(original, facts);
    }

    [Fact]
    public void ZodiacParkArtworkIsExclusiveToLevels()
    {
        var park = Facts("College") with { IsZodiacLevel = true };
        Assert.True(MeshScanSlicing.Includes(MeshScanSlice.Levels, park));
        Assert.False(MeshScanSlicing.Includes(MeshScanSlice.Models, park));
    }

    private static readonly MeshLevelFacts[] Scan =
    [
        Facts("l1a1_g.psx"), // level  (PSX _g)
        Facts("hawk.psx"), // model
        Facts("skateshop.bsp"), // level  (RW world)
        Facts("Itm_Bonus01.ddm"), // model  (standalone DDM)
        Facts("mall_o.ddm") with { HasPlacedPsxCompanion = true }, // both (placed DDM)
        Facts("0_hangar.lvl.gba"), // level  (GBA)
        Facts("13_spider_man.chr.gba"), // model  (GBA character)
        Facts("SkCon.scn.xbx"), // level  (scene)
        Facts("tr.psp_level"), // level  (PSP static world)
        Facts("skater.skin.psp"), // model  (PSP rigid mesh)
        Facts("skater_lasek.skin.ps2") // model
    ];

    /// <summary>Both browsers preserve scan order and the complete original facts while sharing placed DDM rows.</summary>
    [Fact]
    public void SlicesKeepScanOrderAndSharePlacedDdmWithoutChangingFacts()
    {
        var original = Scan.ToArray();
        var all = Scan.Where(f => MeshScanSlicing.Includes(MeshScanSlice.All, f)).ToArray();
        var levels = Scan.Where(f => MeshScanSlicing.Includes(MeshScanSlice.Levels, f)).ToArray();
        var models = Scan.Where(f => MeshScanSlicing.Includes(MeshScanSlice.Models, f)).ToArray();

        Assert.Equal(Scan, all);
        Assert.Equal(Scan.Length, levels.Union(models).Count());
        Assert.Equal(Scan[4], Assert.Single(levels.Intersect(models)));

        // Order matters beyond appearances: MeshOutputPathPlanner resolves
        // colliding output stems by first-seen ordinal.
        Assert.Equal(
            [
                "l1a1_g.psx", "skateshop.bsp", "mall_o.ddm", "0_hangar.lvl.gba", "SkCon.scn.xbx",
                "tr.psp_level"
            ],
            levels.Select(f => f.FileName));
        Assert.Equal(
            [
                "hawk.psx", "Itm_Bonus01.ddm", "mall_o.ddm", "13_spider_man.chr.gba", "skater.skin.psp",
                "skater_lasek.skin.ps2"
            ],
            models.Select(f => f.FileName));
        Assert.Equal(original, Scan);
        Assert.Contains(original[4], levels);
        Assert.Contains(original[4], models);
    }

    /// <summary>Existing non-DDM rows remain exclusive while every scanned row stays available in at least one browser.</summary>
    [Fact]
    public void NonDdmRowsRemainExclusiveAndNoRowIsLost()
    {
        foreach (var facts in Scan)
        {
            var inLevels = MeshScanSlicing.Includes(MeshScanSlice.Levels, facts);
            var inModels = MeshScanSlicing.Includes(MeshScanSlice.Models, facts);
            Assert.True(inLevels || inModels, facts.FileName);
            if (!facts.FileName.EndsWith(".ddm", StringComparison.OrdinalIgnoreCase))
            {
                Assert.True(inLevels ^ inModels, facts.FileName);
            }
        }
    }

    /// <summary>Arbitrary DDM filenames enter Models without changing companion-based level eligibility or source facts.</summary>
    /// <param name="fileName">The actual row filename, with independently varied spelling and casing.</param>
    /// <param name="hasCompanion">Whether the scanner found the existing placed PSX companion.</param>
    /// <param name="objectCount">An unrelated count that must neither restrict eligibility nor be rewritten.</param>
    [Theory]
    [InlineData("arbitrary.ddm", false, 9999)]
    [InlineData("unrelated.DDM", true, 0)]
    [InlineData("custom mixed.DdM", false, 0)]
    [InlineData("not_a_known_level.dDm", true, 9999)]
    public void DdmEligibilityUsesFilenameWithoutReclassifyingScanFacts(string fileName, bool hasCompanion,
        int objectCount)
    {
        var facts = Facts(fileName) with
        {
            FilePath = @"C:\Levels\misleading.scn.xbx::Models\unrelated.skin.ps2",
            RelativePath = "characters/pretend_g.psx",
            HasPlacedPsxCompanion = hasCompanion,
            ObjectCount = objectCount
        };
        var original = facts;

        Assert.Equal(hasCompanion, MeshLevelPolicy.IsLevelContent(facts));
        Assert.True(MeshScanSlicing.Includes(MeshScanSlice.Models, facts));
        Assert.Equal(hasCompanion, MeshScanSlicing.Includes(MeshScanSlice.Levels, facts));
        Assert.True(MeshScanSlicing.Includes(MeshScanSlice.All, facts));
        Assert.Equal(hasCompanion, MeshLevelPolicy.IsLevelContent(facts));
        Assert.Equal(original, facts);
    }

    /// <summary>DDM-looking directories and filename substrings do not add unrelated level rows to Models.</summary>
    /// <param name="fileName">A level row whose actual filename does not end with the DDM extension.</param>
    [Theory]
    [InlineData("scene.scn.xbx")]
    [InlineData("mesh.ddm.bak")]
    [InlineData("mesh.ddm.psx")]
    public void MisleadingDdmPathsAndNonterminalExtensionsDoNotOverrideOtherLevels(string fileName)
    {
        var facts = Facts(fileName) with
        {
            FilePath = @"C:\models.ddm\outer.pre::characters\pretend.DDM",
            RelativePath = "levels/pretend.ddm",
            IsNdsLevel = true,
            ObjectCount = 9999
        };
        var original = facts;

        Assert.True(MeshScanSlicing.Includes(MeshScanSlice.Levels, facts));
        Assert.False(MeshScanSlicing.Includes(MeshScanSlice.Models, facts));
        Assert.Equal(original, facts);
    }

    [Theory]
    [InlineData("Alcscn.dat", false, true)]
    [InlineData("Alc_Skyscn.dat", true, false)]
    [InlineData("Sk4Ed2_Shellscn.dat", true, false)]
    [InlineData("Can_Skyscn.dat", true, false)]
    [InlineData("Alc_Skyscn.dat", false, true)]
    public void Thps4PcCatalogComponentsRemainIndividuallyInspectable(string file, bool component, bool inLevels)
    {
        var facts = Facts(file) with { IsThps4PcParkComponent = component };
        Assert.Equal(inLevels, MeshScanSlicing.Includes(MeshScanSlice.Levels, facts));
        Assert.Equal(!inLevels, MeshScanSlicing.Includes(MeshScanSlice.Models, facts));
        Assert.True(MeshScanSlicing.Includes(MeshScanSlice.All, facts));
        Assert.True(MeshLevelPolicy.IsLevelContent(facts));
    }

    [Theory]
    [InlineData("NJ/NJ.geom.ps2", false)]
    [InlineData("NJ/NJ_net.geom.ps2", false)]
    [InlineData("NJ_Sky/NJ_Sky.geom.ps2", true)]
    [InlineData("Sk5Ed_Shell/Sk5Ed_Shell.geom.ps2", true)]
    [InlineData("Modified_Sky/Modified_Sky.geom.ps2", false)]
    public void UndergroundLevelsKeepRawComponentsInModels(string path, bool isComponent)
    {
        var facts = Facts(Path.GetFileName(path)) with
        {
            FilePath = "SKATE5.WAD::Levels/" + path, IsPs2Geom = true, IsThugPs2ParkComponent = isComponent
        };
        Assert.Equal(!isComponent, MeshScanSlicing.Includes(MeshScanSlice.Levels, facts));
        Assert.Equal(isComponent, MeshScanSlicing.Includes(MeshScanSlice.Models, facts));
        Assert.True(MeshScanSlicing.Includes(MeshScanSlice.All, facts));
    }

    [Theory]
    [InlineData("BO.scn.xbx", false)]
    [InlineData("BO_net.scn.xbx", false)]
    [InlineData("BO_Sky.scn.xbx", true)]
    [InlineData("BO.scn.wpc", true)]
    [InlineData("Unrelated_Sky.scn.xbx", false)]
    public void Underground2OwnedScenesAreHiddenOnlyFromLevels(string filename, bool represented)
    {
        var facts = Facts(filename) with { IsThug2XbxParkComponent = represented };
        var original = facts;
        Assert.Equal(!represented, MeshScanSlicing.Includes(MeshScanSlice.Levels, facts));
        Assert.Equal(represented, MeshScanSlicing.Includes(MeshScanSlice.Models, facts));
        Assert.True(MeshScanSlicing.Includes(MeshScanSlice.All, facts));
        Assert.True(MeshLevelPolicy.IsLevelContent(facts));
        Assert.Equal(original, facts);
    }

    /// <summary>The named PS2 park replaces only proven component occurrences in Levels, leaving raw BSPs inspectable.</summary>
    [Theory]
    [InlineData("Levels/Foundry/Foundry.bsp", false)]
    [InlineData("pre/Foundry.pre/Levels/Foundry/Foundry.bsp", true)]
    [InlineData("Levels/Foundry/Foundry_Sky.bsp", true)]
    [InlineData("Levels/Unrelated/Foundry_Sky.bsp", false)]
    [InlineData("OtherInstall/Levels/Foundry/Foundry.bsp", false)]
    public void Thps3Ps2CatalogReplacesOnlyItsProvenRawComponents(string path, bool represented)
    {
        ArgumentNullException.ThrowIfNull(path);
        var facts = Facts(Path.GetFileName(path)) with
        {
            FilePath = "SKATE3.WAD::" + path,
            RelativePath = path,
            IsThps3Ps2ParkComponent = represented
        };
        var original = facts;

        Assert.True(MeshLevelPolicy.IsLevelContent(facts));
        Assert.Equal(!represented, MeshScanSlicing.Includes(MeshScanSlice.Levels, facts));
        Assert.Equal(represented, MeshScanSlicing.Includes(MeshScanSlice.Models, facts));
        Assert.True(MeshScanSlicing.Includes(MeshScanSlice.All, facts));
        Assert.Equal(original, facts);
    }

    /// <summary>Creates an otherwise unclassified row without accessing a scanner, companion resolver or source file.</summary>
    private static MeshLevelFacts Facts(string fileName)
    {
        return new MeshLevelFacts(
            fileName, fileName, fileName, fileName.EndsWith(".psx", StringComparison.Ordinal),
            false, false, false, PsxMeshFormatRevision.Unknown, Ps2SceneSubFormat.None,
            false, false, 0f, 0);
    }
}
