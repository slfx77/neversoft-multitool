using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Tests.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.CLI;

public sealed class ZodiacActorSceneCommandTests(TestPaths paths)
{
    [CorpusFact]
    public void ActualSingleLevelExportsSourceMetadataSeparateLayersAndPreservesBothCarriers()
    {
        InTemporaryDirectory(root =>
        {
            var prc = ZodiacCorpus.ReadPrc(paths);
            var archive = ZodiacProjectionTests.ReadArchive(paths);
            var input = Path.Combine(root, "source.prc");
            var art = Path.Combine(root, "THSL.dat");
            File.WriteAllBytes(input, prc);
            File.WriteAllBytes(art, archive);
            var output = Path.Combine(root, "export");
            Assert.Equal(0,
                ZodiacActorSceneCommand.Execute(input, art, output, 8, token: TestContext.Current.CancellationToken));
            Assert.Equal(prc, File.ReadAllBytes(input));
            Assert.Equal(archive, File.ReadAllBytes(art));
            Assert.Equal(8, Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length);
            using var json =
                JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "zodiac-actor-scene-manifest.json")));
            var manifest = json.RootElement;
            Assert.Equal(1, manifest.GetProperty("schemaVersion").GetInt32());
            Assert.Equal(ZodiacActorScene.RasterPolicy, manifest.GetProperty("rasterPolicy").GetString());
            Assert.Contains("not a recovered initial animation", manifest.GetProperty("limitations").GetString());
            Assert.Contains("heading", manifest.GetProperty("orientationPolicy").GetString());
            var actor = Assert.Single(manifest.GetProperty("actors").EnumerateArray());
            Assert.Equal(8, actor.GetProperty("level").GetInt32());
            Assert.Equal(0, actor.GetProperty("selectedStart").GetProperty("index").GetInt32());
            Assert.Equal(191, actor.GetProperty("heading").GetInt32());
            Assert.Equal(0, actor.GetProperty("pose").GetProperty("frame").GetInt32());
            Assert.Equal("selected", actor.GetProperty("occlusion").GetProperty("status").GetString());
            Assert.Equal(73, actor.GetProperty("occlusion").GetProperty("selectedObject").GetInt32());
            Assert.Contains(actor.GetProperty("occlusion").GetProperty("visited").EnumerateArray(),
                decision => decision.GetProperty("lookahead").ValueKind == JsonValueKind.Object);
            Assert.Equal(ZodiacActorScene.InitializerGates(),
                actor.GetProperty("initializerGates").GetBytesFromBase64());
            var originalModel = ZodiacModelBank.Parse(ZodiacCorpus.ReadMember(paths, "modldata.lvc"))[0].Model.Data;
            Assert.Equal(originalModel, File.ReadAllBytes(Path.Combine(output, "model_00.s3d")));
            Assert.Equal(
                originalModel.AsSpan(actor.GetProperty("pose").GetProperty("frameOffset").GetInt32(), 4).ToArray(),
                actor.GetProperty("pose").GetProperty("frameHeader").GetBytesFromBase64());
            foreach (var name in new[] { "actor", "actor-visible", "occlusion", "background", "composite" })
                Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 },
                    File.ReadAllBytes(Path.Combine(output, "cellblock", name + ".png"))[..8]);
        });
    }

    [CorpusFact]
    public void LateDistinctAdjacentOriginalCollisionRejectsTheWholePlanBeforeAnyOutputWrites()
    {
        InTemporaryDirectory(root =>
        {
            var prc = ZodiacCorpus.ReadPrc(paths);
            var archive = ZodiacProjectionTests.ReadArchive(paths);
            var second = Path.Combine(root, "cellblock");
            Directory.CreateDirectory(second);
            var input = Path.Combine(root, "source.prc");
            var art = Path.Combine(second, "THSL.dat");
            var adjacent = Path.Combine(second, "composite.png");
            byte[] original = [5, 11, 31, 73];
            File.WriteAllBytes(input, prc);
            File.WriteAllBytes(art, archive);
            File.WriteAllBytes(adjacent, original);
            Assert.Equal(1,
                ZodiacActorSceneCommand.Execute(input, art, root, 8, token: TestContext.Current.CancellationToken));
            Assert.Equal(3, Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length);
            Assert.Equal(prc, File.ReadAllBytes(input));
            Assert.Equal(archive, File.ReadAllBytes(art));
            Assert.Equal(original, File.ReadAllBytes(adjacent));
        });
    }

    [CorpusFact]
    public void InvalidPoseAndConflictingExplicitSourceOptionsWriteNothing()
    {
        InTemporaryDirectory(root =>
        {
            var input = Path.Combine(root, "source.prc");
            var art = Path.Combine(root, "THSL.dat");
            File.WriteAllBytes(input, ZodiacCorpus.ReadPrc(paths));
            File.WriteAllBytes(art, ZodiacProjectionTests.ReadArchive(paths));
            var output = Path.Combine(root, "export");
            Assert.Equal(1,
                ZodiacActorSceneCommand.Execute(input, art, output, 8, frame: 5844,
                    token: TestContext.Current.CancellationToken));
            Assert.Equal(1, ZodiacActorSceneCommand.Execute(input, art, output, rawPosition: "1,2,3", heading: 7));
            Assert.Equal(1, ZodiacActorSceneCommand.Execute(input, art, output, 8, rawPosition: "1,2,3"));
            Assert.False(Directory.Exists(output));
        });
    }

    [Fact]
    public void LateGenerationBudgetAndChangedAliasFailuresPublishNothing()
    {
        InTemporaryDirectory(root =>
        {
            var source = Path.Combine(root, "original.bin");
            byte[] original = [11, 17, 23];
            File.WriteAllBytes(source, original);
            var sources = SourceSafeOutputFile.PrepareSources([source]);
            var first = Path.Combine(root, "first.bin");
            var last = Path.Combine(root, "last.json");
            Assert.Throws<NotSupportedException>(() => ZodiacActorSceneCommand.PublishOutputs(
                [(first, () => new byte[] { 1, 2, 3 }), (last, () => throw new NotSupportedException("late manifest"))],
                sources, CancellationToken.None));
            Assert.Throws<InvalidDataException>(() => ZodiacActorSceneCommand.PublishOutputs(
                [(first, () => new byte[] { 1, 2, 3 }), (last, () => new byte[] { 4, 5, 6 })],
                sources, CancellationToken.None, 5));
            Assert.False(File.Exists(first));
            Assert.False(File.Exists(last));
            Assert.Throws<InvalidDataException>(() => ZodiacActorSceneCommand.PublishOutputs(
                [(first, () => new byte[] { 1, 2, 3 }), (source, () => new byte[] { 4, 5, 6 })],
                sources, CancellationToken.None));
            Assert.False(File.Exists(first));
            Assert.Equal(original, File.ReadAllBytes(source));
        });
    }

    [Fact]
    public void ExplicitPositionAndGateParsingIsBoundedUnambiguousAndCultureIndependent()
    {
        Assert.Equal(new ZodiacNativeData.Point(-2147483648, 17, 2147483647),
            ZodiacActorSceneCommand.ParsePosition("-2147483648,17,2147483647"));
        foreach (var value in new[] { "1,2", "1,2,3,4", "1,2,2147483648", "1,2,3.0" })
            Assert.Throws<ArgumentException>(() => ZodiacActorSceneCommand.ParsePosition(value));
        var gates = ZodiacActorSceneCommand.ParseGates("4=1,5=0");
        Assert.Equal(1, gates[4]);
        Assert.Equal(0, gates[5]);
        foreach (var value in new[] { "4=1,4=0", "32=0", "0=2", "1=1,", "1.0=0" })
            Assert.Throws<ArgumentException>(() => ZodiacActorSceneCommand.ParseGates(value));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            ZodiacActorSceneCommand.Execute("absent", "absent", null, token: cancellation.Token));
    }

    private static void InTemporaryDirectory(Action<string> action)
    {
        var root = Path.Combine(Path.GetTempPath(), "zodiac-actor-scene-" + Guid.NewGuid().ToString("N"));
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
                || !Path.GetFileName(full).StartsWith("zodiac-actor-scene-", StringComparison.Ordinal))
                throw new InvalidOperationException("Unexpected actor test cleanup directory");
            Directory.Delete(full, true);
        }
    }
}