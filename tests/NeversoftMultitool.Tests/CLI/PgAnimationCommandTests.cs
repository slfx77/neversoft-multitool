using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Texture;

namespace NeversoftMultitool.Tests.CLI;

public sealed class PgAnimationCommandTests(TestPaths paths)
{
    private const string Package = "06fc12bbf51d9e2e53de2811ead2799ab3bfba98ca62d083dd725852fc50328e";

    [CorpusFact]
    public void ActualPathTimesExportFullSourceStateAndDecodedTimedSprites()
    {
        using var scratch = new Scratch();
        Prepare(scratch.Input);
        var before = File.ReadAllBytes(scratch.Input);
        Assert.Equal(0,
            PgAnimationCommand.Execute(scratch.Input, scratch.Output,
                new PgAnimationCommand.Options(0, 0, 1, [0, 1, 1575, 3150]), token: TestContext.Current.CancellationToken));
        Assert.Equal(5, Directory.GetFiles(scratch.Output).Length);
        using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(scratch.Output, "animation.json")));
        var root = json.RootElement;
        Assert.Equal(Package, root.GetProperty("sourceSha256").GetString());
        Assert.Equal(9, root.GetProperty("body").GetProperty("resources").GetArrayLength());
        Assert.Equal(13, root.GetProperty("graph").GetProperty("areas").GetArrayLength());
        Assert.Equal(178, root.GetProperty("graphResource").GetProperty("resourceId").GetInt32());
        Assert.Equal([0, 1, 1575, 3150],
            root.GetProperty("selection").GetProperty("milliseconds").EnumerateArray()
                .Select(value => value.GetInt32()));
        var samples = root.GetProperty("timeline").GetProperty("samples").EnumerateArray().ToArray();
        Assert.Equal([0, 0, 32768, 65536],
            samples.Select(sample => sample.GetProperty("requestedPhase").GetInt32()));
        foreach (var frame in root.GetProperty("frames").EnumerateArray())
        {
            var sample = samples[frame.GetProperty("order").GetInt32()];
            var request = frame.GetProperty("render").GetProperty("state");
            Assert.Equal(sample.GetProperty("playerX").GetInt32(), request.GetProperty("x").GetInt32());
            Assert.Equal(sample.GetProperty("playerY").GetInt32(), request.GetProperty("y").GetInt32());
            Assert.Equal(sample.GetProperty("mirror").GetBoolean(), request.GetProperty("mirror").GetBoolean());
            var image = StandardImageFile.Parse(
                File.ReadAllBytes(Path.Combine(scratch.Output, frame.GetProperty("file").GetString()!)));
            Assert.True(image.Success, image.ErrorMessage);
            Assert.Equal(frame.GetProperty("rgbaSha256").GetString(), Hash(Assert.Single(image.Textures).Pixels!));
        }

        Assert.Equal(before, File.ReadAllBytes(scratch.Input));
    }

    [CorpusTheory]
    [InlineData("branch-last")]
    [InlineData("pixels")]
    [InlineData("work")]
    [InlineData("manifest")]
    [InlineData("last-alias")]
    [InlineData("class")]
    [InlineData("retained-cells")]
    [InlineData("png-bytes")]
    public void EveryLateInvalidSelectionOrBudgetPreservesEarlierOutputs(string failure)
    {
        using var scratch = new Scratch();
        Prepare(scratch.Input);
        var selected = failure == "branch-last"
            ? new PgAnimationCommand.Options(0, 0, 1, [0, 3151])
            : new PgAnimationCommand.Options(0, 0, 1, [0, 1575]);
        PgAnimationCommand.Limits? limits = failure switch
        {
            "pixels" => new PgAnimationCommand.Limits(1),
            "work" => new PgAnimationCommand.Limits(MaximumRasterWork: 1),
            "manifest" => new PgAnimationCommand.Limits(MaximumManifestBytes: 1),
            "retained-cells" => new PgAnimationCommand.Limits(MaximumRetainedCellPixels: 1),
            "png-bytes" => new PgAnimationCommand.Limits(MaximumPngBytes: 1),
            _ => null
        };
        if (failure == "class")
        {
            using var jar = ZipFile.Open(scratch.Input, ZipArchiveMode.Update);
            var entry = jar.GetEntry("p.class")!;
            using var buffer = new MemoryStream();
            using (var stream = entry.Open())
            {
                stream.CopyTo(buffer);
            }

            entry.Delete();
            using var replacement = jar.CreateEntry("p.class").Open();
            replacement.Write(buffer.ToArray());
            replacement.WriteByte(1);
        }

        if (failure == "last-alias")
        {
            Directory.CreateDirectory(scratch.Output);
            File.Copy(scratch.Input, Path.Combine(scratch.Output, "animation.json"));
        }

        var before = File.ReadAllBytes(scratch.Input);
        Assert.Equal(1, PgAnimationCommand.Execute(scratch.Input, scratch.Output, selected, limits: limits));
        Assert.Equal(before, File.ReadAllBytes(scratch.Input));
        Assert.Equal(failure == "last-alias" ? 1 : 0,
            Directory.Exists(scratch.Output) ? Directory.GetFiles(scratch.Output).Length : 0);
        if (failure == "last-alias")
        {
            Assert.Equal(before, File.ReadAllBytes(Path.Combine(scratch.Output, "animation.json")));
        }
    }

    [CorpusFact]
    public void NativeQuantizedClip24ClockNeverSelectsItsUndefined65535Phase()
    {
        using var scratch = new Scratch();
        Prepare(scratch.Input);
        Assert.Equal(0,
            PgAnimationCommand.Execute(scratch.Input, scratch.Output,
                new PgAnimationCommand.Options(8, 7, 1, [0, 2049, 2050]), token: TestContext.Current.CancellationToken));
        using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(scratch.Output, "animation.json")));
        var samples = json.RootElement.GetProperty("timeline").GetProperty("samples").EnumerateArray().ToArray();
        Assert.All(samples, sample => Assert.Equal(24, sample.GetProperty("clipId").GetInt32()));
        Assert.Equal([0, 65280, 65536],
            samples.Select(sample => sample.GetProperty("requestedPhase").GetInt32()));
        Assert.Equal([0, 65280, 0], samples.Select(sample => sample.GetProperty("normalizedPhase").GetInt32()));
        Assert.Equal(4, Directory.GetFiles(scratch.Output).Length);
    }

    [Fact]
    public void SourceCarrierSizeAndCancellationRejectBeforeArchiveParsing()
    {
        using var scratch = new Scratch();
        using (var oversized = File.Create(scratch.Input))
        {
            oversized.SetLength(16 * 1024 * 1024 + 1);
        }

        Assert.Contains("16 MiB",
            Assert.Throws<InvalidDataException>(() => PgAnimationCommand.OpenSource(scratch.Input, out _, TestContext.Current.CancellationToken)).Message);
        Assert.Equal(1,
            PgAnimationCommand.Execute(scratch.Input, scratch.Output, new PgAnimationCommand.Options(0, 0, 1, [0]), token: TestContext.Current.CancellationToken));
        Assert.False(Directory.Exists(scratch.Output));
        File.WriteAllBytes(scratch.Input, [1, 2, 3]);
        Assert.Throws<OperationCanceledException>(() =>
            PgAnimationCommand.OpenSource(scratch.Input, out _, new CancellationToken(true)));
        Assert.Equal(1,
            PgAnimationCommand.Execute(scratch.Input, scratch.Output, new PgAnimationCommand.Options(0, 0, 1, [0]),
                token: new CancellationToken(true)));
        Assert.False(Directory.Exists(scratch.Output));
    }

    [Fact]
    public void HeldSourceSnapshotHasExactDigestAndDeniesWindowsMutationUntilDisposed()
    {
        using var scratch = new Scratch();
        byte[] payload = [0x10, 0x99, 0x37, 0x42];
        File.WriteAllBytes(scratch.Input, payload);
        using (var source = PgAnimationCommand.OpenSource(scratch.Input, out var hash, TestContext.Current.CancellationToken))
        {
            Assert.Equal(Hash(payload), hash);
            Assert.Equal(0, source.Position);
            if (OperatingSystem.IsWindows())
            {
                Assert.Throws<IOException>(() =>
                {
                    using var blocked = new FileStream(scratch.Input, FileMode.Open, FileAccess.Write,
                        FileShare.ReadWrite);
                });
            }

            Assert.Equal(payload, File.ReadAllBytes(scratch.Input));
        }

        File.WriteAllBytes(scratch.Input, [8, 9]);
        Assert.Equal(new byte[] { 8, 9 }, File.ReadAllBytes(scratch.Input));
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("1,,2")]
    [InlineData("1.5")]
    public void TimesDoNotSilentlyAcceptSecondsOrMalformedTokens(string input)
    {
        Assert.Throws<FormatException>(() => PgAnimationCommand.ParseMilliseconds(input));
    }

    private void Prepare(string input)
    {
        var source = MobileCorpus.Package(paths.SampleBuildsDir, Package,
            Path.Combine("Tony Hawk's Proving Ground (J2ME - Variants)", "Variants", Package));
        Assert.SkipWhen(!File.Exists(source), "Imported PG corpus unavailable.");
        var bytes = File.ReadAllBytes(source);
        Assert.Equal(Package, Hash(bytes));
        File.WriteAllBytes(input, bytes);
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private sealed class Scratch : IDisposable
    {
        private readonly string _name = "nmt-pg-animation-" + Guid.NewGuid().ToString("N");
        private readonly string _parent = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
        private readonly string _root;

        public Scratch()
        {
            _root = Path.Combine(_parent, _name);
            Directory.CreateDirectory(_root);
            Input = Path.Combine(_root, "original.jar");
            Output = Path.Combine(_root, "out");
        }

        public string Input { get; }
        public string Output { get; }

        public void Dispose()
        {
            DeleteOwnedDirectory();
        }

        private void DeleteOwnedDirectory()
        {
            var full = Path.GetFullPath(_root);
            if (Path.GetDirectoryName(full) != _parent || Path.GetFileName(full) != _name)
            {
                throw new InvalidOperationException("Scratch escaped its verified parent");
            }

            Directory.Delete(full, true);
        }
    }
}