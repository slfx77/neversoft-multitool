using System.Buffers.Binary;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.CLI;

public sealed class MeshCommandPspPakTests(TestPaths paths)
{
    private const string FinalBuild = "Tony Hawk's Project 8 (2006-10-14, PSP - Final)";

    [Fact]
    public void Execute_GaragePackageExportsExactlyTwoAuthoredWeightedSkins()
    {
        var pak = RequireFixture(
            "cutscenes", "cf_legarage", "psp", "cf_legarage_main", "cf_legarage_main.pak.psp");
        using var testDirectory = new TestDirectory();
        var output = Path.Combine(testDirectory.Path, "garage");

        Assert.Equal(0, Execute(pak, output));

        var glbs = Directory.GetFiles(output, "*.glb", SearchOption.AllDirectories);
        Assert.Equal(new[] { "0000D9C0.glb", "0001B010.glb" }, glbs
            .Select(static file => Path.GetFileName(file))
            .Order(StringComparer.OrdinalIgnoreCase));
        foreach (var glb in glbs)
            AssertWeightedSkin(glb, expectedJoints: 52);
        AssertReleased(pak);
    }

    [Fact]
    public void Execute_SchoolPackageUsesSameBuildProfileForItsSingleWeightedSkin()
    {
        var pak = RequireFixture("worlds", "worldzones", "z_inschool", "z_inschool.pak.psp");
        var qbPak = RequireFixture("pak", "qb.pak.psp");
        var qbPab = RequireFixture("pak", "qb.pab.psp");
        using var testDirectory = new TestDirectory();
        var output = Path.Combine(testDirectory.Path, "school");

        Assert.Equal(0, Execute(pak, output));

        var glb = Assert.Single(Directory.GetFiles(output, "*.glb", SearchOption.AllDirectories));
        Assert.Equal("0001A4F0.glb", Path.GetFileName(glb));
        AssertWeightedSkin(glb, expectedJoints: 15);
        AssertReleased(pak);
        AssertReleased(qbPak);
        AssertReleased(qbPab);
    }

    [Fact]
    public void Execute_UnsupportedValidPspPakDoesNotCreateOutput()
    {
        using var testDirectory = new TestDirectory();
        var pak = WriteUnownedPak(testDirectory.Path);
        var output = Path.Combine(testDirectory.Path, "output");
        var backend = ArchiveAssetBackend.TryOpen(pak);
        Assert.NotNull(backend);
        try
        {
            Assert.Equal(ArchiveAssetType.Pak, backend.Type);
            Assert.Single(backend.Entries);
        }
        finally
        {
            backend.FileSystem.Dispose();
        }

        Assert.Equal(1, Execute(pak, output));
        Assert.False(Directory.Exists(output));
        AssertReleased(pak);
    }

    [Fact]
    public void Execute_PspPakRejectsExternalSkeletonOverrideBeforeOutput()
    {
        using var testDirectory = new TestDirectory();
        var pak = WriteUnownedPak(testDirectory.Path);
        var output = Path.Combine(testDirectory.Path, "output");

        Assert.Equal(1, Execute(pak, output, skeletonPath: "external.ske"));
        Assert.False(Directory.Exists(output));
        AssertReleased(pak);
    }

    [Theory]
    [InlineData(2f)]
    [InlineData(0f)]
    [InlineData(float.NaN)]
    public void Execute_PspPakRejectsNonUnitScaleBeforeOutput(float scale)
    {
        using var testDirectory = new TestDirectory();
        var pak = WriteUnownedPak(testDirectory.Path);
        var output = Path.Combine(testDirectory.Path, "output");

        Assert.Equal(1, Execute(pak, output, coordinateScale: scale));
        Assert.False(Directory.Exists(output));
        AssertReleased(pak);
    }

    [Fact]
    public void Execute_PreCancelledPspPakPropagatesWithoutOutput()
    {
        using var testDirectory = new TestDirectory();
        var pak = WriteUnownedPak(testDirectory.Path);
        var output = Path.Combine(testDirectory.Path, "output");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            TestContext.Current.CancellationToken);
        cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(() => Execute(
            pak, output, cancellationToken: cancellation.Token));
        Assert.False(Directory.Exists(output));
        AssertReleased(pak);
    }

    [Fact]
    public void Execute_DirectoryWalkDoesNotBecomeGenericPspPakEnumeration()
    {
        using var testDirectory = new TestDirectory();
        var input = Path.Combine(testDirectory.Path, "input");
        Directory.CreateDirectory(input);
        _ = WriteUnownedPak(input);
        var output = Path.Combine(testDirectory.Path, "output");

        Assert.Equal(0, Execute(input, output));
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public void Execute_MalformedPspPakFailsWithoutOutput()
    {
        using var testDirectory = new TestDirectory();
        var pak = Path.Combine(testDirectory.Path, "malformed.pak.psp");
        File.WriteAllBytes(pak, "NOPE"u8.ToArray());
        var output = Path.Combine(testDirectory.Path, "output");

        Assert.Equal(1, Execute(pak, output));
        Assert.False(Directory.Exists(output));
        AssertReleased(pak);
    }

    private string RequireFixture(params string[] relativeParts)
    {
        Assert.SkipWhen(paths.SampleBuildsDir == null, "Sample builds not available");
        var path = Path.Combine(
            [paths.SampleBuildsDir!, FinalBuild, "PSP_GAME", "USRDIR", "datap", .. relativeParts]);
        Assert.SkipWhen(!File.Exists(path), $"Project 8 PSP fixture not available: {path}");
        return path;
    }

    private static void AssertWeightedSkin(string glb, int expectedJoints)
    {
        var model = ModelRoot.Load(glb);
        Assert.NotEmpty(model.LogicalSkins);
        var referenceSkin = model.LogicalSkins[0];
        Assert.Equal(expectedJoints, referenceSkin.JointsCount);
        Assert.All(model.LogicalSkins, skin =>
        {
            Assert.Equal(expectedJoints, skin.JointsCount);
            for (var jointIndex = 0; jointIndex < expectedJoints; jointIndex++)
            {
                var (expectedNode, expectedInverseBind) = referenceSkin.GetJoint(jointIndex);
                var (actualNode, actualInverseBind) = skin.GetJoint(jointIndex);
                // PSP GE draws become separate glTF skins, all of which must
                // retain the same authored joint graph and inverse bind pose.
                Assert.Same(expectedNode, actualNode);
                Assert.Equal(expectedInverseBind, actualInverseBind);
            }
        });
        var primitives = model.LogicalMeshes.SelectMany(static mesh => mesh.Primitives).ToArray();
        Assert.NotEmpty(primitives);
        Assert.All(primitives, static primitive =>
        {
            Assert.NotEmpty(primitive.GetTriangleIndices());
            Assert.NotNull(primitive.GetVertexAccessor("JOINTS_0"));
            Assert.NotNull(primitive.GetVertexAccessor("WEIGHTS_0"));
        });
    }

    private static void AssertReleased(string file)
    {
        // A read-only exclusive open detects leaked archive handles without
        // renaming or otherwise changing shared corpus fixtures.
        using var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.True(stream.Length > 0);
    }

    private static int Execute(
        string input,
        string output,
        string? skeletonPath = null,
        float coordinateScale = 1f,
        CancellationToken? cancellationToken = null)
    {
        return MeshCommand.Execute(
            input,
            output,
            texturePath: null,
            skeletonPath: skeletonPath,
            ddxPath: null,
            psxPath: null,
            ddmTexturePath: null,
            coordinateScale: coordinateScale,
            worldzoneTimeOfDay: WorldzoneTimeOfDay.All,
            psxLightPreset: null,
            verbose: true,
            format: MeshOutputFormat.Glb,
            blenderHelperPath: null,
            animationOptions: MeshAnimationExportOptions.None,
            cancellationToken: cancellationToken ?? TestContext.Current.CancellationToken);
    }

    private static string WriteUnownedPak(string directory)
    {
        var path = Path.Combine(directory, "unowned.pak.psp");
        var data = new byte[0x90];
        BinaryPrimitives.WriteUInt32LittleEndian(data, 0x9B22CA94); // .cam
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 0x80);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), 0x10);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x0C), 0x11223344);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x20), 0xB524565F);
        File.WriteAllBytes(path, data);
        return path;
    }

    private sealed class TestDirectory : IDisposable
    {
        public TestDirectory()
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root != null && !File.Exists(System.IO.Path.Combine(root.FullName, "NeversoftMultitool.slnx")))
                root = root.Parent;
            if (root == null)
                throw new InvalidOperationException("Repository root not found for test output.");
            Path = System.IO.Path.Combine(root.FullName, "TestOutput", $"mesh-psp-pak-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
                Directory.Delete(Path, recursive: true);
        }
    }
}
