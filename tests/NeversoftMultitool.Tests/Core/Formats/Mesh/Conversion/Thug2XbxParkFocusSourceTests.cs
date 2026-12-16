// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using Slfx77.Multitool.Core.Models;
using SourceDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class Thug2XbxParkFocusSourceTests(TestPaths paths)
{
    private const string Xbox = "Tony Hawk's Underground 2 (2004-8-25, Xbox - Final)";
    private const string Windows = "Tony Hawk's Underground 2 (2004-10-5, PC - Final)";
    private const string WindowsData = "Installed/Tony Hawk's Underground 2/Game/Data/";
    private const string TempPrefix = "nmt-thug2-dj-focus-";

    [CorpusTheory]
    [InlineData(Xbox, "data/pre/DJscn/levels/DJ/DJ.scn.xbx")]
    [InlineData(Windows, WindowsData + "levels/DJ/DJ.scn.xbx")]
    public void LooseMenuSceneUsesItsOriginalDownhillJamCourse(string release, string relative)
    {
        var path = SampleFile(release, relative);
        var token = TestContext.Current.CancellationToken;
        var park = Assert.Single(Thug2XbxParkCatalog.Read(path, token), static row => row.LevelStem == "DJ");
        Assert.Equal(path, park.ScenePath);
        var source = new FileSystemAssetSource(path);
        AssertDownhillJamCourse(park, source, ParseDj(source, token), token);
    }

    [CorpusFact]
    public void PackedSceneRequiresItsOwnLevelQbAndKeepsTheCompleteDownhillJamGeometry()
    {
        var scenePackage = SampleFile(Xbox, "data/pre/DJscn.prx");
        var menuPackage = SampleFile(Xbox, "data/pre/qb_scripts.prx");
        var djScriptPackage = SampleFile(Xbox, "data/pre/DJ_scripts.prx");
        var trainingScriptPackage = SampleFile(Xbox, "data/pre/TR_scripts.prx");
        var extractedDjQb = SampleFile(Xbox, "data/pre/DJ_scripts/levels/DJ/DJ.qb");
        var token = TestContext.Current.CancellationToken;
        var temp = Directory.CreateTempSubdirectory(TempPrefix);
        try
        {
            var pre = temp.CreateSubdirectory("data/pre");
            var selected = Path.Combine(pre.FullName, "DJscn.prx");
            File.Copy(scenePackage, selected);
            File.Copy(menuPackage, Path.Combine(pre.FullName, "qb_scripts.prx"));
            var extracted = pre.CreateSubdirectory("DJ_scripts/levels/DJ");
            File.Copy(extractedDjQb, Path.Combine(extracted.FullName, "DJ.qb"));

            var backend = ArchiveAssetBackend.TryOpen(selected);
            Assert.NotNull(backend);
            using var owner = backend.FileSystem;
            Assert.True(Thug2XbxPackedParkCatalog.TryResolvePackage(backend, out var selectedPark, token));
            Assert.NotNull(selectedPark);
            var park = selectedPark.Park;
            var source = selectedPark.LevelSource;
            var document = ParseDj(source, token);
            // An extracted DJ mirror exists throughout. Only the selected packed installation's DJ member counts.
            Assert.Null(Thug2XbxParkFocusSource.Measure(park, source, document, token));
            var packedScriptPath = Path.Combine(pre.FullName, "DJ_scripts.prx");
            File.Copy(trainingScriptPackage, packedScriptPath);
            Assert.Null(Thug2XbxParkFocusSource.Measure(park, source, document, token));
            File.Copy(djScriptPackage, packedScriptPath, overwrite: true);
            AssertDownhillJamCourse(park, source, document, token);
        }
        finally
        {
            TestDirectoryCleanup.Delete(temp.FullName, Path.GetTempPath(), TempPrefix);
        }
    }

    private static void AssertDownhillJamCourse(IThug2XbxPark park, AssetSource source, SourceDocument document,
        CancellationToken token)
    {
        var triangles = document.TriangleCount;
        var course = Thug2XbxParkFocusSource.Measure(park, source, document, token);
        Assert.NotNull(course);
        // Extrema of the indexed retail main geometry after excluding the five water-handler nodes for framing.
        Assert.Equal(new Vector3(-3172.375f, -5561f, -12803.125f), course.Minimum);
        Assert.Equal(new Vector3(7441.25f, 576.9375f, 7118.8125f), course.Maximum);
        Assert.True(Thug2XbxParkSceneAdapter.TryAdapt(document, source.DisplayName, out var scene, out var reason, token), reason);
        var mainTriangles = scene.Meshes.Where(static mesh => mesh.Name.StartsWith("level__", StringComparison.Ordinal))
            .Sum(CountTriangles);
        // Without the 720 of the goals and puddles that a script shows later.
        Assert.Equal(6907, mainTriangles);
        Assert.True(triangles > mainTriangles);
        Assert.Equal(triangles, scene.Meshes.Sum(CountTriangles));

        var evaluator = ScenePoseEvaluator.CreateRetainingSourceGeometry(scene, useSourceCoordinates: true, cancellationToken: token);
        var pose = evaluator.CreateWorkspace(scene.DefaultSceneIndex, token);
        evaluator.EvaluateRest(pose, token);
        var presentation = ScenePresentationWorkspace.CreateForPose(pose, token);
        var whole = presentation.MeasurePreviewBounds(pose, token);
        Assert.NotNull(whole);
        var courseSpan = course.Maximum - course.Minimum;
        var wholeSpan = whole.Maximum - whole.Minimum;
        Assert.True(courseSpan.X < wholeSpan.X / 4 && courseSpan.Z < wholeSpan.Z / 4);
    }

    private static int CountTriangles(SceneMesh mesh) => mesh.Primitives.Sum(static draw => draw.Indices.Count / 3);

    private static SourceDocument ParseDj(AssetSource source, CancellationToken token) => new MeshModelParser().Parse(
        new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = "DJ",
            SourceKind = ModelSourceKind.XbxScene,
            CancellationToken = token
        });

    private string SampleFile(string release, string relative)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The THUG2 retail builds are unavailable.");
        var root = Path.Combine(paths.SampleBuildsDir, paths.ResolveBuildName(release));
        var file = FileSystemAssetSource.FindRelativeFile(root, relative);
        Assert.SkipWhen(file is null, $"Original THUG2 source unavailable: {relative}");
        return file;
    }
}
