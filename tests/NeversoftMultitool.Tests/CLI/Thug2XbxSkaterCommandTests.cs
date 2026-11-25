// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Texture.XbxScene;
using SharpGLTF.Schema2;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Core.Models;
using Image = SixLabors.ImageSharp.Image;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.CLI;

public sealed class Thug2XbxSkaterCommandTests(TestPaths paths)
{
    private const string Windows = "Tony Hawk's Underground 2 (2004-10-5, PC - Final)";
    private const string Xbox = "Tony Hawk's Underground 2 (2004-8-25, Xbox - Final)";
    private static readonly string[] ExpectedRoster = ["hawk", "burnquist", "koston", "margera", "mullen", "muska",
        "sheckler", "vallely", "weeman", "benfranklin", "bullfighter", "graffititagger", "shrimpvendor",
        "jester", "skater_shrek", "cod_soldier"];
    private static readonly int[] ExpectedBoardJoints = [46, 47, 48, 49];
    private static readonly Vector3 TonyHeadVertex = new(2.8125f, 70.375f, 4.25f);

    [CorpusTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NamedCommandListsSixteenFixedFrontEndSkaters(bool packed)
    {
        var input = Input(packed);
        var (code, output, error) = await Invoke("mesh", "skater", input);
        Assert.True(code == 0, error);
        var rows = output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(ExpectedRoster,
            rows.Select(row => row.Split('\t')[0]));
        Assert.Equal("hawk\tTony Hawk", rows[0]);
        Assert.Equal("cod_soldier\tC.o.D. Soldier", rows[^1]);
        foreach (var chooser in new[] { "custom", "Ped" })
        {
            Assert.Equal(1, (await Invoke("mesh", "skater", input, chooser)).Code);
        }
    }

    [CorpusFact]
    public async Task OriginalXboxPackageExportsTonysWeightedHeadAndEquippedBoardArtwork()
    {
        var input = Input(true);
        var output = Directory.CreateTempSubdirectory("nmt-thug2-named-hawk-");
        try
        {
            var (code, _, error) = await Invoke("mesh", "skater", input, "HAWK", "--format", "glb", "-o", output.FullName);
            Assert.True(code == 0, error);
            var glb = ModelRoot.Load(Path.Combine(output.FullName, "hawk.glb"));
            var action = Assert.Single(glb.LogicalAnimations);
            Assert.Equal("Ped_M_Idle1", action.Name);
            Assert.Equal(118f / 60, action.Duration, 4);
            Assert.NotEmpty(glb.LogicalSkins);
            var rig = glb.LogicalSkins[0];
            Assert.Equal(50, rig.JointsCount);
            Assert.NotNull(action.FindRotationChannel(rig.GetJoint(28).Joint));
            Assert.NotNull(action.FindTranslationChannel(rig.GetJoint(1).Joint));
            var headCopies = 0;
            var boardJoints = new HashSet<int>();
            foreach (var node in glb.LogicalNodes.Where(node => node.Mesh is not null))
            {
                Assert.NotNull(node.Skin);
                Assert.Equal(rig.JointsCount, node.Skin.JointsCount);
                for (var joint = 0; joint < rig.JointsCount; joint++)
                {
                    Assert.Same(rig.GetJoint(joint).Joint, node.Skin.GetJoint(joint).Joint);
                }
                foreach (var draw in node.Mesh!.Primitives)
                {
                    var board = draw.Material!.Name.StartsWith("board__", StringComparison.Ordinal);
                    var positions = draw.GetVertexAccessor("POSITION").AsVector3Array();
                    var joints = draw.GetVertexAccessor("JOINTS_0").AsVector4Array();
                    var weights = draw.GetVertexAccessor("WEIGHTS_0").AsVector4Array();
                    for (var vertex = 0; vertex < positions.Count; vertex++)
                    {
                        if (board)
                        {
                            for (var lane = 0; lane < 4; lane++)
                            {
                                if (weights[vertex][lane] > 0f)
                                {
                                    boardJoints.Add((int)joints[vertex][lane]);
                                }
                            }
                        }
                        else if (positions[vertex] == TonyHeadVertex)
                        {
                            headCopies++;
                            Assert.Equal(28f, joints[vertex].X);
                            Assert.Equal(Vector4.UnitX, weights[vertex]);
                        }
                    }
                }
            }
            Assert.True(headCopies > 0, "Missing Tony's original single-joint head vertex.");
            Assert.Equal(ExpectedBoardJoints, boardJoints.Order().ToArray());

            var package = FileSystemAssetSource.FindRelativeFile(Path.GetDirectoryName(input)!, "skaterparts.prx");
            Assert.NotNull(package);
            AssertBoardArt(glb, package, 0xC739121A, "textures/boards/BH_hawk01.img.xbx");
            AssertBoardArt(glb, package, 0x591D2FDF, "textures/boards/Tape_Hawk_01.img.xbx");
        }
        finally
        {
            output.Delete(recursive: true);
        }
    }

    [CorpusFact]
    public void WindowsShopHidesTheEquippedBoardAndFramesThePosedHead()
    {
        var token = TestContext.Current.CancellationToken;
        var catalog = Thug2XbxSkaterCatalog.Read(Input(false), token);
        Assert.NotNull(catalog);
        var profile = Assert.Single(catalog.FixedSkaters, profile => profile.Id == "hawk");
        var chooser = Assert.Single(catalog.Menu, entry => entry.OpensPedMenu);
        Assert.Throws<ArgumentException>(() => Thug2XbxSkaterModel.Build(catalog, chooser, token));
        var model = Thug2XbxSkaterModel.Build(catalog, profile, token);
        Assert.Contains(model.Meshes, mesh => mesh.Name.StartsWith("board__", StringComparison.Ordinal));
        Assert.True(XbxShopSkaterSceneAdapter.TryAdapt(model, profile.Id, out var scene, out var reason, token), reason);
        Assert.Equal("THUG2 skater", scene.SourceFormat);
        Assert.Contains(scene.Meshes, mesh => mesh.Name.StartsWith("body__", StringComparison.Ordinal));
        Assert.DoesNotContain(scene.Meshes, mesh => mesh.Name.StartsWith("board__", StringComparison.Ordinal));
        Assert.Equal(50, Assert.Single(scene.Skins).JointNodeIndices.Count);
        Assert.Equal("Ped_M_Idle1", Assert.Single(scene.Animations).Name);
        var evaluator = ScenePoseEvaluator.CreateRetainingSourceMaterials(scene, token);
        var pose = evaluator.CreateWorkspace(0, token);
        evaluator.EvaluateClip(pose, 0, .6f, token);
        var fullBounds = ScenePoseBounds.Measure(pose, token);
        Assert.NotNull(fullBounds);
        Assert.True(XbxShopSkaterPortrait.TryFrame(pose, fullBounds, 1f, out var frame, token));
        Assert.True(frame.Lens.VerticalExtent < (fullBounds.Maximum.Y - fullBounds.Minimum.Y) * .5f);
        var headTransform = pose.GetSkinMatrices(0).Span[28];
        var front = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitZ, headTransform));
        Assert.True(Vector3.Dot(-frame.Pose.Forward, front) > .85f);
        var head = Vector3.Transform(TonyHeadVertex, headTransform);
        var projected = Vector4.Transform(new Vector4(head, 1), frame.ViewProjection);
        Assert.InRange(projected.X / projected.W, -1f, 1f);
        Assert.InRange(projected.Y / projected.W, -1f, 1f);
    }

    private static void AssertBoardArt(ModelRoot glb, string package, uint materialKey, string member)
    {
        var materialName = "board__" + (QbChecksum.TryResolve(materialKey) ?? $"mat_{materialKey:X8}");
        var material = Assert.Single(glb.LogicalMaterials, value => value.Name == materialName);
        Assert.Contains(glb.LogicalMeshes.SelectMany(mesh => mesh.Primitives), primitive => primitive.Material == material);
        var embedded = material.FindChannel("BaseColor")?.Texture?.PrimaryImage;
        Assert.NotNull(embedded);
        var token = TestContext.Current.CancellationToken;
        var bytes = Thug2XbxPrxPackage.Read(package, backend => Thug2XbxPackedParkCatalog.Unique(backend, member, token)?.ReadBytes(), token);
        Assert.NotNull(bytes);
        var decoded = XbxImgFile.Parse(bytes);
        Assert.True(decoded.Success, decoded.ErrorMessage);
        var original = Assert.Single(decoded.Textures);
        Assert.NotNull(original.Pixels);
        using var image = Image.Load<Rgba32>(embedded.Content.Content.ToArray());
        Assert.Equal(original.Width, image.Width);
        Assert.Equal(original.Height, image.Height);
        var actual = new byte[original.Pixels.Length];
        image.CopyPixelDataTo(actual);
        Assert.True(actual.AsSpan().SequenceEqual(original.Pixels), member);
    }

    private string Input(bool packed)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Original THUG2 builds are unavailable.");
        var root = Path.Combine(paths.SampleBuildsDir, paths.ResolveBuildName(packed ? Xbox : Windows));
        Assert.SkipUnless(Directory.Exists(root), $"The original THUG2 {(packed ? "Xbox" : "Windows")} build is unavailable.");
        if (!packed)
        {
            return Path.Combine(root, "Installed", "Tony Hawk's Underground 2", "Game");
        }
        var path = FileSystemAssetSource.FindRelativeFile(root, "data/pre/qb_scripts.prx");
        Assert.NotNull(path);
        return path;
    }

    private static async Task<(int Code, string Output, string Error)> Invoke(params string[] arguments)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var parsed = Program.BuildRootCommand().Parse(arguments);
        Assert.Empty(parsed.Errors);
        var code = await parsed.InvokeAsync(new InvocationConfiguration
        {
            Output = output,
            Error = error,
            EnableDefaultExceptionHandler = false
        }, TestContext.Current.CancellationToken);
        return (code, output.ToString(), error.ToString());
    }
}
