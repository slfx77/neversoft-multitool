// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using System.Numerics;
using NeversoftMultitool.CLI;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.CLI;

public sealed class Project8PspSkaterCommandTests(TestPaths paths)
{
    private const string Final = "Tony Hawk's Project 8 (2006-10-15, PSP - Final)";
    private const string Revision = "Tony Hawk's Project 8 (2007-2-17, PSP - Rev1)";

    [CorpusTheory]
    [InlineData(Final)]
    [InlineData(Revision)]
    public async Task RetailInstallAndWadListTheSameStockBodiesAndAdmitTheOwnedPose(string build)
    {
        var (folder, wad) = Sources(build);
        var loose = await Run(folder);
        var packed = await Run(wad);
        Assert.True(loose.Code == 0, loose.Error);
        Assert.True(packed.Code == 0, packed.Error);
        Assert.Equal(loose.Output, packed.Output);
        string[] expected = [
            "hawk\tTony Hawk", "adams\tLyn-z Adams Hawkins", "burnquist\tBob Burnquist", "dollin\tDustin Dollin",
            "huston\tNyjah Huston", "margera\tBam Margera", "mullen\tRodney Mullen", "rodriguez\tPaul Rodriguez",
            "sheckler\tRyan Sheckler", "song\tDaewon Song", "vallely\tMike Vallely", "williams\tStevie Williams",
            "0x8c666dd4\tTravis Barker", "0x7366aba6\tChristian Hosoi", "0xf5bd5eb3\tKevin Staab", "zombie\tZombie",
            "0x64211e9c\tJason Lee"];
        Assert.Equal(expected, loose.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r')));

        var token = TestContext.Current.CancellationToken;
        foreach (var input in new[] { folder, wad })
        {
            var options = new MeshRenderOptions(input, null, 96, null, 0, null, null, null, null)
            {
                SkaterId = "burnquist",
                AnimationTimeSeconds = 0.5f
            };
            MeshRenderCommand.Validate(options, token);
            Assert.Throws<ArgumentException>(() => MeshRenderCommand.Validate(options with { AnimationPath = "other.ska" }, token));
            Assert.Throws<ArgumentException>(() => MeshRenderCommand.Validate(options with { EntryPath = "qb.pak.psp" }, token));
            Assert.Throws<ArgumentException>(() => MeshRenderCommand.Validate(options with { TexturePath = wad }, token));
        }
    }

    [CorpusFact]
    public async Task NamedWadExportKeepsTheOriginalRigScaleAndSelectionClip()
    {
        var (_, wad) = Sources(Revision);
        var destination = Directory.CreateTempSubdirectory("nmt-project8-psp-skater-");
        try
        {
            await CheckExport("HUSTON", "huston.glb", .77f);
            await CheckExport("VALLELY", "vallely.glb", .98f);
            var unknown = await Run(wad, "unknown_skater", "--format", "glb", "-o", destination.FullName);
            Assert.Equal(1, unknown.Code);
            Assert.Contains("unknown_skater", unknown.Error, StringComparison.Ordinal);
            Assert.Equal(2, destination.GetFiles().Length);
        }
        finally
        {
            destination.Delete(recursive: true);
        }

        async Task CheckExport(string id, string fileName, float scale)
        {
            var result = await Run(wad, id, "--format", "glb", "-o", destination.FullName);
            Assert.True(result.Code == 0, result.Error);
            var file = Assert.Single(destination.GetFiles(fileName));
            var model = ModelRoot.Load(file.FullName);
            Assert.Contains(model.LogicalSkins, skin => skin.JointsCount == 52);
            Assert.Equal("Pro_Idle04a", Assert.Single(model.LogicalAnimations).Name);
            Assert.NotEmpty(model.LogicalTextures);
            var expectedScale = Matrix4x4.CreateScale(scale);
            Assert.Contains(model.LogicalNodes, node => node.LocalMatrix == expectedScale);
        }
    }

    private (string Folder, string Wad) Sources(string build)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Project 8 PSP samples unavailable.");
        var folder = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(build));
        var wad = Path.Combine(folder, "PSP_GAME", "USRDIR", "datap.wad");
        Assert.SkipWhen(!File.Exists(wad), "The original Project 8 PSP WAD is unavailable.");
        return (folder, wad);
    }

    private static async Task<(int Code, string Output, string Error)> Run(params string[] args)
    {
        var parsed = Program.BuildRootCommand().Parse(["mesh", "skater", .. args]);
        Assert.Empty(parsed.Errors);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var code = await parsed.InvokeAsync(new InvocationConfiguration
        {
            Output = output,
            Error = error,
            EnableDefaultExceptionHandler = false
        }, TestContext.Current.CancellationToken);
        return (code, output.ToString(), error.ToString());
    }
}
