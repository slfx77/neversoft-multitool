// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using System.Numerics;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.CLI;

public sealed class ProvingGroundXenParkIntegrationTests(TestPaths paths)
{
    [CorpusFact]
    public async Task RetailInstallListsAndPreparesTheTexturedSkateLounge()
    {
        var install = Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Proving Ground (2007-8-30, X360 - Final)");
        var compressed = Path.Combine(install, "DATA", "COMPRESSED");
        var original = Path.Combine(compressed, "ZONES", "z_crib.pak.xen");
        Assert.SkipWhen(!File.Exists(original), "The retail Xbox 360 Skate Lounge installation is unavailable.");
        var package = ProvingGroundXenParkSource.FindPackage(install);
        Assert.NotNull(package);
        Assert.Equal(package, ProvingGroundXenParkSource.FindPackage(compressed));
        var token = TestContext.Current.CancellationToken;

        using var output = new StringWriter(CultureInfo.InvariantCulture);
        var command = LevelMeshCommand.Create().Parse([install]);
        Assert.Empty(command.Errors);
        var exit = await command.InvokeAsync(new InvocationConfiguration
        {
            Output = output,
            Error = output,
            EnableDefaultExceptionHandler = false
        }, token);
        Assert.True(exit == 0, output.ToString());
        Assert.StartsWith("Your Skate Lounge\tz_crib\t", output.ToString(), StringComparison.Ordinal);

        var (source, archive, inputs, psp) = NamedParkRenderInput.Open(compressed, "Your Skate Lounge", token);
        await using var owner = inputs;
        Assert.Null(psp);
        Assert.NotNull(archive);
        var main = Assert.IsType<ArchiveAssetSource>(source);
        Assert.Same(main, archive.Source);
        Assert.Equal(0x3F19314Au, main.Entry.PakFullNameChecksum);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = main,
            FileName = main.EntryName,
            OutputStem = ProvingGroundXenParkSource.Zone,
            SourceKind = ModelSourceKind.XbxScene,
            CancellationToken = token
        });
        var parsedSource = Assert.IsType<XbxSceneNativeSource>(document.NativeSource);
        var warehouse = Assert.IsType<ProvingGroundWarehousePlacements>(parsedSource.WarehousePlacements);
        Assert.Equal(43, warehouse.Items.Count);
        (string Name, int Count)[] expected =
        [
            ("Bridge Barrier", 2), ("Camera Stand", 1), ("Girder", 2), ("PB Natas", 3),
            ("QP Barrier", 11), ("Slums Dumpster", 4), ("Small Kicker", 19), ("Water Wood", 1)
        ];
        Assert.Equal(expected, warehouse.Items
            .GroupBy(placement => placement.Prop.Name).OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => (group.Key, group.Count())));
        var first = warehouse.Items[0];
        Assert.Equal(0xE4F0D254u, first.Prop.ModelKey);
        Assert.Equal(0, first.PieceIndex);
        Assert.Equal(@"Props\RK_Small_Kicker\RK_Small_Kicker", first.ModelPath);
        Assert.Equal(new Vector3(393.98764f, -0.078196004f, -512.478f), first.Position);
        Assert.Equal(new Vector3(0, -0.707088f, 0), first.OrientationVector);
        var last = warehouse.Items[^1];
        Assert.Equal(0xF30E2F0Fu, last.Prop.ModelKey);
        Assert.Equal(55, last.PieceIndex);
        Assert.Equal(new Vector3(407.85126f, -0.053196f, -525.06525f), last.Position);
        Assert.Equal(new Vector3(0, 0.709459f, 0), last.OrientationVector);
        Assert.True(BlendPackageManifest.FromDocument(document, "lounge.blend").FrameParkOnOpen);
        Assert.True(ProvingGroundXenParkSceneAdapter.TryAdapt(document, main.DisplayName, out var native, out var reason, token), reason);
        Assert.NotNull(native);
        Assert.Equal(ProvingGroundXenParkSceneAdapter.SourceFormat, native.SourceFormat);
        Assert.Equal(18, native.Images.Count);
        Assert.Contains(document.Textures, texture => texture.NativeChecksum == 0x000F5221u);
        Assert.Contains(document.Textures, texture => texture.NativeChecksum == 0x34294183u);
        var primitives = native.Meshes.SelectMany(mesh => mesh.Primitives).ToArray();
        Assert.Equal(63, primitives.Length);
        Assert.Equal(1315, primitives.Sum(primitive => primitive.Indices.Count / 3));
        Assert.All(primitives, primitive => Assert.NotNull(native.Materials[primitive.MaterialIndex!.Value].Texture));
    }
}
