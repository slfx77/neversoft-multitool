// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Texture.XbxScene;
using SharpGLTF.Schema2;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Core.Models;
using Image = SixLabors.ImageSharp.Image;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.CLI;

public sealed class Thps4PcEddieShopTests(TestPaths paths)
{
    private sealed record Sample(string Part, uint Material, Vector3 Bind, Vector3 AtStart, Vector3 AtHalfSecond);

    // Independently evaluated from human.ske, defaultska.dat and Idle_Eddieska.dat. For each original
    // influence, go to bind-local space, apply the scaling.qb vector, then go to animated world space
    // using the opposite track from human.ske and reflecting its local transform across X.
    // Weight and sum those contributions, then apply the authored 1.2 object scale once.
    private static readonly Sample[] Samples =
    [
        // left_bicep + left_collar, with different local scales
        new("body", 0x4F75233F, new(9.4375f, 63.1875f, -2.0625f),
            new(8.379757f, 65.366242f, 7.595766f), new(7.867492f, 66.385451f, 7.543674f)),
        // right_hip + right_knee
        new("body", 0x2EBE523F, new(-10.5f, 25.1875f, -2f),
            new(-28.560616f, 44.521991f, -.525435f), new(-28.519070f, 46.932656f, -.589711f)),
        // board wheel, wholly on joint 48, a child of the animated board joint
        new("board", 0xB04A2810, new(3.4375f, 2.8125f, 10.375f),
            new(.295949f, 3.045620f, -3.789770f), new(.451397f, 3.085213f, -3.789938f))
    ];

    private static readonly (uint Material, string ImageFile)[] BoardArtwork =
    [
        (0x294C84F7, "EddieB01img.dat"),
        (0x294C84FF, "EddieB01img.dat"),
        (0x8748C48C, "GenericG09img.dat")
    ];

    [CorpusFact]
    public void NativeShopUsesTheSelectedScaleDeckGriptapeAndPosedBodyAndBoard()
    {
        var token = TestContext.Current.CancellationToken;
        var install = FindInstall();
        var catalog = Thps4PcSkaterCatalog.Find(install, token);
        Assert.NotNull(catalog);
        var eddie = Assert.Single(catalog.Entries, entry => entry.Id == "eddie");
        Assert.True(eddie.Flipped);
        Assert.Equal("Eddie", eddie.DisplayName);
        Assert.Equal("board_defaultskin.dat", Path.GetFileName(eddie.BoardPath), ignoreCase: true);
        Assert.Equal(0x6A695B0Cu, eddie.DeckTextureChecksum);
        Assert.Equal(0x66D90CE8u, eddie.GriptapeTextureChecksum);
        Assert.NotNull(eddie.BodyShape);
        Assert.Equal(1.2f, eddie.BodyShape.ObjectScale);
        Assert.Equal(new Vector3(.85f, .85f, 1f), eddie.BodyShape.BoneScales[0x4C54D6A3]); // left_collar
        Assert.Equal(new Vector3(.8f, .8f, 1f), eddie.BodyShape.BoneScales[0x9F73267F]); // right_hip

        var model = Thps4PcSkaterModel.Load(eddie, token);
        Assert.True(XbxShopSkaterSceneAdapter.TryAdapt(model, eddie.Id, out var scene, out var reason, token), reason);
        Assert.Equal("Idle_Eddie", Assert.Single(scene.Animations).Name);
        foreach (var (material, imageFile) in BoardArtwork)
        {
            var draw = Assert.Single(scene.Materials, m => m.Name == MaterialName("board", material));
            Assert.NotNull(draw.Texture);
            AssertOriginalImage(install, imageFile, scene.Images[draw.Texture.Value.ImageIndex].CopyContent());
        }

        var evaluator = ScenePoseEvaluator.CreateRetainingSourceMaterials(scene, token);
        var pose = evaluator.CreateWorkspace(0, token);
        foreach (var time in new[] { 0f, .5f })
        {
            evaluator.EvaluateClip(pose, 0, time, token);
            foreach (var sample in Samples)
            {
                var index = Enumerable.Range(0, pose.Instances.Count).Single(i =>
                {
                    var candidate = pose.Instances[i];
                    var primitive = scene.Meshes[candidate.MeshIndex].Primitives[candidate.PrimitiveIndex];
                    return primitive.MaterialIndex is int materialIndex &&
                           scene.Materials[materialIndex].Name == MaterialName(sample.Part, sample.Material);
                });
                var instance = pose.Instances[index];
                var vertices = scene.Meshes[instance.MeshIndex].Primitives[instance.PrimitiveIndex].Vertices;
                var vertex = Enumerable.Range(0, vertices.Count).First(v => vertices[v].Position == sample.Bind);
                AssertPosition(sample, time, pose.GetWorldPositions(index).Span[vertex]);
            }
        }
    }

    [CorpusFact]
    public async Task NamedGlbPreservesBothOriginalImagesAndWorldPositionsThroughTheShopIdle()
    {
        var token = TestContext.Current.CancellationToken;
        var install = FindInstall();
        var output = Directory.CreateTempSubdirectory("nmt-eddie-shop-");
        try
        {
            using var log = new StringWriter();
            var parsed = Program.BuildRootCommand().Parse(["mesh", "skater", install, "EDDIE", "--format", "glb", "-o", output.FullName]);
            Assert.Empty(parsed.Errors);
            var result = await parsed.InvokeAsync(new InvocationConfiguration { Output = log, Error = log }, token);
            Assert.True(result == 0, log.ToString());
            var glb = ModelRoot.Load(Path.Combine(output.FullName, "eddie.glb"));
            var idle = Assert.Single(glb.LogicalAnimations);
            Assert.Equal("Idle_Eddie", idle.Name);
            Assert.Equal(128f / 60, idle.Duration, 4);
            foreach (var (material, imageFile) in BoardArtwork)
            {
                var draw = Assert.Single(glb.LogicalMaterials, m => m.Name == MaterialName("board", material));
                var image = draw.FindChannel("BaseColor")?.Texture?.PrimaryImage;
                Assert.NotNull(image);
                AssertOriginalImage(install, imageFile, image.Content.Content.ToArray());
            }

            var draws = glb.LogicalNodes.Where(n => n.Mesh != null)
                .SelectMany(n => n.Mesh!.Primitives.Select(p => (Node: n, Primitive: p))).ToArray();
            foreach (var sample in Samples)
            {
                var (node, draw) = Assert.Single(draws, d => d.Primitive.Material?.Name == MaterialName(sample.Part, sample.Material));
                Assert.NotNull(node.Skin);
                Assert.Equal(50, node.Skin.JointsCount);
                var vertices = draw.GetVertexAccessor("POSITION").AsVector3Array();
                var vertex = Enumerable.Range(0, vertices.Count).First(v => vertices[v] == sample.Bind);
                var joints = draw.GetVertexAccessor("JOINTS_0").AsVector4Array()[vertex];
                var weights = draw.GetVertexAccessor("WEIGHTS_0").AsVector4Array()[vertex];
                foreach (var time in new[] { 0f, .5f })
                {
                    var world = Vector3.Zero;
                    for (var i = 0; i < 4; i++)
                    {
                        if (weights[i] == 0f) continue;
                        var (joint, inverseBind) = node.Skin.GetJoint((int)joints[i]);
                        var matrix = inverseBind * joint.GetWorldMatrix(idle, time);
                        world += weights[i] * Vector3.Transform(vertices[vertex], matrix);
                    }
                    AssertPosition(sample, time, world);
                }
            }
        }
        finally
        {
            output.Delete(recursive: true);
        }
    }

    [CorpusFact]
    public void AnIdleUnderAnotherShopCaseCannotQualifyEddie()
    {
        var token = TestContext.Current.CancellationToken;
        var install = FindInstall();
        Thps3ProQb ReadScript(string file)
        {
            var path = FileSystemAssetSource.FindRelativeFile(install, "data/scripts/" + file);
            Assert.NotNull(path);
            using var stream = File.OpenRead(path);
            return new Thps3ProQb(QbFile.Parse(stream, file, token, QbDialect.Thps4), token);
        }

        var roster = Thps4PcSkaterRecipe.FindProfiles(ReadScript("skater_profile.qb"), token);
        var eddie = Assert.Single(roster, row => row.Id == "eddie");
        var jango = Assert.Single(roster, row => row.Id == "jango");
        var shop = ReadScript("skateshop.qb");
        var animations = ReadScript("allanims.qb");
        var skeletons = ReadScript("skeleton.qb");
        var ai = shop.Function(QbChecksum.HashLower("SkateshopAI"))!.Value.ToArray();
        var eddieCase = Assert.Single(Enumerable.Range(1, ai.Length - 1),
            i => ai[i - 1].Type == QbTokenType.KeywordCase && Thps3ProQb.Named(ai[i], "eddie"));
        ai[eddieCase].NameChecksum = QbChecksum.HashLower("unrelated_test_character");
        Assert.Null(Thps4PcSkaterRecipe.ReadMotion(eddie, shop, animations, skeletons, token));
        Assert.NotNull(Thps4PcSkaterRecipe.ReadMotion(jango, shop, animations, skeletons, token));
    }

    private string FindInstall()
    {
        var exe = paths.FindSampleFile("Tony Hawk's Pro Skater 4 (2003-7-18, PC - Final)", "Skate4.exe");
        Assert.SkipWhen(exe is null, "The THPS4 Windows retail installation is unavailable.");
        return Path.GetDirectoryName(exe)!;
    }

    private static string MaterialName(string part, uint checksum) =>
        part + "__" + (QbChecksum.TryResolve(checksum) ?? $"mat_{checksum:X8}");

    private static void AssertOriginalImage(string install, string file, byte[] png)
    {
        var path = FileSystemAssetSource.FindRelativeFile(install, "data/textures/Boards/" + file);
        Assert.NotNull(path);
        var decoded = Thps4PcDatImageFile.Parse(File.ReadAllBytes(path));
        Assert.True(decoded.Success, decoded.ErrorMessage);
        var original = Assert.Single(decoded.Textures);
        Assert.NotNull(original.Pixels);
        using var image = Image.Load<Rgba32>(png);
        Assert.Equal(original.Width, image.Width);
        Assert.Equal(original.Height, image.Height);
        var rgba = new byte[original.Pixels.Length];
        image.CopyPixelDataTo(rgba);
        Assert.True(rgba.AsSpan().SequenceEqual(original.Pixels), $"The material pixels differ from {file}.");
    }

    private static void AssertPosition(Sample sample, float time, Vector3 actual)
    {
        var expected = time == 0f ? sample.AtStart : sample.AtHalfSecond;
        Assert.True(Vector3.Distance(actual, expected) <= .005f,
            $"{sample.Part} material {sample.Material:X8}, bind {sample.Bind}, time {time}: expected {expected}, got {actual}.");
    }
}
