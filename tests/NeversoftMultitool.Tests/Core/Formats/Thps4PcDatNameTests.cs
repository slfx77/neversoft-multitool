// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Collision;
using NeversoftMultitool.Core.Formats.Mesh.Detection;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Texture.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats;

/// <summary>THPS4 on Windows writes x.ska as xska.dat and cuts a name longer than 30 characters while it is still x.ska.dat.</summary>
public sealed class Thps4PcDatNameTests(TestPaths paths)
{
    private const string BuildName = "Tony Hawk's Pro Skater 4 (2003-7-18, PC - Final)";

    // Each spelling is a file name the game shipped.
    [Theory]
    [InlineData("Ped_Clown", "skin", "Ped_Clownskin.dat")]
    [InlineData("Ped_BP_DribbleRunToIdle", "ska", "Ped_BP_DribbleRunToIdleska.da")]
    [InlineData("Ped_BP_DribbleJukeToIdle", "ska", "Ped_BP_DribbleJukeToIdleska.d")]
    [InlineData("Ped_BP_DribbleJukeFromIdle", "ska", "Ped_BP_DribbleJukeFromIdle.ska")]
    [InlineData("Ped_Photo_PhotoIdleFromIdle", "ska", "Ped_Photo_PhotoIdleFromIdle.sk")]
    [InlineData("Ped_PNT_CrouchStrokeToCrouch", "ska", "Ped_PNT_CrouchStrokeToCrouch.s")]
    [InlineData("Veh_CnvBigCoaster_Body2", "mdl", "Veh_CnvBigCoaster_Body2mdl.da")]
    public void SpellAndStemOfAreInverse(string stem, string kind, string name)
    {
        Assert.Equal(name, Thps4PcDatName.Spell(stem, kind));
        Assert.Equal(stem, Thps4PcDatName.StemOf(name, kind));
        Assert.Equal("models/x/" + name, Thps4PcDatName.SpellPath("models/x/" + stem, kind));
        Assert.Equal(@"models\x\" + name, Thps4PcDatName.SpellPath(@"models\x\" + stem, kind));
    }

    [Theory]
    [InlineData("Walk.ska.dat")]
    [InlineData("ska.dat")]
    [InlineData("Walkska.ps2")]
    // Cut before the kind: nothing of it is left to read.
    [InlineData("Ped_Cop_PassengerHitBackLeftSi")]
    public void NamesThatAreNotThisSpellingHaveNoStem(string name)
    {
        Assert.All(Thps4PcDatName.Kinds, kind => Assert.Null(Thps4PcDatName.StemOf(name, kind)));
    }

    [Fact]
    public void ACutThatCouldBeAnotherKindIsNotClaimedByName()
    {
        const string name = "Ped_PNT_CrouchStrokeToCrouch.s";

        Assert.True(Thps4PcDatName.Names(name, "ska"));
        Assert.True(Thps4PcDatName.Names(name, "skin"));
        Assert.False(Thps4PcDatName.NamesOnly(name, "skin"));
        Assert.True(Thps4PcDatAnimationFile.IsCandidateFileName(name));
        Assert.False(Thps4PcDatSceneFile.IsCandidateFileName(name));
        Assert.False(MeshTypeDetector.IsMeshCandidate(name));
    }

    [Fact]
    public void ACutModelRoutesAsAModelAndFindsItsCutTexture()
    {
        const string name = "Veh_CnvBigCoaster_Body2mdl.da";

        Assert.Equal(Thps4PcDatSceneFile.ModelSuffix, MeshTypeDetector.MatchSuffix(name));
        Assert.Equal("Veh_CnvBigCoaster_Body2", MeshTypeDetector.GetStem(name));
        Assert.Equal("tex.da", Thps4PcDatName.EndingFor("Veh_CnvBigCoaster_Body2", "tex"));
        Assert.Equal("tex.dat", Thps4PcDatName.EndingFor("Anl_Chicken", "tex"));
        Assert.Equal(MeshTypeDetector.Thps4PcDatCollisionSuffix, MeshTypeDetector.MatchSuffix("Veh_CnvBigCoaster_Body2col.da"));
    }

    // 96 animations name their kind; 9 more are cut to .s or .sk, which a skin could share, and are animations by content.
    [CorpusFact]
    public void Corpus_Every185CutFileOpensWithTheReaderOfItsKind()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var failures = new List<string>();
        foreach (var file in paths.FindSampleFiles(BuildName, "*").Order(StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileName(file);
            var kinds = Thps4PcDatName.Kinds.Where(kind => Thps4PcDatName.Names(name, kind)).ToArray();
            if (kinds.Length == 0 || name.EndsWith(kinds[0] + ".dat", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var key = string.Join('|', kinds);
            counts[key] = counts.GetValueOrDefault(key) + 1;
            var data = File.ReadAllBytes(file);
            var opens = kinds[0] switch
            {
                "ska" => Thps4PcDatAnimationFile.TryProbeExact(data) is not null,
                "img" => Thps4PcDatImageFile.Parse(data).Success,
                "tex" => Thps4PcDatTextureFile.Parse(data).Success,
                "mdl" => Thps4PcDatSceneFile.TryParse(data, out _, out _),
                "col" => ColFile.Parse(data).Objects.Length > 0,
                _ => false,
            };
            if (!opens)
            {
                failures.Add(name);
            }
        }

        Assert.Empty(failures);
        Assert.Equal(
            new Dictionary<string, int>
            {
                ["ska"] = 96,
                ["ska|skin"] = 3,
                ["ska|skin|scn"] = 6,
                ["img"] = 71,
                ["mdl"] = 3,
                ["tex"] = 3,
                ["col"] = 3,
            },
            counts);
    }
}
