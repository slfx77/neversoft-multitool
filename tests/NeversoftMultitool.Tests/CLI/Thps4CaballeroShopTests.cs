// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using SharpGLTF.Schema2;
using Slfx77.Multitool.Core.Models;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.CLI;

public sealed class Thps4CaballeroShopTests(TestPaths paths)
{
    private static readonly int[] JointCounts = [50, 2];
    // Original guitar skin point, evaluated from its own two-joint skeleton and synchronized shop clip.
    private static readonly Vector3 Bind = new(-6.1875f, .8125f, 12.625f);
    private static readonly (float Time, Vector3 Point)[] Controls =
    [
        (0f, new(-8.273380f, 44.456062f, 8.689560f)),
        (.5f, new(-5.055616f, 44.349740f, 12.941340f))
    ];

    [CorpusTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CaballerosGuitarKeepsItsOwnRigAndShopAnimationInPreviewAndGlb(bool ps2)
    {
        var token = TestContext.Current.CancellationToken;
        var source = ps2
            ? paths.FindSampleFile("Tony Hawk's Pro Skater 4 (2002-9-30, PS2 - Final)", "SKATE4.WAD")
            : paths.FindSampleFile("Tony Hawk's Pro Skater 4 (2003-7-18, PC - Final)", "Skate4.exe");
        Assert.SkipWhen(source is null, "The selected THPS4 retail release is unavailable.");
        var install = ps2 ? source : Path.GetDirectoryName(source)!;
        var model = BuildCaballero(install, ps2, token);
        Assert.True(XbxShopSkaterSceneAdapter.TryAdapt(model, "caballero", out var scene, out var reason, token), reason);

        Assert.Equal(JointCounts, scene.Skins.Select(skin => skin.JointNodeIndices.Count));
        Assert.Empty(scene.Skins[0].JointNodeIndices.Intersect(scene.Skins[1].JointNodeIndices));
        var idle = Assert.Single(scene.Animations);
        Assert.Equal("Idle_Caballero1", idle.Name);
        Assert.Equal(80f / 60, idle.DurationSeconds!.Value, 4);
        Assert.Contains(idle.TransformTracks, track => scene.Skins[0].JointNodeIndices.Contains(track.NodeIndex));
        Assert.Contains(idle.TransformTracks, track => scene.Skins[1].JointNodeIndices.Contains(track.NodeIndex));

        var evaluator = ScenePoseEvaluator.CreateRetainingSourceMaterials(scene, token);
        var pose = evaluator.CreateWorkspace(0, token);
        evaluator.EvaluateClip(pose, 0, 0f, token);
        var bounds = ScenePoseBounds.Measure(pose, token);
        Assert.NotNull(bounds);
        Assert.True(XbxShopSkaterPortrait.TryFrame(pose, bounds, 1f, out var portrait, token));
        Assert.InRange(portrait.Lens.VerticalExtent, .01f, (bounds.Maximum.Y - bounds.Minimum.Y) / 2);
        var guitar = pose.Instances.Select((instance, index) => (instance, index))
            .Where(pair => pair.instance.SkinIndex == 1)
            .Select(pair => (Index: pair.index, Draw: scene.Meshes[pair.instance.MeshIndex].Primitives[pair.instance.PrimitiveIndex]))
            .ToArray();
        Assert.Equal(313, guitar.Sum(pair => pair.Draw.Indices.Count / 3));
        var native = guitar.First(pair => pair.Draw.MaterialIndex is int index && IsControlMaterial(scene.Materials[index].Name) &&
            pair.Draw.Vertices.Any(v => v.Position == Bind));
        var vertex = Enumerable.Range(0, native.Draw.Vertices.Count).First(i => native.Draw.Vertices[i].Position == Bind);
        foreach (var (time, expected) in Controls)
        {
            evaluator.EvaluateClip(pose, 0, time, token);
            Assert.InRange(Vector3.Distance(pose.GetWorldPositions(native.Index).Span[vertex], expected), 0f, .005f);
        }

        var output = Directory.CreateTempSubdirectory("nmt-caballero-shop-");
        try
        {
            using var log = new StringWriter();
            var command = Program.BuildRootCommand().Parse(["mesh", "skater", install, "caballero", "--format", "glb", "-o", output.FullName]);
            Assert.Empty(command.Errors);
            var code = await command.InvokeAsync(new InvocationConfiguration { Output = log, Error = log }, token);
            Assert.True(code == 0, log.ToString());
            CheckGlb(ModelRoot.Load(Path.Combine(output.FullName, "caballero.glb")));
        }
        finally
        {
            output.Delete(true);
        }
    }

    private static NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument BuildCaballero(
        string install, bool ps2, CancellationToken token)
    {
        if (ps2)
        {
            using var disc = Thps4Ps2ShopCatalog.TryOpen(install, token);
            Assert.NotNull(disc);
            return Thps4Ps2ShopModel.Build(disc, Assert.Single(disc.Entries, row => row.Id == "caballero"), token);
        }
        var roster = Thps4PcSkaterCatalog.Find(install, token);
        Assert.NotNull(roster);
        return Thps4PcSkaterModel.Load(Assert.Single(roster.Entries, row => row.Id == "caballero"), token);
    }

    private static void CheckGlb(ModelRoot glb)
    {
        var idle = Assert.Single(glb.LogicalAnimations);
        Assert.Equal("Idle_Caballero1", idle.Name);
        Assert.Equal(80f / 60, idle.Duration, 4);
        // Each draw may bind its own skin object. Joint nodes must be shared within each authored rig.
        var rigs = glb.LogicalSkins.GroupBy(skin => skin.JointsCount).ToDictionary(group => group.Key,
            group => group.SelectMany(skin => Enumerable.Range(0, skin.JointsCount).Select(i => skin.GetJoint(i).Joint))
                .ToHashSet());
        Assert.Equal(2, rigs.Count);
        Assert.Equal(50, rigs[50].Count);
        Assert.Equal(2, rigs[2].Count);
        Assert.Empty(rigs[2].Intersect(rigs[50]));
        var guitar = glb.LogicalNodes.Where(node => node is { Mesh: not null, Skin.JointsCount: 2 })
            .SelectMany(node => node.Mesh!.Primitives.Select(draw => (Skin: node.Skin!, Draw: draw))).ToArray();
        Assert.Equal(313, guitar.Sum(pair => pair.Draw.GetTriangleIndices().Count()));
        var selected = guitar.First(pair => IsControlMaterial(pair.Draw.Material!.Name) &&
            pair.Draw.GetVertexAccessor("POSITION").AsVector3Array().Contains(Bind));
        var positions = selected.Draw.GetVertexAccessor("POSITION").AsVector3Array();
        var vertex = Enumerable.Range(0, positions.Count).First(i => positions[i] == Bind);
        var joints = selected.Draw.GetVertexAccessor("JOINTS_0").AsVector4Array()[vertex];
        var weights = selected.Draw.GetVertexAccessor("WEIGHTS_0").AsVector4Array()[vertex];
        foreach (var (time, expected) in Controls)
        {
            var actual = Vector3.Zero;
            for (var slot = 0; slot < 4; slot++)
            {
                if (weights[slot] > 0)
                {
                    var (joint, inverseBind) = selected.Skin.GetJoint((int)joints[slot]);
                    actual += weights[slot] * Vector3.Transform(Bind, inverseBind * joint.GetWorldMatrix(idle, time));
                }
            }
            Assert.InRange(Vector3.Distance(actual, expected), 0f, .005f);
        }
    }

    private static bool IsControlMaterial(string name) =>
        name.EndsWith("__" + (QbChecksum.TryResolve(0xA1B1BFC8) ?? "mat_A1B1BFC8"), StringComparison.Ordinal);
}
