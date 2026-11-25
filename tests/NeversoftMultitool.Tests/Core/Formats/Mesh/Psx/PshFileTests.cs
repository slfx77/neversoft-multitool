using System.Text;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psx;

public class PshFileTests(TestPaths paths)
{
    private IEnumerable<string> FindHawk2Files(string name)
    {
        if (paths.SampleBuildsDir is not { } builds) yield break;

        var retail = paths.ResolveBuildName("Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)");
        var preferred = Path.Combine(builds, retail, "CD", name);
        if (File.Exists(preferred)) yield return preferred;

        var search = new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, RecurseSubdirectories = true };
        foreach (var path in Directory.EnumerateFiles(builds, name, search))
        {
            if (path != preferred) yield return path;
        }
    }

    private string? FindHawk2Psh() => FindHawk2Files("hawk2.psh").FirstOrDefault();

    [Fact]
    public void Parse_Hawk2Psh_ReturnsCorrectBoneCount()
    {
        var pshPath = FindHawk2Psh();
        Assert.SkipWhen(pshPath == null, "hawk2.psh not found in sample builds");

        var psh = PshFile.Parse(pshPath);

        Assert.NotNull(psh);
        // hawk2.psh has 19 entries (indices 0-18): pelvis, legs, torso, arms, head, board, wheels
        Assert.Equal(19, psh.Bones.Count);
    }

    [Fact]
    public void Parse_Hawk2Psh_PelvisIsRoot()
    {
        var pshPath = FindHawk2Psh();
        Assert.SkipWhen(pshPath == null, "hawk2.psh not found in sample builds");

        var psh = PshFile.Parse(pshPath);
        Assert.NotNull(psh);

        var pelvis = psh.Bones.FirstOrDefault(b => b.Index == 0);
        Assert.NotNull(pelvis);
        Assert.Contains("pelvis", pelvis.Name);
        Assert.Null(pelvis.ParentName); // Scene Root → null
    }

    [Fact]
    public void Parse_Hawk2Psh_ChildBonesHaveCorrectParents()
    {
        var pshPath = FindHawk2Psh();
        Assert.SkipWhen(pshPath == null, "hawk2.psh not found in sample builds");

        var psh = PshFile.Parse(pshPath);
        Assert.NotNull(psh);

        // Index 1 = right shoe, parent = right shin
        var shoe = psh.Bones.FirstOrDefault(b => b.Index == 1);
        Assert.NotNull(shoe);
        Assert.Contains("right_shoe", shoe.Name);
        Assert.NotNull(shoe.ParentName);
        Assert.Contains("right_shin", shoe.ParentName);

        // Index 16 = board, parent = Scene Root (null)
        var board = psh.Bones.FirstOrDefault(b => b.Index == 16);
        Assert.NotNull(board);
        Assert.Contains("board", board.Name);
        Assert.Null(board.ParentName);
    }

    [Fact]
    public void GetBoneName_ReturnsLowercasedName()
    {
        var pshPath = FindHawk2Psh();
        Assert.SkipWhen(pshPath == null, "hawk2.psh not found in sample builds");

        var psh = PshFile.Parse(pshPath);
        Assert.NotNull(psh);

        var name = psh.GetBoneName(0);
        Assert.NotNull(name);
        Assert.Equal(name, name.ToLowerInvariant()); // All lowercase
        Assert.Contains("pelvis", name);
    }

    [Fact]
    public void FindCompanion_ForHawk2Psx_ReturnsPshFile()
    {
        var search = new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive };
        var psx = FindHawk2Files("hawk2.psx").FirstOrDefault(path =>
            Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "hawk2.psh", search).Any());
        Assert.SkipWhen(psx == null, "No hawk2.psh companion found alongside hawk2.PSX");
        var psh = Assert.IsType<PshFile>(PshFile.FindCompanion(psx));
        Assert.True(psh.Bones.Count > 0);
    }

    [Fact]
    public void Parse_NonexistentFile_ReturnsNull()
    {
        var result = PshFile.Parse(Path.Combine(Path.GetTempPath(), "nonexistent", "fake.psh"));
        Assert.Null(result);
    }

    [Fact]
    public void Parse_NegativeOnlyBoneIndex_ReturnsNull()
    {
        var data = Encoding.ASCII.GetBytes(
            "#define TESTPART_BAD -1\n" +
            "//   parent: Scene Root\n");

        Assert.Null(PshFile.Parse(data));
    }

    [Fact]
    public void Parse_MixedNegativeAndZeroIndices_KeepsOnlyZero()
    {
        var data = Encoding.ASCII.GetBytes(
            "#define TESTPART_BAD -1\n" +
            "//   parent: Scene Root\n" +
            "#define TESTPART_ROOT 0\n" +
            "//   parent: Scene Root\n");

        var parsed = Assert.IsType<PshFile>(PshFile.Parse(data));

        var bone = Assert.Single(parsed.Bones);
        Assert.Equal("root", bone.Name);
        Assert.Equal(0, bone.Index);
        Assert.Null(bone.ParentName);
        Assert.Null(parsed.GetBoneName(-1));
    }

    [Fact]
    public void FindCompanion_FilenameOnlyPath_UsesCurrentDirectory()
    {
        var stem = $"nmt-psh-{Guid.NewGuid():N}";
        var companionName = stem + ".psh";
        var companionPath = Path.GetFullPath(companionName);

        try
        {
            File.WriteAllText(
                companionPath,
                "#define TESTPART_ROOT 0" + Environment.NewLine +
                "//   parent: Scene Root" + Environment.NewLine);

            var parsed = PshFile.FindCompanion(stem + ".psx");

            var bone = Assert.Single(Assert.IsType<PshFile>(parsed).Bones);
            Assert.Equal("root", bone.Name);
            Assert.Equal(0, bone.Index);
            Assert.Null(bone.ParentName);
        }
        finally
        {
            File.Delete(companionPath);
        }
    }
}
