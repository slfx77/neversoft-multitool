// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.CLI;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.CLI;

public sealed class PspRemixSkaterCommandTests(TestPaths paths)
{
    private const string Game = "Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)";

    [CorpusFact]
    public async Task InstallAndOriginalWadListTheSameModelsAndAdmitTheStandingClip()
    {
        var (folder, wad) = Sources();
        var loose = await Run(folder);
        var packed = await Run(wad);
        Assert.True(loose.Code == 0, loose.Error);
        Assert.True(packed.Code == 0, packed.Error);
        Assert.Equal(loose.Output, packed.Output);
        Assert.Contains("hawk\tTony Hawk", loose.Output, StringComparison.Ordinal);
        var token = TestContext.Current.CancellationToken;
        foreach (var input in new[] { folder, wad })
        {
            var options = new MeshRenderOptions(input, null, 96, null, 0, null, null, null, null)
            {
                SkaterId = "hawk", AnimationTimeSeconds = 0.5f
            };
            MeshRenderCommand.Validate(options, token);
            Assert.Throws<ArgumentException>(() => MeshRenderCommand.Validate(options with { AnimationPath = "other.ska" }, token));
        }
    }

    [CorpusFact]
    public async Task NamedWadExportUsesTheActualSkinnedOutfitAndCanonicalId()
    {
        var (_, wad) = Sources();
        var destination = Directory.CreateTempSubdirectory("nmt-psp-remix-skater-");
        try
        {
            var result = await Run(wad, "HAWK", "--format", "glb", "-o", destination.FullName);
            Assert.True(result.Code == 0, result.Error);
            var file = Assert.Single(destination.GetFiles("*.glb"));
            Assert.Equal("hawk.glb", file.Name);
            var model = ModelRoot.Load(file.FullName);
            Assert.Contains(model.LogicalSkins, skin => skin.JointsCount == 50);
            Assert.Equal("Ped_M_Idle1", Assert.Single(model.LogicalAnimations).Name);
            Assert.NotEmpty(model.LogicalTextures);
            var missing = await Run(wad, "no_such_skater", "--format", "glb", "-o", destination.FullName);
            Assert.Equal(1, missing.Code);
            Assert.Contains("no_such_skater", missing.Error, StringComparison.Ordinal);
            Assert.Single(destination.GetFiles());
        }
        finally
        {
            destination.Delete(recursive: true);
        }
    }

    private (string Folder, string Wad) Sources()
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Remix PSP samples unavailable.");
        var folder = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(Game));
        var wad = Path.Combine(folder, "PSP_GAME", "USRDIR", "datap.wad");
        Assert.SkipWhen(!File.Exists(wad), "The original Remix PSP WAD is unavailable.");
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
            Output = output, Error = error, EnableDefaultExceptionHandler = false
        }, TestContext.Current.CancellationToken);
        return (code, output.ToString(), error.ToString());
    }
}
