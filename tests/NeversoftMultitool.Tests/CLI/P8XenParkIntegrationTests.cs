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

    [CorpusTheory]
    [InlineData("z_skateshop", 0x687DD86Fu, 129, 5150, 0)]
    [InlineData("z_cretepark", 0x344C4166u, 373, 15535, 1)]
    [InlineData("z_citypark", 0xF8F44D9Bu, 395, 23415, 0)]
    [InlineData("z_ghetto", 0x262CFA5Au, 1343, 24917, 2)]
    public async Task LevelUsesItsOwnCollisionInThePreparedScene(string zone, uint ownerKey,
        int surfaces, int triangles, int spheres)
    {
        const string build = "Tony Hawk's Project 8 (2006-11-7, X360 - Final)";
        var package = paths.FindSampleFile(build, zone + ".pak.xen");
        Assert.SkipWhen(package is null, $"Retail Project 8 Xbox 360 {zone} is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var (source, _, inputs, _) = NamedParkRenderInput.Open(package, zone, token);
        await using var owner = inputs;
        var main = Assert.IsType<ArchiveAssetSource>(source);
        Assert.Equal(ownerKey, main.Entry.PakFullNameChecksum);
        Assert.True(CollisionOverlayResolver.HasSupportedCompanion(main, main.EntryName, ModelSourceKind.XbxScene, token));
        var bank = P8XenParkSource.FindTextureBank(main, token);
        Assert.NotNull(bank);
        Assert.False(ConsoleHavokLevelCollision.HasSupportedCompanion(bank, token));

        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = main,
            FileName = main.EntryName,
            SourceKind = ModelSourceKind.XbxScene,
            OutputStem = zone,
            IncludeCollisionOverlay = true,
            CancellationToken = token
        });
        var overlay = Assert.Single(document.NativeMetadata.OfType<CollisionOverlayRenderMetadata>());
        Assert.Equal(surfaces, overlay.ObjectCount);
        Assert.Equal(triangles, overlay.TriangleCount);
        Assert.Equal(spheres, overlay.HavokSpheres.Count);
        var sourceCollision = Assert.Single(document.Meshes, mesh => mesh.Name == CollisionGeometryWriter.OverlayName);
        Assert.Equal(triangles, Assert.Single(sourceCollision.Primitives).TriangleCount);
        Assert.True(P8XenParkSceneAdapter.TryAdapt(document, main.DisplayName, out var native, out var reason, token), reason);
        Assert.NotNull(native);
        var preparedCollision = Assert.Single(native.Meshes, mesh => mesh.Name == CollisionGeometryWriter.OverlayName);
        Assert.Equal(overlay.TriangleCount, Assert.Single(preparedCollision.Primitives).Indices.Count / 3);
    }

    [CorpusTheory]
    [InlineData("z_bedroom", "z_bedroom_00356000.mdl.xen", 0xAB0B6E29u, 0)]
    [InlineData("z_skateshop", "E5CBB959.mdl.xen", 0x687DD86Fu, 5150)]
    public async Task ExpandedMainUsesItsExactOriginalParkCompanions(string zone, string memberName, uint ownerKey,
        int overlayTriangles)
    {
        const string build = "Tony Hawk's Project 8 (2006-11-7, X360 - Final)";
        var package = paths.FindSampleFile(build, zone + ".pak.xen");
        Assert.SkipWhen(package is null, "The original park package is unavailable.");
        var path = Path.Combine(Path.GetDirectoryName(package)!, zone + ".pak", memberName);
        Assert.SkipWhen(!File.Exists(path), "The expanded original park is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var (loose, archive, inputs, _) = NamedParkRenderInput.Open(path, zone, token);
        await using var owner = inputs;
        Assert.Null(archive);
        Assert.Equal(path, Assert.IsType<FileSystemAssetSource>(loose).FileSystemPath);
        var main = P8XenParkSource.TryOpen(package, token);
        using var originalOwner = main?.Backend.FileSystem;
        Assert.NotNull(main);
        Assert.Equal(ownerKey, main.Entry.PakFullNameChecksum);
        Assert.Equal(P8XenParkSource.GetDisplayName(main, token), P8XenParkSource.GetDisplayName(loose, token));
        Assert.Equal(overlayTriangles != 0, ConsoleHavokLevelCollision.HasSupportedCompanion(loose, token));

        var altered = loose.ReadBytes();
        altered[0] ^= 1;
        Assert.Null(P8XenParkSource.GetDisplayName(loose, token, altered));

        var packedDocument = Parse(main);
        var looseDocument = Parse(loose);
        Assert.Equal(packedDocument.TriangleCount, looseDocument.TriangleCount);
        Assert.Equal(packedDocument.Materials.Select(material => material.Name),
            looseDocument.Materials.Select(material => material.Name));
        Assert.True(Assert.IsType<XbxSceneNativeSource>(looseDocument.NativeSource).IsP8XenPark);
        Assert.Equal(overlayTriangles, looseDocument.NativeMetadata.OfType<CollisionOverlayRenderMetadata>()
            .Sum(overlay => overlay.TriangleCount));
        Assert.True(P8XenParkSceneAdapter.TryAdapt(looseDocument, loose.DisplayName, out _, out var reason, token), reason);

        ModelDocument Parse(AssetSource scene) => new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = scene,
            FileName = scene.EntryName,
            SourceKind = ModelSourceKind.XbxScene,
            OutputStem = zone,
            IncludeCollisionOverlay = true,
            CancellationToken = token
        });
    }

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
