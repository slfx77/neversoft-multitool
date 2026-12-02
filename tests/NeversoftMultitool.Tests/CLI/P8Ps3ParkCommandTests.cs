// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Tests.CLI;

public sealed class P8Ps3ParkCommandTests(TestPaths paths)
{
    [CorpusFact]
    public async Task OriginalInstallListsNamedParksAndKeepsTheDirectSlumsPackageSelection()
    {
        const string build = "Tony Hawk's Project 8 (2006-10-6, PS3 - Final)";
        var package = paths.FindSampleFile(build, "z_ghetto.pak.ps3");
        Assert.SkipWhen(package is null, "Retail Project 8 PS3 Slums package is unavailable.");
        var install = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(build));
        var token = TestContext.Current.CancellationToken;
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var command = LevelMeshCommand.Create().Parse([install]);
        Assert.Empty(command.Errors);
        var result = await command.InvokeAsync(new InvocationConfiguration
        {
            Output = output,
            Error = error,
            EnableDefaultExceptionHandler = false
        }, token);
        Assert.True(result == 0, error.ToString());
        Assert.Collection(output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries),
            row => Assert.StartsWith("Skate Park\tz_cretepark\t", row, StringComparison.Ordinal),
            row => Assert.StartsWith("Slums\tz_ghetto\t", row, StringComparison.Ordinal),
            row => Assert.StartsWith("Z_Skateshop\tz_skateshop\t", row, StringComparison.Ordinal));

        var project8Bedroom = Path.Combine(Path.GetDirectoryName(package!)!, "z_bedroom.pak.ps3");
        Assert.True(File.Exists(project8Bedroom));
        Assert.False(NamedParkRenderInput.IsScenePackage(project8Bedroom, token));
        Assert.True(NamedParkRenderInput.IsScenePackage(package!, token));
        Assert.Throws<InvalidDataException>(() => NamedParkRenderInput.Open(package!, "Skate Park", token));
        var (scene, archive, inputs, psp) = NamedParkRenderInput.Open(package!, null, token);
        await using var owner = inputs;
        Assert.Null(psp);
        Assert.NotNull(archive);
        var main = Assert.IsType<ArchiveAssetSource>(scene);
        Assert.Same(main, archive.Source);
        Assert.Equal(0x262CFA5Au, main.Entry.PakFullNameChecksum);
    }

    [CorpusFact]
    public async Task SlumsSignUsesItsOriginalDiffuseAlphaReferenceInTheNativePreview()
    {
        const string build = "Tony Hawk's Project 8 (2006-10-6, PS3 - Final)";
        var package = paths.FindSampleFile(build, "z_ghetto.pak.ps3");
        Assert.SkipWhen(package is null, "Retail Project 8 PS3 Slums package is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var (source, _, inputs, _) = NamedParkRenderInput.Open(package!, "Slums", token);
        await using var owner = inputs;
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = "z_ghetto",
            SourceKind = ModelSourceKind.XbxScene,
            CancellationToken = token
        });
        Assert.True(P8Ps3ParkSceneAdapter.TryAdapt(document, source.DisplayName, out var preview, out var reason, token), reason);
        var index = Assert.Single(Enumerable.Range(0, preview.Materials.Count),
            materialIndex => preview.Materials[materialIndex].AlphaMode == SceneAlphaMode.Mask);
        var material = preview.Materials[index];
        Assert.Equal("mat_2531FD0B", material.Name);
        var binding = Assert.IsType<SceneTextureBinding>(material.Texture);
        Assert.Equal(0xBFC0CF89u, document.Textures[binding.ImageIndex].NativeChecksum);
        Assert.Equal(200f / 255f, material.AlphaCutoff);
        Assert.Equal(SceneMaskEdge.Exact, material.MaskEdge);
        Assert.Equal(2, preview.Meshes.SelectMany(mesh => mesh.Primitives).Count(primitive => primitive.MaterialIndex == index));
    }

    [CorpusFact]
    public async Task NamedSkateShopRetainsTheOriginalGeometryAndDiffuseBindings()
    {
        const string build = "Tony Hawk's Project 8 (2006-10-6, PS3 - Final)";
        var package = paths.FindSampleFile(build, "z_skateshop.pak.ps3");
        Assert.SkipWhen(package is null, "Retail Project 8 PS3 Skate Shop package is unavailable.");
        var install = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(build));
        var token = TestContext.Current.CancellationToken;
        var (source, _, inputs, _) = NamedParkRenderInput.Open(install, "Z_Skateshop", token);
        await using var owner = inputs;
        Assert.Equal(0x687DD86Fu, Assert.IsType<ArchiveAssetSource>(source).Entry.PakFullNameChecksum);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = "z_skateshop",
            SourceKind = ModelSourceKind.XbxScene,
            CancellationToken = token
        });
        var native = Assert.IsType<XbxSceneNativeSource>(document.NativeSource);
        Assert.Equal(929, native.Scene.Sectors.Sum(sector => sector.Meshes.Length));
        Assert.True(P8Ps3ParkSceneAdapter.TryAdapt(document, source.DisplayName, out var preview, out var reason, token), reason);
        Assert.Equal(42, preview.Images.Count);
        Assert.Equal(document.TriangleCount, preview.Meshes.Sum(mesh => mesh.Primitives.Sum(primitive => primitive.Indices.Count / 3)));

        var lightIndex = Assert.Single(Enumerable.Range(0, document.Materials.Count),
            index => P8Ps3ParkSceneAdapter.IsSkateShopLight(document.Materials[index]));
        var originalLight = document.Materials[lightIndex];
        var light = preview.Materials[lightIndex];
        Assert.Equal(SceneAlphaMode.Additive, light.AlphaMode);
        Assert.Equal(originalLight.BaseColor, light.BaseColor);
        var binding = Assert.IsType<SceneTextureBinding>(light.Texture);
        Assert.Equal(originalLight.TextureIndex, binding.ImageIndex);
        Assert.Equal(0xE893F0D3u, document.Textures[binding.ImageIndex].NativeChecksum);
        Assert.Null(light.BlendAlphaCutoff);
        Assert.Equal(11, preview.Meshes.SelectMany(mesh => mesh.Primitives)
            .Count(primitive => primitive.MaterialIndex == lightIndex));
        Assert.All(preview.Materials.Where((_, index) => index != lightIndex),
            material => Assert.Equal(SceneAlphaMode.Opaque, material.AlphaMode));
    }
}
