// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.XbxScene;
using SharpGLTF.Schema2;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Core.Models;
using Image = SixLabors.ImageSharp.Image;

namespace NeversoftMultitool.Tests.CLI;

public sealed class Thps4PcSkaterCommandTests(TestPaths paths)
{
    private const string Retail = "Tony Hawk's Pro Skater 4 (2003-7-18, PC - Final)";
    private const uint HoverDeck = 0x8D4ED8E8;

    [CorpusFact]
    public async Task InstallAndProfileListThePlayableJangoAndRejectAnUnknownId()
    {
        var install = FindInstall();
        var profile = FileSystemAssetSource.FindRelativeFile(install, "data/scripts/skater_profile.qb");
        Assert.NotNull(profile);
        var fromInstall = await Invoke("mesh", "skater", install);
        var fromProfile = await Invoke("mesh", "skater", profile);
        Assert.Equal(0, fromInstall.ExitCode);
        Assert.Equal(fromInstall, fromProfile);
        var rows = fromInstall.Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains("jango\tJango Fett", rows);
        Assert.Equal(1, (await Invoke("mesh", "skater", install, "unknown_stock_id")).ExitCode);
    }

    [CorpusFact]
    public async Task NamedDaisyOutfitListsAndExportsAnOriginalAlternateShopAnimation()
    {
        var install = FindInstall();
        const string clip = "Idle_JennaBend";
        var list = await Invoke("mesh", "skater", install, "jenna", "--list-shop-animations");
        Assert.True(list.ExitCode == 0, list.Error);
        var names = list.Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(5, names.Length);
        Assert.Contains(clip, names);

        var output = Directory.CreateTempSubdirectory("nmt-thps4-shop-clip-");
        try
        {
            var rejected = await Invoke("mesh", "skater", install, "jenna", "--shop-animation",
                "Idle_Jango", "-o", output.FullName);
            Assert.Equal(1, rejected.ExitCode);
            Assert.Empty(output.EnumerateFileSystemInfos());
            var token = TestContext.Current.CancellationToken;
            var catalog = Thps4PcSkaterCatalog.Find(install, token);
            Assert.NotNull(catalog);
            var original = Assert.Single(catalog.Entries, actor => actor.Id == "jenna").FindShopClip(clip);
            Assert.NotNull(original);
            var blockedPath = Path.Combine(output.FullName, $"jenna__{clip}.blend");
            File.Copy(original.Path, blockedPath);
            var blocked = await Invoke("mesh", "skater", install, "jenna", "--shop-animation",
                clip, "--format", "both", "-o", output.FullName);
            Assert.Equal(1, blocked.ExitCode);
            Assert.Equal(blockedPath, Assert.Single(output.EnumerateFiles()).FullName);
            File.Delete(blockedPath);

            var result = await Invoke("mesh", "skater", install, "jenna", "--shop-animation",
                "idle_jennabend", "--format", "glb", "-o", output.FullName);
            Assert.True(result.ExitCode == 0, result.Error);
            var model = ModelRoot.Load(Path.Combine(output.FullName, $"jenna__{clip}.glb"));
            var action = Assert.Single(model.LogicalAnimations);
            Assert.Equal(clip, action.Name);
            Assert.Equal(7.033f, action.Duration, 3);
            Assert.Equal(50, model.LogicalSkins[0].JointsCount);
            Assert.Contains(model.LogicalMaterials, material => material.Name.StartsWith("board__", StringComparison.Ordinal));
        }
        finally
        {
            output.Delete(recursive: true);
        }
    }

    [CorpusFact]
    public async Task NamedExportBindsTheHoverBoardAndSavesTheSelectedDeckAndJointTracks()
    {
        var install = FindInstall();
        var expectedDeck = ReadDeck(install);
        var output = Directory.CreateTempSubdirectory("nmt-thps4-shop-");
        try
        {
            var result = await Invoke("mesh", "skater", install, "JANGO", "--format", "glb", "-o", output.FullName);
            Assert.True(result.ExitCode == 0, result.Error);
            var glb = ModelRoot.Load(Path.Combine(output.FullName, "jango.glb"));
            var idle = Assert.Single(glb.LogicalAnimations);
            Assert.Equal("Idle_Jango", idle.Name);
            Assert.Equal(3.8f, idle.Duration, 4);
            Assert.NotEmpty(glb.LogicalSkins);
            var rig = glb.LogicalSkins[0];
            Assert.Equal(50, rig.JointsCount);
            Assert.NotNull(idle.FindRotationChannel(rig.GetJoint(5).Joint));
            Assert.NotNull(idle.FindTranslationChannel(rig.GetJoint(1).Joint));
            var draws = glb.LogicalNodes.Where(n => n.Mesh != null)
                .SelectMany(n => n.Mesh!.Primitives.Select(p => (Node: n, Primitive: p))).ToArray();
            Assert.Contains(draws, draw => draw.Primitive.Material!.Name.StartsWith("body__", StringComparison.Ordinal));
            var board = draws.Where(draw => draw.Primitive.Material!.Name.StartsWith("board__", StringComparison.Ordinal)).ToArray();
            Assert.NotEmpty(board);
            var hasDeck = false;
            foreach (var (node, primitive) in board)
            {
                Assert.NotNull(node.Skin);
                Assert.Equal(50, node.Skin.JointsCount);
                Assert.Same(rig.GetJoint(47).Joint, node.Skin.GetJoint(47).Joint);
                var joints = primitive.GetVertexAccessor("JOINTS_0").AsVector4Array();
                var weights = primitive.GetVertexAccessor("WEIGHTS_0").AsVector4Array();
                for (var vertex = 0; vertex < weights.Count; vertex++)
                {
                    var boardWeight = 0f;
                    for (var slot = 0; slot < 4; slot++)
                        if (joints[vertex][slot] == 47) boardWeight += weights[vertex][slot];
                    Assert.Equal(1f, boardWeight, 5);
                }
                var image = primitive.Material!.FindChannel("BaseColor")?.Texture?.PrimaryImage;
                Assert.NotNull(image);
                hasDeck |= MatchesPixels(image.Content.Content.ToArray(), expectedDeck);
            }
            Assert.True(hasDeck, "The exported Hover board does not use the selected Jango B01 deck artwork.");
        }
        finally
        {
            output.Delete(recursive: true);
        }
    }

    [CorpusFact]
    public void NativeShopPoseUsesTheOriginalHelmetFacingAndB01DeckMaterial()
    {
        var token = TestContext.Current.CancellationToken;
        var install = FindInstall();
        var catalog = Thps4PcSkaterCatalog.Find(install, token);
        Assert.NotNull(catalog);
        var entry = Assert.Single(catalog.Entries, entry => entry.Id == "jango");
        Assert.True(entry.Flipped);
        Assert.Equal("board_hoverskin.dat", Path.GetFileName(entry.BoardPath), ignoreCase: true);
        Assert.Equal("jangoB01img.dat", Path.GetFileName(entry.DeckImagePath), ignoreCase: true);
        Assert.Equal(HoverDeck, entry.DeckTextureChecksum);
        var model = Thps4PcSkaterModel.Load(entry, token);
        Assert.True(XbxShopSkaterSceneAdapter.TryAdapt(model, entry.Id, out var scene, out var reason, token), reason);
        Assert.Equal(50, Assert.Single(scene.Skins).JointNodeIndices.Count);
        Assert.Equal(model.Meshes.Count, scene.Meshes.Count);
        Assert.Equal(model.Materials.Count, scene.Materials.Count);
        var deckMaterial = Assert.Single(model.Materials, material => material.Name.StartsWith("board__", StringComparison.Ordinal) &&
            material.NativeMetadata.OfType<XbxMaterialRenderMetadata>()
                .Any(metadata => metadata.Checksum == 0x3261D329 && metadata.FirstTextureChecksum == HoverDeck));
        var deckIndex = model.Materials.IndexOf(deckMaterial);
        Assert.Contains(scene.Meshes.SelectMany(mesh => mesh.Primitives), primitive => primitive.MaterialIndex == deckIndex);
        var binding = scene.Materials[deckIndex].Texture;
        Assert.NotNull(binding);
        Assert.True(MatchesPixels(scene.Images[binding.Value.ImageIndex].CopyContent(), ReadDeck(install)));
        Assert.False(scene.Materials[deckIndex].Unlit);
        Assert.Equal("Idle_Jango", Assert.Single(scene.Animations).Name);
        var evaluator = ScenePoseEvaluator.CreateRetainingSourceMaterials(scene, token);
        var pose = evaluator.CreateWorkspace(0, token);
        evaluator.EvaluateClip(pose, 0, 0f, token);
        AssertRepeatedJointVertex(pose);

        // Retail body vertex 2493 is the crown of the helmet, fully bound to joint 5.
        // Only the shop clip is mirrored. The retail helmet point stays in its original bind space.
        var crown = Vector3.Transform(new Vector3(-1.9375f, 76.375f, -0.1875f), pose.GetSkinMatrices(0).Span[5]);
        Assert.InRange(Vector3.Distance(crown, new(-3.233798f, 72.560486f, 4.549708f)), 0f, .005f);
        var azimuth = XbxShopSkaterPortrait.FacingAzimuth(pose);
        Assert.NotNull(azimuth);
        Assert.InRange(azimuth.Value, -86f, -85.9f);
        var bounds = ScenePoseBounds.Measure(pose, token);
        Assert.NotNull(bounds);
        Assert.True(XbxShopSkaterPortrait.TryFrame(pose, bounds, 1f, out var portrait, token));
        var faceForward = new Vector3(.069180f, -.192584f, .978839f);
        Assert.True(Vector3.Dot(-portrait.Pose.Forward, faceForward) > .85f);
        var clip = Vector4.Transform(new Vector4(crown, 1), portrait.ViewProjection);
        var crownY = (1 - clip.Y / clip.W) * .5f;
        Assert.InRange(crownY, .015f, .20f);
        Assert.True(portrait.Lens.VerticalExtent < (bounds.Maximum.Y - bounds.Minimum.Y) * .5f);
    }

    private static void AssertRepeatedJointVertex(ScenePoseWorkspace pose)
    {
        // The retail skin splits vertex 1177 across two slots of joint 13. Both contributions must survive.
        var bind = new Vector3(32.25f, 59.75f, -.25f);
        var expected = new Vector3(10.695270f, 34.705140f, 2.229833f);
        for (var instanceIndex = 0; instanceIndex < pose.Instances.Count; instanceIndex++)
        {
            var instance = pose.Instances[instanceIndex];
            var primitive = pose.Document.Meshes[instance.MeshIndex].Primitives[instance.PrimitiveIndex];
            for (var vertex = 0; vertex < primitive.Vertices.Count; vertex++)
            {
                if (primitive.Vertices[vertex].Position != bind)
                {
                    continue;
                }

                var actual = pose.GetWorldPositions(instanceIndex).Span[vertex];
                Assert.InRange(Vector3.Distance(actual, expected), 0f, .005f);
                return;
            }
        }
        Assert.Fail("Jango's posed skin is missing source vertex 1177.");
    }

    private string FindInstall()
    {
        var exe = paths.FindSampleFile(Retail, "Skate4.exe");
        Assert.SkipWhen(exe is null, "The THPS4 Windows retail installation is unavailable.");
        return Path.GetDirectoryName(exe)!;
    }

    private static Ps2Texture ReadDeck(string install)
    {
        var path = FileSystemAssetSource.FindRelativeFile(install, "data/textures/Boards/jangoB01img.dat");
        Assert.NotNull(path);
        var decoded = Thps4PcDatImageFile.Parse(File.ReadAllBytes(path));
        Assert.True(decoded.Success, decoded.ErrorMessage);
        return Assert.Single(decoded.Textures);
    }

    private static bool MatchesPixels(byte[] png, Ps2Texture original)
    {
        using var image = Image.Load<Rgba32>(png);
        if (image.Width != original.Width || image.Height != original.Height) return false;
        Assert.NotNull(original.Pixels);
        var rgba = new byte[original.Pixels.Length];
        image.CopyPixelDataTo(rgba);
        return rgba.AsSpan().SequenceEqual(original.Pixels);
    }

    private static async Task<(int ExitCode, string Output, string Error)> Invoke(params string[] arguments)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var parsed = Program.BuildRootCommand().Parse(arguments);
        Assert.Empty(parsed.Errors);
        var code = await parsed.InvokeAsync(new InvocationConfiguration
        {
            Output = output, Error = error, EnableDefaultExceptionHandler = false
        }, TestContext.Current.CancellationToken);
        return (code, output.ToString(), error.ToString());
    }
}
