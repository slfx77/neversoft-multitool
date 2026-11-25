// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.CLI;

public sealed class Thps4PcSkinnedAnimationCommandTests(TestPaths paths)
{
    private const string Retail = "Tony Hawk's Pro Skater 4 (2003-7-18, PC - Final)";

    [CorpusFact]
    public async Task AnimalClipDoesNotProduceAnUnanimatedSkater()
    {
        var skeleton = paths.FindSampleFile(Retail, "human.ske");
        Assert.SkipWhen(skeleton is null, "THPS4 Windows retail install unavailable.");
        var data = Directory.GetParent(skeleton)!.Parent!.FullName;
        var skin = FileSystemAssetSource.FindRelativeFile(data, "models/Skater_Secret/skater_jangoskin.dat");
        var clip = FileSystemAssetSource.FindRelativeFile(data, "anims/anl_goat/defaultska.dat");
        Assert.NotNull(skin);
        Assert.NotNull(clip);
        var output = Directory.CreateTempSubdirectory("nmt-thps4-animated-");
        try
        {
            var parsed = Program.BuildRootCommand().Parse(["ska", clip, "--skin", skin, "--ske", skeleton, "-o", output.FullName]);
            Assert.Empty(parsed.Errors);
            Assert.Equal(1, await parsed.InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false },
                TestContext.Current.CancellationToken));
            Assert.Empty(output.EnumerateFiles());
        }
        finally
        {
            output.Delete(recursive: true);
        }
    }

    [CorpusTheory]
    [InlineData("jango", "Idle_Jango", 3.8f)]
    [InlineData("eddie", "Idle_Eddie", 2.13333f)]
    [InlineData("jenna", "Idle_JennaPose1", 3.33333f)]
    public async Task SelectedShopIdleExportsWithTheTexturedPlayableSkin(string actor, string idle, float duration)
    {
        var skeleton = paths.FindSampleFile(Retail, "human.ske");
        Assert.SkipWhen(skeleton is null, "THPS4 Windows retail install unavailable.");
        var data = Directory.GetParent(skeleton)!.Parent!.FullName;
        var skin = FileSystemAssetSource.FindRelativeFile(data, $"models/Skater_Secret/skater_{actor}skin.dat");
        var clip = FileSystemAssetSource.FindRelativeFile(data, $"anims/skateshop/{idle}ska.dat");
        Assert.NotNull(skin);
        Assert.NotNull(clip);
        var output = Directory.CreateTempSubdirectory("nmt-thps4-animated-");
        try
        {
            var parsed = Program.BuildRootCommand().Parse(["ska", clip, "--skin", skin, "--ske", skeleton,
                "--format", "glb", "-o", output.FullName]);
            Assert.Empty(parsed.Errors);
            Assert.Equal(0, await parsed.InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false },
                TestContext.Current.CancellationToken));
            var model = ModelRoot.Load(Path.Combine(output.FullName, idle + ".glb"));
            Assert.NotEmpty(model.LogicalSkins);
            var firstSkin = model.LogicalSkins[0];
            Assert.All(model.LogicalSkins, skinBinding =>
            {
                Assert.Equal(50, skinBinding.JointsCount);
                for (var index = 0; index < skinBinding.JointsCount; index++)
                    Assert.Same(firstSkin.GetJoint(index).Joint, skinBinding.GetJoint(index).Joint);
            });
            var action = Assert.Single(model.LogicalAnimations);
            Assert.Equal(idle, action.Name);
            Assert.Equal(duration, action.Duration, 3);
            Assert.NotEmpty(model.LogicalImages);
            var meshNodes = model.LogicalNodes.Where(node => node.Mesh != null).ToArray();
            Assert.All(meshNodes, node => Assert.NotNull(node.Skin));
            var primitives = meshNodes.SelectMany(node => node.Mesh!.Primitives
                .Select(primitive => (Skin: node.Skin!, Primitive: primitive))).ToArray();
            Assert.NotEmpty(primitives);
            Assert.All(primitives, binding =>
            {
                Assert.NotNull(binding.Primitive.GetVertexAccessor("JOINTS_0"));
                Assert.NotNull(binding.Primitive.GetVertexAccessor("WEIGHTS_0"));
            });
            if (actor == "jango")
            {
                // Independently decoded from retail skater_jangoskin.dat, human.ske and the
                // default and idle DAT keys. This export preserves the game's Y-up axes and units.
                // Vertex 1073 belongs to joint 18. Vertex 0 blends joints 3 and 2 across the chest.
                AssertFirstPosePosition(action, primitives, new(37.625f, 61f, -1.6875f),
                    new(12.312106f, 33.195145f, 4.003125f));
                AssertFirstPosePosition(action, primitives, new(0f, 54.1875f, 5.9375f),
                    new(2.091701f, 49.784660f, 5.626494f));
            }
        }
        finally
        {
            output.Delete(recursive: true);
        }
    }

    private static void AssertFirstPosePosition(Animation action, (Skin Skin, MeshPrimitive Primitive)[] primitives,
        Vector3 sourcePosition, Vector3 expectedPosition)
    {
        var matches = 0;
        foreach (var (skin, primitive) in primitives)
        {
            var positions = primitive.GetVertexAccessor("POSITION").AsVector3Array();
            var joints = primitive.GetVertexAccessor("JOINTS_0").AsVector4Array();
            var weights = primitive.GetVertexAccessor("WEIGHTS_0").AsVector4Array();
            for (var index = 0; index < positions.Count; index++)
            {
                // The exporter can reorder vertices and split UV seams. All copies of these
                // two source positions carry the same weights in the retail skin.
                if (positions[index] != sourcePosition) continue;
                matches++;
                var actual = Vector3.Zero;
                for (var slot = 0; slot < 4; slot++)
                {
                    var weight = weights[index][slot];
                    if (weight == 0f) continue;
                    var (joint, inverseBind) = skin.GetJoint((int)joints[index][slot]);
                    var transform = inverseBind * joint.GetWorldMatrix(action, 0f);
                    actual += weight * Vector3.Transform(positions[index], transform);
                }
                Assert.True(Vector3.Distance(actual, expectedPosition) < 0.005f,
                    $"Jango vertex {sourcePosition} at the first idle key: expected {expectedPosition}, got {actual}.");
            }
        }
        Assert.True(matches > 0, $"Jango's exported skin is missing source vertex {sourcePosition}.");
    }
}
