using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class Thps3ProTextureSamplerTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData("ollie", "CS_NH_tramp_pants.png", 1, SceneTextureFilter.Linear)]
    [InlineData("thomas", "CS_NH_thomas_head.png", 6, SceneTextureFilter.Nearest)]
    public void MaterialsSharingADictionaryTextureUseItsSampler(string id, string name, int differingRequest,
        SceneTextureFilter expected)
    {
        const string build = "Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)";
        var roster = Path.Combine(paths.SampleBuildsDir ?? "", paths.ResolveBuildName(build), "SKATE3", "Scripts", "skater_profile.qb");
        Assert.SkipWhen(!File.Exists(roster), "Retail THPS3 PS2 roster unavailable.");
        var source = new FileSystemAssetSource(roster);
        var token = TestContext.Current.CancellationToken;
        var model = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source, FileName = source.EntryName, OutputStem = id, SourceKind = ModelSourceKind.RenderWareDff,
            Thps3SkaterId = id, CancellationToken = token
        });
        var native = Assert.IsType<RenderWareDffNativeSource>(model.NativeSource);
        var originals = native.Clump.Geometries.SelectMany(g => g.Materials).Where(m => m.TextureName == name).ToArray();
        Assert.Equal(2, originals.Length);
        Assert.Contains(originals, m => m.TextureSampler!.FilterMode == differingRequest);

        Assert.True(DffPs2SkinSceneAdapter.TryAdapt(model, source.DisplayName, out var scene, out var reason, token), reason);
        var matches = scene.Materials.Where(m => m.Name == name).ToArray();
        Assert.Equal(originals.Length, matches.Length);
        foreach (var material in matches)
        {
            var sampler = scene.Samplers[Assert.IsType<SceneTextureBinding>(material.Texture).SamplerIndex];
            Assert.Equal(new SceneSampler(SceneTextureWrap.Repeat, SceneTextureWrap.Repeat, expected, expected), sampler);
        }
    }
}
