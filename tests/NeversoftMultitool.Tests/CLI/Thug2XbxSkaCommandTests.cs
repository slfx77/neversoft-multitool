// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.CLI;

public sealed class Thug2XbxSkaCommandTests(TestPaths paths)
{
    [CorpusFact]
    public async Task TonyBodyUsesHisOwnTextureBankAndOriginalPedestrianIdle()
    {
        const string retail = "Tony Hawk's Underground 2 (2004-10-5, PC - Final)";
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The original THUG2 Windows install is unavailable.");
        var root = Path.Combine(paths.SampleBuildsDir, paths.ResolveBuildName(retail), "Installed",
            "Tony Hawk's Underground 2", "Game", "Data");
        Assert.SkipUnless(Directory.Exists(root), "The original THUG2 Windows install is unavailable.");
        var skin = FileSystemAssetSource.FindRelativeFile(root, "models/Skater_Pro/Skater_Hawk.skin.xbx");
        var rig = FileSystemAssetSource.FindRelativeFile(root, "skeletons/THPS6_Human.ske.xbx");
        var clip = FileSystemAssetSource.FindRelativeFile(root, "anims/Ped_M_Idles/Ped_M_Idle1.ska.xbx");
        Assert.NotNull(skin);
        Assert.NotNull(rig);
        Assert.NotNull(clip);
        var output = Directory.CreateTempSubdirectory("nmt-thug2-ska-");
        try
        {
            var command = Program.BuildRootCommand().Parse(["ska", clip, "--skin", skin, "--ske", rig,
                "--format", "glb", "-o", output.FullName]);
            Assert.Empty(command.Errors);
            Assert.Equal(0, await command.InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false },
                TestContext.Current.CancellationToken));
            var model = ModelRoot.Load(Path.Combine(output.FullName, "Ped_M_Idle1.glb"));
            Assert.NotEmpty(model.LogicalImages);
            var nodes = model.LogicalNodes.Where(node => node.Mesh is not null).ToArray();
            Assert.NotEmpty(nodes);
            Assert.All(nodes, node =>
            {
                Assert.NotNull(node.Skin);
                Assert.Equal(50, node.Skin.JointsCount);
                Assert.All(node.Mesh!.Primitives, primitive =>
                {
                    Assert.NotNull(primitive.GetVertexAccessor("JOINTS_0"));
                    Assert.NotNull(primitive.GetVertexAccessor("WEIGHTS_0"));
                });
            });
            // The source head vertex stores (1023, 0, 0) and first joint 28.
            // A spurious fourth weight would leave half the head at the rig root.
            var headPosition = new Vector3(2.8125f, 70.375f, 4.25f);
            var headCopies = 0;
            foreach (var primitive in nodes.SelectMany(node => node.Mesh!.Primitives))
            {
                var positions = primitive.GetVertexAccessor("POSITION").AsVector3Array();
                var joints = primitive.GetVertexAccessor("JOINTS_0").AsVector4Array();
                var weights = primitive.GetVertexAccessor("WEIGHTS_0").AsVector4Array();
                for (var i = 0; i < positions.Count; i++)
                {
                    if (positions[i] == headPosition)
                    {
                        headCopies++;
                        Assert.NotNull(primitive.Material.FindChannel("BaseColor")?.Texture);
                        Assert.Equal(28f, joints[i].X);
                        Assert.Equal(Vector4.UnitX, weights[i]);
                    }
                }
            }
            Assert.True(headCopies > 0, "Missing Tony's source head vertex.");
            var action = Assert.Single(model.LogicalAnimations);
            Assert.Equal("Ped_M_Idle1", action.Name);
            Assert.Equal(1.966667f, action.Duration, 4);

            // Original loose idle keys: head at tick 36, pelvis at tick 14.
            // The pelvis translation is a delta over the THPS6 human bind.
            var binding = nodes[0].Skin!;
            var head = binding.GetJoint(28).Joint.GetCurveSamplers(action).GetLocalTransform(0.6f).Matrix;
            Assert.True(Matrix4x4.Decompose(head, out _, out var rotation, out _));
            var expected = new Quaternion(-0.008361816f, 0.008178711f, 0.01953125f, 0.99974084f);
            Assert.True(Math.Abs(Quaternion.Dot(expected, rotation)) > 0.999999f);
            var pelvis = binding.GetJoint(1).Joint.GetCurveSamplers(action).GetLocalTransform(7f / 30f).Matrix.Translation;
            Assert.True(Vector3.Distance(new Vector3(-0.34375f, -0.1875f, 39.32831f), pelvis) < 0.002f);
        }
        finally
        {
            output.Delete(recursive: true);
        }
    }
}
