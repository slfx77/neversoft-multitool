// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using System.Numerics;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Nds;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.CLI;

public sealed class NdsLaterSkaterActionsTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData("Tony Hawk's Downhill Jam (2006-10-24, DS - Final)", "Tony Hawk's Downhill Jam (USA).nds",
        "Downhill Jam", 231, 56, 2)]
    [InlineData("Tony Hawk's Proving Ground (2007-10-15, DS - Final)", "Tony Hawk's Proving Ground (USA).nds",
        "Proving Ground", 214, 57, 4)]
    public async Task StockGameplayActionUsesTheSameClockForEveryComponent(
        string build, string filename, string game, int indexedClips, int physicalFrames, int partCount)
    {
        var cartridge = paths.FindSampleFile(build, filename);
        Assert.SkipWhen(cartridge is null, "The original Nintendo DS cartridge is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("nmt-ds-later-action-");
        try
        {
            var list = await Invoke(cartridge, "--list-nds-animations", "-o", directory.FullName);
            Assert.Equal(Enumerable.Range(0, indexedClips).Select(index => index.ToString(CultureInfo.InvariantCulture)),
                list.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
            Assert.Empty(directory.GetFileSystemInfos());

            await Invoke(cartridge, "--nds-animation", "7", "--format", "glb", "-o", directory.FullName);
            var exported = Assert.Single(directory.GetFiles());
            Assert.Equal("hawk_clip_007.glb", exported.Name);
            var model = ModelRoot.Load(exported.FullName);
            var action = Assert.Single(model.LogicalAnimations);
            Assert.Equal(game + " clip 7", action.Name);

            NdsCartridgeInputs.Run(inputs =>
            {
                var roster = Assert.IsType<NdsSkaterRoster>(NdsSkaterRoster.Open(cartridge, inputs, token));
                var parts = roster.Select("hawk").UncompressedParts!;
                Assert.Equal(partCount, parts.Count);
                foreach (var part in parts)
                {
                    AssertPart(part, model, action, physicalFrames, token);
                }
                return true;
            });
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void AssertPart(NdsSkaterCatalog.UncompressedPart part, ModelRoot model, Animation action,
        int physicalFrames, CancellationToken token)
    {
        using var bank = part.Animation.OpenRead(token);
        Assert.True(NdsUncompressedAnimationBank.TryReadClip(bank, 7, out var raw, token));
        Assert.Equal(physicalFrames, raw.FrameCount);
        var authored = new NdsAnimationFile(raw.FrameCount, InJointOrder(raw.Rotations), InJointOrder(raw.Translations),
            InJointOrder(raw.Scales));
        var geometryBytes = part.Mesh.ReadBytes();
        var rigBytes = part.Bones.ReadBytes();
        Assert.True(NdsGeometryFile.TryParseValidated(geometryBytes, out var geometry));
        Assert.True(NdsGeometryFile.TryParseValidated(rigBytes, out var rig));
        var drawing = new NdsAnimatedDrawing(geometryBytes, geometry, rigBytes, rig);

        var node = Assert.Single(model.LogicalNodes, candidate => candidate.Mesh?.Name == part.Prefix + "mesh_000");
        var skin = Assert.IsType<Skin>(node.Skin);
        var joints = Enumerable.Range(0, skin.JointsCount).Select(skin.GetJoint).Select(pair => pair.Joint).ToHashSet();
        var rotations = action.Channels.Where(channel => channel.TargetNodePath == PropertyPath.rotation
                                                        && joints.Contains(channel.TargetNode)).ToArray();
        Assert.NotEmpty(rotations);
        foreach (var rotation in rotations)
        {
            var sampler = rotation.GetRotationSampler();
            Assert.Equal(AnimationInterpolationMode.STEP, sampler.InterpolationMode);
            Assert.Equal(Enumerable.Range(0, 57).Select(frame => frame / 30f), sampler.GetLinearKeys().Select(key => key.Key));
        }

        var primitive = Assert.Single(node.Mesh!.Primitives);
        var positions = primitive.GetVertexAccessor("POSITION").AsVector3Array();
        var jointIndices = primitive.GetVertexAccessor("JOINTS_0").AsVector4Array();
        foreach (var frame in new[] { 0, 28, 56 })
        {
            var originalFrame = Math.Min(frame, physicalFrames - 1);
            var expected = drawing.ReadPose(authored, originalFrame).Groups.First(group => group.Indices.Count > 0).Vertices;
            foreach (var i in new[] { 0, positions.Count / 2, positions.Count - 1 })
            {
                var (joint, inverseBind) = skin.GetJoint((int)jointIndices[i].X);
                var actual = Vector3.Transform(positions[i], inverseBind * joint.GetWorldMatrix(action, frame / 30f));
                Assert.Contains(expected, vertex => Vector3.Distance(actual,
                    new Vector3(vertex.Position.X, vertex.Position.Z, -vertex.Position.Y)) < .001f);
            }
        }
    }

    private static NdsAnimationKey[][] InJointOrder(NdsUncompressedAnimationBank.Channel[] channels) =>
        channels.OrderBy(static channel => channel.JointId).Select(static channel => channel.Samples).ToArray();

    private static async Task<string> Invoke(string cartridge, params string[] options)
    {
        var parsed = Program.BuildRootCommand().Parse(["mesh", "skater", cartridge, "hawk", .. options]);
        Assert.Empty(parsed.Errors);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var code = await parsed.InvokeAsync(new InvocationConfiguration { Output = output, Error = error },
            TestContext.Current.CancellationToken);
        Assert.True(code == 0, error.ToString());
        return output.ToString();
    }
}
