using System.Buffers.Binary;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Tests.Core.Formats.Mobile;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.CLI;

public sealed class ZodiacAnimationCommandTests(TestPaths paths)
{
    [CorpusFact]
    public void InitialRiderSelectionExportsDistinctNativeFramesWithOrderedSamplesAndSourceBytes()
    {
        InTemporaryDirectory(root =>
        {
            var (input, archive, prc, carrier) = WriteSources(root);
            var output = Path.Combine(root, "export");
            Assert.Equal(0, ZodiacAnimationCommand.Execute(input, archive, output, 0, 146, "0,1,2,73,74,75",
                token: TestContext.Current.CancellationToken));
            using var json =
                JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "zodiac-animation-manifest.json")));
            var manifest = json.RootElement;
            var timeline = manifest.GetProperty("timeline");
            Assert.Equal(ZodiacAnimationTimeline.TimingPolicy, timeline.GetProperty("timingPolicy").GetString());
            Assert.Contains("no inferred FPS", timeline.GetProperty("timingPolicy").GetString());
            var samples = timeline.GetProperty("samples").EnumerateArray().ToArray();
            Assert.Equal(new[] { 0, 0, 1, 36, 37, 37 },
                samples.Select(sample => sample.GetProperty("tick").GetInt32()));
            Assert.Equal(4128, samples[0].GetProperty("physicalFrame").GetInt32());
            Assert.Equal(samples[0].GetProperty("physicalFrame").GetInt32(),
                samples[1].GetProperty("physicalFrame").GetInt32());
            Assert.Equal(6, manifest.GetProperty("samples").GetArrayLength());
            var model = ZodiacModelBank.Parse(ZodiacCorpus.ReadMember(paths, "modldata.lvc"))[0].Model;
            Assert.Equal(model.Data, File.ReadAllBytes(Path.Combine(output, "model_00.s3d")));
            Assert.Equal(model.Data.AsSpan(timeline.GetProperty("clipOffset").GetInt32(), 4).ToArray(),
                timeline.GetProperty("clipBytes").GetBytesFromBase64());
            Assert.Equal(model.Data.AsSpan(model.RemapOffset, model.TickCount * 2).ToArray(),
                timeline.GetProperty("remapBytes").GetBytesFromBase64());
            var appearance = ZodiacRiderAppearance.TryCreate(model.Data)!;
            var pose = ZodiacModelPose.TryCreate(model.Data)!;
            var frames = manifest.GetProperty("frames").EnumerateArray().ToArray();
            Assert.Equal(samples.Select(sample => sample.GetProperty("physicalFrame").GetInt32()).Distinct().Count(),
                frames.Length);
            Assert.Equal(frames.Length, Directory.GetFiles(output, "*.glb").Length);
            var frameNames = new Dictionary<int, string>();
            foreach (var frame in frames)
            {
                var physical = frame.GetProperty("physicalFrame").GetInt32();
                var name = frame.GetProperty("outputName").GetString()!;
                frameNames.Add(physical, name);
                Assert.Equal(model.Data.AsSpan(model.PoseOffset + physical * model.FrameStride, 4).ToArray(),
                    frame.GetProperty("frameHeader").GetBytesFromBase64());
                var saved = ModelRoot.Load(Path.Combine(output, name));
                Assert.Empty(saved.LogicalAnimations);
                var positions = pose.ReadGlbFrame(physical).ToHashSet();
                foreach (var primitive in saved.LogicalMeshes.SelectMany(mesh => mesh.Primitives))
                {
                    Assert.All(primitive.GetVertexAccessor("POSITION").AsVector3Array(),
                        point => Assert.Contains(point, positions));
                    Assert.All(primitive.GetVertexAccessor("NORMAL").AsVector3Array(),
                        normal => Assert.InRange(normal.Length(), 0.99999f, 1.00001f));
                }

                var triangles = saved.LogicalMeshes.SelectMany(mesh => mesh.Primitives)
                    .Sum(primitive => primitive.GetTriangleIndices().Count());
                Assert.Equal(triangles, frame.GetProperty("exportedTriangles").GetInt32());
                Assert.Equal(appearance.ReadSelectedFaces(model).Length,
                    triangles + frame.GetProperty("omittedSelectedFaceIndices").GetArrayLength());
                Assert.Single(saved.LogicalImages);
            }

            foreach (var sample in manifest.GetProperty("samples").EnumerateArray())
                Assert.Equal(frameNames[sample.GetProperty("physicalFrame").GetInt32()],
                    sample.GetProperty("outputName").GetString());
            Assert.Equal(prc, File.ReadAllBytes(input));
            Assert.Equal(carrier, File.ReadAllBytes(archive));
        });
    }

    [CorpusFact]
    public void ExplicitCounterTransitionPreservesUnadvancedZeroAndNativeDecreasingBranch()
    {
        InTemporaryDirectory(root =>
        {
            var (input, archive, _, _) = WriteSources(root);
            var output = Path.Combine(root, "export");
            Assert.Equal(0, ZodiacAnimationCommand.Execute(input, archive, output, 0, 146, "0,1,2",
                startTick: 10, counterTarget: 0, counterOrigin: 100, counters: "100,100,122",
                outfitIndex: 29, boardIndex: 189, token: TestContext.Current.CancellationToken));
            using var json =
                JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "zodiac-animation-manifest.json")));
            var manifest = json.RootElement;
            var samples = manifest.GetProperty("timeline").GetProperty("samples").EnumerateArray().ToArray();
            Assert.Equal(new[] { 10, 0, 1 }, samples.Select(sample => sample.GetProperty("tick").GetInt32()));
            Assert.Equal(new[] { 100, 100, 122 },
                samples.Select(sample => sample.GetProperty("globalCounter").GetInt32()));
            Assert.All(samples, sample =>
            {
                Assert.Equal(4, sample.GetProperty("state").GetProperty("mode").GetInt32());
                Assert.Equal(2, sample.GetProperty("state").GetProperty("counterDivisor").GetInt32());
            });
            Assert.Equal(29, manifest.GetProperty("outfit").GetProperty("index").GetInt32());
            Assert.Equal(189, manifest.GetProperty("board").GetProperty("index").GetInt32());
            Assert.Equal(2, manifest.GetProperty("outfit").GetProperty("alternatePart").GetInt32());
            Assert.Equal(217, manifest.GetProperty("selectedFaces").GetArrayLength());
            Assert.Equal(28,
                manifest.GetProperty("selectedFaces").EnumerateArray()
                    .Count(face => face.GetProperty("alternate").GetBoolean()));
        });
    }

    [CorpusFact]
    public void LateUnavailableNativeFrameRejectsAllEarlierValidSamplesBeforePublication()
    {
        InTemporaryDirectory(root =>
        {
            var (input, archive, prc, carrier) = WriteSources(root);
            var output = Path.Combine(root, "export");
            // Clip0 begins at remap tick62. A reverse 256-tick step leaves the
            // entire signed remap pool, after an initially valid sample.
            Assert.Equal(1, ZodiacAnimationCommand.Execute(input, archive, output, 0, 0, "0,1",
                2, 65536, 1, 0, token: TestContext.Current.CancellationToken));
            Assert.False(Directory.Exists(output));
            Assert.Equal(prc, File.ReadAllBytes(input));
            Assert.Equal(carrier, File.ReadAllBytes(archive));
        });
    }

    [CorpusFact]
    public void LateDistinctAdjacentGlbCollisionProtectsTheEntireOutputPlan()
    {
        InTemporaryDirectory(root =>
        {
            var (input, archive, prc, carrier) = WriteSources(root);
            var model = ZodiacModelBank.Parse(ZodiacCorpus.ReadMember(paths, "modldata.lvc"))[0].Model;
            var clip = model.ClipTableOffset + 146 * 4;
            var first = BinaryPrimitives.ReadUInt16LittleEndian(model.Data.AsSpan(clip));
            var count = BinaryPrimitives.ReadUInt16LittleEndian(model.Data.AsSpan(clip + 2));
            var last = BinaryPrimitives.ReadUInt16LittleEndian(
                model.Data.AsSpan(model.RemapOffset + (first + count - 1) * 2));
            var adjacent = Path.Combine(root, $"model_00_frame_{last:D5}.glb");
            byte[] original = [3, 13, 37, 79];
            File.WriteAllBytes(adjacent, original);
            Assert.Equal(1, ZodiacAnimationCommand.Execute(input, archive, root, 0, 146, "0,1,2,74",
                token: TestContext.Current.CancellationToken));
            Assert.Equal(3, Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length);
            Assert.Equal(original, File.ReadAllBytes(adjacent));
            Assert.Equal(prc, File.ReadAllBytes(input));
            Assert.Equal(carrier, File.ReadAllBytes(archive));
        });
    }

    [CorpusFact]
    public void NonRiderFramesUseNativePoseWithoutInventingAppearanceBindings()
    {
        InTemporaryDirectory(root =>
        {
            var (input, archive, _, _) = WriteSources(root);
            var output = Path.Combine(root, "export");
            Assert.Equal(0,
                ZodiacAnimationCommand.Execute(input, archive, output, 1, 0, "0,2",
                    token: TestContext.Current.CancellationToken));
            using var json =
                JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "zodiac-animation-manifest.json")));
            var manifest = json.RootElement;
            Assert.Equal(JsonValueKind.Null, manifest.GetProperty("outfit").ValueKind);
            Assert.Equal(JsonValueKind.Null, manifest.GetProperty("board").ValueKind);
            Assert.Equal(JsonValueKind.Null, manifest.GetProperty("textureBank").ValueKind);
            foreach (var frame in manifest.GetProperty("frames").EnumerateArray())
                Assert.Empty(ModelRoot.Load(Path.Combine(output, frame.GetProperty("outputName").GetString()!))
                    .LogicalImages);
            Assert.Equal(1,
                ZodiacAnimationCommand.Execute(input, archive, Path.Combine(root, "invalid"), 1, 0, "0",
                    outfitIndex: 0));
            Assert.False(Directory.Exists(Path.Combine(root, "invalid")));
        });
    }

    [Fact]
    public void LiteralSampleBoundsCancellationAndValidEmptyGeometryAreExplicit()
    {
        Assert.Equal(new[] { 0, 1, 1, 65536 }, ZodiacAnimationCommand.ParseNumbers("0,1,1,65536", false));
        Assert.Equal(new[] { int.MinValue, 0, int.MaxValue },
            ZodiacAnimationCommand.ParseNumbers("-2147483648,0,2147483647", true));
        foreach (var value in new[] { "", "0,1,", "0,2,1", "-1", "65537", "1.0", new string('1', 65537) })
            Assert.Throws<ArgumentException>(() => ZodiacAnimationCommand.ParseNumbers(value, false));
        Assert.Throws<ArgumentException>(() =>
            ZodiacAnimationCommand.ParseNumbers(string.Join(',', Enumerable.Repeat("0", 4097)), false));
        using var token = new CancellationTokenSource();
        token.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            ZodiacAnimationCommand.Execute("absent", "absent", null, 0, 0, "0", token: token.Token));
        using var empty = new MemoryStream(ZodiacAnimationCommand.EmptyGlb("empty-source-pose"));
        var model = ModelRoot.ReadGLB(empty);
        Assert.Empty(model.LogicalMeshes);
        Assert.Empty(model.LogicalAnimations);
        Assert.Single(model.LogicalScenes);
    }

    private (string Input, string Archive, byte[] Prc, byte[] Carrier) WriteSources(string root)
    {
        var prc = ZodiacCorpus.ReadPrc(paths);
        var carrier = ZodiacProjectionTests.ReadArchive(paths);
        var input = Path.Combine(root, "source.prc");
        var second = Path.Combine(root, "carrier");
        Directory.CreateDirectory(second);
        var archive = Path.Combine(second, "THSL.dat");
        File.WriteAllBytes(input, prc);
        File.WriteAllBytes(archive, carrier);
        return (input, archive, prc, carrier);
    }

    private static void InTemporaryDirectory(Action<string> action)
    {
        var root = Path.Combine(Path.GetTempPath(), "zodiac-animation-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            action(root);
        }
        finally
        {
            var full = Path.GetFullPath(root);
            if (!string.Equals(Path.GetDirectoryName(full),
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())),
                    StringComparison.OrdinalIgnoreCase)
                || !Path.GetFileName(full).StartsWith("zodiac-animation-", StringComparison.Ordinal))
                throw new InvalidOperationException("Unexpected animation test cleanup directory");
            Directory.Delete(full, true);
        }
    }
}