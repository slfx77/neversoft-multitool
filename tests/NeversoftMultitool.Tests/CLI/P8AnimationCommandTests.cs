using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Texture;

namespace NeversoftMultitool.Tests.CLI;

public sealed class P8AnimationCommandTests(TestPaths paths)
{
    private const string Package = "02d89f19a3f890f851ab06b1fe42b8be770e15b2dfe13305d8b767a2c730f4b6";

    [CorpusFact]
    public void ActualPathTimesExportFullSourceStateAndDecodedTimedSprites()
    {
        using var scratch = new Scratch();
        Prepare(scratch.Input);
        var before = File.ReadAllBytes(scratch.Input);
        Assert.Equal(0,
            P8AnimationCommand.Execute(scratch.Input, scratch.Output,
                new P8AnimationCommand.Options(0, 0, 0, [0, 1, 800, 1600]), token: TestContext.Current.CancellationToken));
        Assert.Equal(5, Directory.GetFiles(scratch.Output).Length);
        using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(scratch.Output, "animation.json")));
        var root = json.RootElement;
        Assert.Equal(Package, root.GetProperty("sourceSha256").GetString());
        Assert.Equal(13, root.GetProperty("resources").GetArrayLength());
        Assert.Equal(5, root.GetProperty("poseData").GetProperty("levels").GetArrayLength());
        var samples = root.GetProperty("timeline").GetProperty("samples").EnumerateArray().ToArray();
        Assert.Equal([0, 0, 32768, 65536],
            samples.Select(sample => sample.GetProperty("requestedPhase").GetInt32()));
        foreach (var frame in root.GetProperty("frames").EnumerateArray())
        {
            var sample = samples[frame.GetProperty("order").GetInt32()];
            var request = frame.GetProperty("render").GetProperty("request");
            Assert.Equal(sample.GetProperty("playerX").GetInt32(), request.GetProperty("playerX").GetInt32());
            Assert.Equal(sample.GetProperty("playerY").GetInt32(), request.GetProperty("playerY").GetInt32());
            Assert.Equal(sample.GetProperty("mirror").GetBoolean(), request.GetProperty("mirror").GetBoolean());
            var image = StandardImageFile.Parse(
                File.ReadAllBytes(Path.Combine(scratch.Output, frame.GetProperty("file").GetString()!)));
            Assert.True(image.Success, image.ErrorMessage);
            Assert.Equal(frame.GetProperty("rgbaSha256").GetString(), Hash(Assert.Single(image.Textures).Pixels!));
        }

        Assert.Equal(before, File.ReadAllBytes(scratch.Input));
    }

    [CorpusTheory]
    [InlineData("undefined-last")]
    [InlineData("pixels")]
    [InlineData("work")]
    [InlineData("manifest")]
    [InlineData("last-alias")]
    [InlineData("class")]
    public void EveryLateInvalidSelectionOrBudgetPreservesEarlierOutputs(string failure)
    {
        using var scratch = new Scratch();
        Prepare(scratch.Input);
        var selected = failure == "undefined-last"
            ? new P8AnimationCommand.Options(2, 0, 117, [0, 450])
            : new P8AnimationCommand.Options(0, 0, 0, [0, 800]);
        P8AnimationCommand.Limits? limits = failure switch
        {
            "pixels" => new P8AnimationCommand.Limits(1),
            "work" => new P8AnimationCommand.Limits(MaximumRasterWork: 1),
            "manifest" => new P8AnimationCommand.Limits(MaximumManifestBytes: 1),
            _ => null
        };
        if (failure == "class")
        {
            using var jar = ZipFile.Open(scratch.Input, ZipArchiveMode.Update);
            var entry = jar.GetEntry("a.class")!;
            using var buffer = new MemoryStream();
            using (var stream = entry.Open())
            {
                stream.CopyTo(buffer);
            }

            entry.Delete();
            using var replacement = jar.CreateEntry("a.class").Open();
            replacement.Write(buffer.ToArray());
            replacement.WriteByte(1);
        }

        if (failure == "last-alias")
        {
            Directory.CreateDirectory(scratch.Output);
            File.Copy(scratch.Input, Path.Combine(scratch.Output, "animation.json"));
        }

        var before = File.ReadAllBytes(scratch.Input);
        Assert.Equal(1, P8AnimationCommand.Execute(scratch.Input, scratch.Output, selected, limits: limits));
        Assert.Equal(before, File.ReadAllBytes(scratch.Input));
        Assert.Equal(failure == "last-alias" ? 1 : 0,
            Directory.Exists(scratch.Output) ? Directory.GetFiles(scratch.Output).Length : 0);
        if (failure == "last-alias")
        {
            Assert.Equal(before, File.ReadAllBytes(Path.Combine(scratch.Output, "animation.json")));
        }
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
            Assert.Throws<InvalidDataException>(() => P8AnimationCommand.OpenSource(scratch.Input, out _, TestContext.Current.CancellationToken)).Message);
        Assert.Equal(1,
            P8AnimationCommand.Execute(scratch.Input, scratch.Output, new P8AnimationCommand.Options(0, 0, 0, [0]), token: TestContext.Current.CancellationToken));
        Assert.False(Directory.Exists(scratch.Output));
        File.WriteAllBytes(scratch.Input, [1, 2, 3]);
        Assert.Throws<OperationCanceledException>(() =>
            P8AnimationCommand.OpenSource(scratch.Input, out _, new CancellationToken(true)));
        Assert.Equal(1,
            P8AnimationCommand.Execute(scratch.Input, scratch.Output, new P8AnimationCommand.Options(0, 0, 0, [0]),
                token: new CancellationToken(true)));
        Assert.False(Directory.Exists(scratch.Output));
    }

    [Fact]
    public void HeldSourceSnapshotHasExactDigestAndDeniesWindowsMutationUntilDisposed()
    {
        using var scratch = new Scratch();
        byte[] payload = [0x10, 0x99, 0x37, 0x42];
        File.WriteAllBytes(scratch.Input, payload);
        using (var source = P8AnimationCommand.OpenSource(scratch.Input, out var hash, TestContext.Current.CancellationToken))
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
        Assert.Throws<FormatException>(() => P8AnimationCommand.ParseMilliseconds(input));
    }

    private void Prepare(string input)
    {
        var source = MobileCorpus.Package(paths.SampleBuildsDir, Package,
            Path.Combine("Tony Hawk's Project 8 (J2ME - Variants)", "Variants", Package));
        Assert.SkipWhen(!File.Exists(source), "Imported P8 corpus unavailable.");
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
        private readonly string _name = "nmt-p8-animation-" + Guid.NewGuid().ToString("N");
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