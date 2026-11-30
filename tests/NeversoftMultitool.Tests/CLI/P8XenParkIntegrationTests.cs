// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.CLI;

public sealed class P8XenParkIntegrationTests(TestPaths paths)
{
    [CorpusFact]
    public async Task OriginalInstallListsAndPreparesItsNamedVertexColorPark()
    {
        var install = Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Project 8 (2006-11-7, X360 - Final)");
        var package = P8XenParkSource.FindPackage(install);
        Assert.SkipWhen(package is null, "Retail Project 8 Xbox 360 Skate Park package is unavailable.");
        var token = TestContext.Current.CancellationToken;

        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var errors = new StringWriter(CultureInfo.InvariantCulture);
        var command = LevelMeshCommand.Create().Parse([install]);
        Assert.Empty(command.Errors);
        var exit = await command.InvokeAsync(new InvocationConfiguration
        {
            Output = output, Error = errors, EnableDefaultExceptionHandler = false
        }, token);
        Assert.True(exit == 0, errors.ToString());
        Assert.StartsWith("Skate Park\tz_cretepark\t", output.ToString(), StringComparison.Ordinal);

        var (source, archive, inputs, psp) = NamedParkRenderInput.Open(package, "Skate Park", token);
        await using var owner = inputs;
        Assert.Null(psp);
        Assert.NotNull(archive);
        var main = Assert.IsType<ArchiveAssetSource>(source);
        Assert.Same(main, archive.Source);
        Assert.Equal(0x344C4166u, main.Entry.PakFullNameChecksum);
        Assert.True(P8XenParkSource.IsMain(main, token));
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = main, FileName = main.EntryName, OutputStem = P8XenParkSource.Zone,
            SourceKind = ModelSourceKind.XbxScene, CancellationToken = token
        });
        Assert.True(BlendPackageManifest.FromDocument(document, "park.blend").FrameParkOnOpen);
        Assert.True(P8XenParkSceneAdapter.TryAdapt(document, main.DisplayName, out var native, out var reason, token), reason);
        Assert.NotNull(native);
        Assert.Equal(P8XenParkSceneAdapter.SourceFormat, native.SourceFormat);
        Assert.Empty(native.Images);
        var triangles = native.Meshes.Sum(mesh => mesh.Primitives.Sum(primitive => primitive.Indices.Count / 3));
        Assert.True(triangles > 0);
        Assert.Equal(document.TriangleCount, triangles);
    }
}
