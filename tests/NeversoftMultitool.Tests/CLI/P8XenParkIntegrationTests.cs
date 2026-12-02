// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.CLI;

public sealed class P8XenParkIntegrationTests(TestPaths paths)
{
    private static readonly string[] AdmittedZones =
    [
        "z_bedroom", "z_cartoon", "z_center", "z_citypark", "z_cretepark", "z_factory",
        "z_funpark", "z_ghetto", "z_houses", "z_inschool", "z_outschool", "z_parking", "z_shops",
        "z_skateshop", "z_training"
    ];

    [CorpusFact]
    public async Task OriginalInstallListsEveryAdmittedPrimaryAndSelectsItsOwnTextureBank()
    {
        var install = Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Project 8 (2006-11-7, X360 - Final)");
        var firstPackage = P8XenParkSource.FindPackage(install);
        Assert.SkipWhen(firstPackage is null, "Retail Project 8 Xbox 360 park packages are unavailable.");
        var token = TestContext.Current.CancellationToken;
        var catalog = P8XenParkSource.FindCatalog(install, token);
        Assert.Equal(AdmittedZones, catalog.Select(park => park.Zone).Order(StringComparer.Ordinal).ToArray());
        Assert.All(catalog, park => Assert.Equal(park, Assert.Single(P8XenParkSource.FindCatalog(park.Package, token))));

        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var errors = new StringWriter(CultureInfo.InvariantCulture);
        var command = LevelMeshCommand.Create().Parse([install]);
        Assert.Empty(command.Errors);
        var exit = await command.InvokeAsync(new InvocationConfiguration
        {
            Output = output,
            Error = errors,
            EnableDefaultExceptionHandler = false
        }, token);
        Assert.True(exit == 0, errors.ToString());
        Assert.Equal(catalog.Select(park => $"{park.Name}\t{park.Zone}\t{park.MemberName}"),
            output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));

        var inside = Assert.Single(catalog, park => park.Zone == "z_inschool");
        var outside = Assert.Single(catalog, park => park.Zone == "z_outschool");
        Assert.Equal("School", inside.Name);
        Assert.Equal(inside.Name, outside.Name);
        Assert.Throws<InvalidDataException>(() => NamedParkRenderInput.Open(install, "School", token));

        var houses = Assert.Single(catalog, park => park.Zone == "z_houses");
        Assert.Equal("Suburbia", houses.Name);
        var (source, archive, inputs, _) = NamedParkRenderInput.Open(install, "Suburbia", token);
        await using var owner = inputs;
        var main = Assert.IsType<ArchiveAssetSource>(source);
        Assert.NotNull(archive);
        Assert.Same(main, archive.Source);
        Assert.Equal(0x9E077C42u, main.Entry.PakFullNameChecksum);
        Assert.Equal(houses.Name, P8XenParkSource.GetDisplayName(main, token));
        var bank = P8XenParkSource.FindTextureBank(main, token);
        Assert.NotNull(bank);
        Assert.Same(main.Backend, bank.Backend);
        Assert.Equal(0x39C67810u, bank.Entry.PakFullNameChecksum);
        Assert.Null(P8XenParkSource.GetDisplayName(bank, token));

        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = main,
            FileName = main.EntryName,
            OutputStem = houses.Zone,
            SourceKind = ModelSourceKind.XbxScene,
            CancellationToken = token
        });
        Assert.True(document.TriangleCount > 60_000);
        Assert.True(P8XenParkSceneAdapter.TryAdapt(document, main.DisplayName, out var native, out var reason, token), reason);
        Assert.NotNull(native);
        Assert.Equal(P8XenParkSceneAdapter.SourceFormat, native.SourceFormat);
    }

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
