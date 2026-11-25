// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Cas;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene;

public sealed class Thps4Ps2ShopVisibilityTests(TestPaths paths)
{
    [CorpusFact]
    public void HawksCapSuppressesOnlyTheHeadKicksNamedByHisRetailSidecar()
    {
        const string release = "Tony Hawk's Pro Skater 4 (2002-9-30, PS2 - Final)";
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The THPS4 PS2 retail install is unavailable.");
        var directory = Path.Combine(paths.SampleBuildsDir, paths.ResolveBuildName(release), "SKATE4", "Models", "Skater_m");
        byte[] Read(string filename)
        {
            var path = Path.Combine(directory, filename);
            Assert.SkipWhen(!File.Exists(path), $"The retail fixture {filename} is unavailable.");
            return File.ReadAllBytes(path);
        }
        CasPolyRemovalDocument Sidecar(string filename) => CasPolyRemovalFile.Parse(Read(filename), CasPolyRemovalPlatform.Ps2);
        var head = Sidecar("head_hawk.cas.ps2");
        var shirt = Sidecar("shirt_hawk.cas.ps2");
        var cap = Sidecar("hat_capforward.cas.ps2");
        Assert.Equal(0x00401138u, shirt.RemovalMask);
        Assert.Equal(1u, cap.RemovalMask);
        var entries = head.Entries.Cast<CasPs2PolyRemovalEntry>().ToDictionary(entry => entry.VertexReference);
        Assert.Equal(236, entries.Count);

        var scene = Ps2SceneFile.Parse(Read("head_hawk.skin.ps2"));
        var meshes = Assert.Single(scene.MeshGroups).Meshes;
        Assert.Equal([774, 28, 84, 28, 12], meshes.Select(mesh => mesh.Vertices.Length).ToArray());
        var before = meshes.SelectMany(mesh => mesh.Vertices).ToArray();
        Assert.Equal(0, new Thps4Ps2ShopVisibility(head, shirt).Apply(scene, head));
        Assert.Equal(before, meshes.SelectMany(mesh => mesh.Vertices).ToArray());

        var outfit = new Thps4Ps2ShopVisibility(head, shirt, cap);
        Assert.Equal(172, outfit.Apply(scene, head));
        var changedByMesh = new List<int>();
        var corner = 0;
        foreach (var mesh in meshes)
        {
            var changed = 0;
            foreach (var after in mesh.Vertices)
            {
                var original = before[corner];
                if (entries.TryGetValue(corner, out var entry) && (entry.Mask & cap.RemovalMask) != 0)
                {
                    Assert.False(original.IsStripRestart);
                    Assert.True(after.IsStripRestart);
                    Assert.Equal(original.Position, after.Position);
                    Assert.Equal(original.Normal, after.Normal);
                    changed++;
                }
                else
                {
                    Assert.Equal(original, after);
                }
                corner++;
            }
            changedByMesh.Add(changed);
        }
        Assert.Equal([164, 0, 0, 0, 8], changedByMesh);
        Assert.Equal(0, outfit.Apply(scene, head));
    }
}
