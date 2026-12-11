// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class DhjWiiStartupModelsTests(TestPaths paths)
{
    [CorpusFact]
    public void HongKong06InstancesTheTaxisAndPlacesTheCivicWheelsFromTheOriginalHierarchy()
    {
        var root = Path.Combine(paths.SampleBuildsDir ?? "",
            paths.ResolveBuildName("Tony Hawk's Downhill Jam (2006-11-19, Wii - Final)"));
        var dictionary = Path.Combine(root, "pak", "languages", "textdict.pak.ngc");
        Assert.SkipUnless(File.Exists(dictionary), "The original Downhill Jam Wii install is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var section = DhjWiiZoneSection.Open(root, "Z_HK06", token);
        var nodes = DhjWiiZoneNodes.Read(section, token);
        var names = DhjWiiGhostAssets.ReadDictionary(dictionary, token);
        using var archive = ArchiveFileSystem.TryOpen(section.PackagePath);
        Assert.NotNull(archive);
        var owner = Assert.IsType<ArchiveAssetBackend>(ArchiveAssetBackend.TryBorrowLegacy(archive));
        var document = new ModelDocument { Name = "Z_HK06" };
        document.Scenes.Add(new ModelScene { Name = "Z_HK06" });
        DhjWiiStartupModels.Append(document, owner, "Z_HK06", nodes, names, token);

        var placements = document.Scenes[0].RootNodeIndices.Select(index => document.Nodes[index]).ToArray();
        Assert.Equal(8, placements.Length);
        var civic = Assert.Single(placements, node => node.Name == "Z_HK06__startup_vehicle_453_A46F60C5");
        Assert.Equal(new Vector3(-14662.005859375f, -13837.4677734375f, 38987.421875f), civic.Transform.Translation);
        var expectedRotation = Matrix4x4.CreateRotationY(-1.3940800428390503f);
        Assert.Equal(expectedRotation.M13, civic.Transform.M13, 5);
        var parts = civic.ChildNodeIndices.Select(index => document.Nodes[index]).ToArray();
        CheckWheel(parts, "6E2F434E", 29.85529f);
        CheckWheel(parts, "F72612F4", -29.85529f);

        var taxis = placements.Where(node => node != civic).ToArray();
        var template = taxis[0].ChildNodeIndices.Select(index => document.Nodes[index].MeshIndex).ToArray();
        Assert.NotEmpty(template);
        Assert.All(taxis, taxi => Assert.Equal(template, taxi.ChildNodeIndices.Select(index => document.Nodes[index].MeshIndex)));
        var children = placements.SelectMany(node => node.ChildNodeIndices).ToArray();
        Assert.Equal(children.Length, children.Distinct().Count());
        Assert.All(placements, parent => Assert.All(parent.ChildNodeIndices,
            index => Assert.StartsWith(parent.Name + "__", document.Nodes[index].Name, StringComparison.Ordinal)));
        Assert.Contains(document.Materials, material => material.TextureIndex.HasValue);
        Assert.NotEmpty(document.Textures);
        Assert.All(document.Textures, texture => Assert.True(texture.PngBytes is { Length: > 8 }));

        var gatedCivic = nodes[453] with { CreatedAtStart = false };
        var gated = new ModelDocument { Name = "Conditional vehicle" };
        DhjWiiStartupModels.Append(gated, owner, "Z_HK06", [gatedCivic], names, token);
        Assert.Empty(gated.Nodes);
        Assert.Empty(gated.Meshes);
    }

    private static void CheckWheel(ModelNode[] parts, string checksum, float x)
    {
        var wheels = parts.Where(node => node.Name.EndsWith("sector_" + checksum, StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(wheels);
        var expected = new Vector3(x, 14.04013f, 114.49033f);
        Assert.All(wheels, part => Assert.InRange(Vector3.Distance(expected, part.Transform.Translation), 0f, 0.001f));
    }
}
