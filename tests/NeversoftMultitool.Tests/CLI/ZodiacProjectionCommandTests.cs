using System.Text.Json;
using System.Xml.Linq;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Tests.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.CLI;

public sealed class ZodiacProjectionCommandTests(TestPaths paths)
{
    [CorpusFact]
    public void ManifestRetainsEveryRawRailAndProjectedPointWithExplicitDepthPolicy()
    {
        var bytes = ZodiacCorpus.ReadPrc(paths);
        var source = ZodiacNativeData.Parse(bytes, TestContext.Current.CancellationToken);
        var profiles = ZodiacProjection.ReadProfiles(source.ArmImage);
        using var json = JsonDocument.Parse(ZodiacNativeCommand.BuildManifest("source.prc", bytes, source, profiles));
        Assert.Equal(2, json.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.Contains("first enabled passing object",
            json.RootElement.GetProperty("riderOcclusionCaller").GetString());
        var count = 0;
        foreach (var row in json.RootElement.GetProperty("levels").EnumerateArray())
        {
            var index = row.GetProperty("index").GetInt32();
            var level = source.Levels[index];
            var profile = profiles[index];
            Assert.Equal(profile.OriginOffset, row.GetProperty("projection").GetProperty("originOffset").GetInt32());
            var rails = row.GetProperty("rails").EnumerateArray().ToArray();
            Assert.Equal(level.Rails.Count, rails.Length);
            for (var i = 0; i < rails.Length; i++)
            {
                Assert.Equal(level.Rails[i].Flags, rails[i].GetProperty("flags").GetUInt32());
                foreach (var (name, point) in new[]
                         {
                             ("p0", level.Rails[i].P0), ("p1", level.Rails[i].P1), ("centre", level.Rails[i].Centre)
                         })
                {
                    Assert.Equal([point.X, point.Y, point.Z],
                        rails[i].GetProperty(name).EnumerateArray().Select(value => value.GetInt32()));
                    var projected = rails[i].GetProperty("projected").GetProperty(name);
                    var expected = profile.ProjectRaw(point);
                    Assert.Equal(expected.FixedU, projected.GetProperty("fixedU").GetInt32());
                    Assert.Equal(expected.FixedV, projected.GetProperty("fixedV").GetInt32());
                    Assert.Equal(expected.FixedDepth, projected.GetProperty("fixedDepth").GetInt32());
                    Assert.Equal(expected.OcclusionDepth, projected.GetProperty("occlusionDepth").GetInt32());
                    count++;
                }
            }
        }

        Assert.Equal(6417, count);
    }

    [CorpusFact]
    public void LateSceneDestinationAliasProtectsBothCarriersBeforeAnyOutputWrites()
    {
        InTemporaryDirectory(root =>
        {
            var last = Path.Combine(root, "cellblock");
            Directory.CreateDirectory(last);
            var input = Path.Combine(root, "source.prc");
            var art = Path.Combine(last, "scene.png");
            var prc = ZodiacCorpus.ReadPrc(paths);
            var archive = ZodiacProjectionTests.ReadArchive(paths);
            File.WriteAllBytes(input, prc);
            File.WriteAllBytes(art, archive);
            Assert.Equal(1, ZodiacNativeCommand.Execute(input, root, token: TestContext.Current.CancellationToken, sceneArt: art));
            Assert.Equal(prc, File.ReadAllBytes(input));
            Assert.Equal(archive, File.ReadAllBytes(art));
            Assert.Equal(2, Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length);
            var adjacent = Path.Combine(last, "rails.svg");
            File.Move(art, Path.Combine(last, "THSL.dat"));
            art = Path.Combine(last, "THSL.dat");
            byte[] unrelatedOriginal = [7, 11, 19, 29, 43];
            File.WriteAllBytes(adjacent, unrelatedOriginal); // Distinct, unselected original beside the second carrier.
            Assert.Equal(1, ZodiacNativeCommand.Execute(input, root, token: TestContext.Current.CancellationToken, sceneArt: art));
            Assert.Equal(unrelatedOriginal, File.ReadAllBytes(adjacent));
            Assert.Equal(3, Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length);
        });
    }

    [Fact]
    public void SnapshotReadRejectsOversizedAndChangingLengthsAndChecksCancellationBetweenChunks()
    {
        using var tooLarge = new MemoryStream(new byte[10]);
        Assert.Throws<InvalidDataException>(() =>
            ZodiacNativeCommand.ReadSnapshot(tooLarge, 9, CancellationToken.None));
        using var shrinking = new ChangingLengthStream([1, 2, 3], 4);
        Assert.Throws<InvalidDataException>(() =>
            ZodiacNativeCommand.ReadSnapshot(shrinking, 9, CancellationToken.None));
        using var growing = new ChangingLengthStream([1, 2, 3], 2);
        Assert.Throws<InvalidDataException>(() => ZodiacNativeCommand.ReadSnapshot(growing, 9, CancellationToken.None));
        using var cancelled = new CancellationTokenSource();
        using var slow = new ChangingLengthStream(new byte[65537], 65537, cancelled);
        Assert.Throws<OperationCanceledException>(() => ZodiacNativeCommand.ReadSnapshot(slow, 65537, cancelled.Token));
        Assert.Equal(65536, slow.Position);
    }

    [CorpusFact]
    public void InvalidSceneBindingFailsBeforeCreatingNativeOutput()
    {
        InTemporaryDirectory(root =>
        {
            var input = Path.Combine(root, "source.prc");
            var art = Path.Combine(root, "THSL.dat");
            var prc = ZodiacCorpus.ReadPrc(paths);
            File.WriteAllBytes(input, prc);
            File.WriteAllBytes(art, [1, 2, 3]);
            var output = Path.Combine(root, "export");
            Assert.Equal(1, ZodiacNativeCommand.Execute(input, output, token: TestContext.Current.CancellationToken, sceneArt: art));
            Assert.False(Directory.Exists(output));
            Assert.Equal(prc, File.ReadAllBytes(input));
        });
    }

    [CorpusFact]
    public void OptionalSceneArtExportsEightLinkedOverlaysAndPreservesOriginalBytes()
    {
        InTemporaryDirectory(root =>
        {
            var input = Path.Combine(root, "source.prc");
            var art = Path.Combine(root, "THSL.dat");
            var prc = ZodiacCorpus.ReadPrc(paths);
            var archive = ZodiacProjectionTests.ReadArchive(paths);
            File.WriteAllBytes(input, prc);
            File.WriteAllBytes(art, archive);
            var output = Path.Combine(root, "export");
            Assert.Equal(0, ZodiacNativeCommand.Execute(input, output, token: TestContext.Current.CancellationToken, sceneArt: art));
            Assert.Equal(prc, File.ReadAllBytes(input));
            Assert.Equal(archive, File.ReadAllBytes(art));
            Assert.Equal(8, Directory.GetFiles(output, "rails.svg", SearchOption.AllDirectories).Length);
            Assert.Equal(8, Directory.GetFiles(output, "scene.png", SearchOption.AllDirectories).Length);
            using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "zodiac-native-manifest.json")));
            var shop = json.RootElement.GetProperty("levels")[7].GetProperty("projection");
            Assert.False(shop.GetProperty("dimensionsMatch").GetBoolean());
            Assert.Contains("atlas", shop.GetProperty("unmatchedReason").GetString());
            XNamespace ns = "http://www.w3.org/2000/svg";
            var count = Directory.GetFiles(output, "rails.svg", SearchOption.AllDirectories)
                .Sum(file => XDocument.Load(file).Descendants(ns + "g").Count());
            Assert.Equal(2139, count);
        });
    }

    private static void InTemporaryDirectory([JetBrains.Annotations.InstantHandle] Action<string> action)
    {
        var root = Path.Combine(Path.GetTempPath(), "nmt-zodiac-projection-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            action(root);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private sealed class ChangingLengthStream(
        byte[] bytes,
        long reportedLength,
        CancellationTokenSource? cancellation = null) : MemoryStream(bytes)
    {
        public override long Length => reportedLength;

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = base.Read(buffer, offset, count);
            cancellation?.Cancel();
            return read;
        }
    }
}