using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.CLI;

public sealed class DhjAnimationCommandTests(TestPaths paths)
{
    private const string Package = "1e3351f3dbe14b5def750b977a2b6df78b2a114b1ace68cf976dc82994ee4c04";
    private const string Model = "data/3d/misc/tony.mbac";
    private const string Texture = "data/3d/misc/skaters_and_decks.bmp";

    private static readonly string[] Sources =
    [
        "ct.class", "x.class", "af.class", "bf.class", "al.class", "az.class", "i.class", Model,
        "data/3d/misc/tony.mtra", Texture
    ];

    [CorpusFact]
    public void ActualSelectedTickPosesRetainOriginalResourcesFullHistoryAndNativePatterns()
    {
        using var scratch = new Scratch();
        Prepare(scratch.Input);
        var before = Sources.ToDictionary(name => name,
            name => Hash(File.ReadAllBytes(Path.Combine(scratch.Input, name))));
        var selected = new DhjAnimationCommand.Options(Model, "rider", [0, 1, 2, 13, 14], 31, 60, Texture: Texture);
        Assert.Equal(0,
            DhjAnimationCommand.Execute(scratch.Input, scratch.Output, selected,
                token: TestContext.Current.CancellationToken));
        Assert.Equal(6, Directory.GetFiles(scratch.Output).Length);
        using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(scratch.Output, "animation.json")));
        var root = json.RootElement;
        Assert.Equal(before[Model], root.GetProperty("modelSha256").GetString());
        Assert.Equal(File.ReadAllBytes(Path.Combine(scratch.Input, Model)),
            root.GetProperty("originalModel").GetBytesFromBase64());
        Assert.Equal(File.ReadAllBytes(Path.Combine(scratch.Input, "data/3d/misc/tony.mtra")),
            root.GetProperty("originalAction").GetBytesFromBase64());
        Assert.Equal(File.ReadAllBytes(Path.Combine(scratch.Input, Texture)),
            root.GetProperty("originalTexture").GetBytesFromBase64());
        var timeline = root.GetProperty("timeline");
        Assert.Equal(32, timeline.GetProperty("sourceFrameDivisor").GetInt32());
        Assert.Equal([31, 33, 36, 31, 33],
            timeline.GetProperty("updates").EnumerateArray().Select(u => u.GetProperty("frame").GetInt32()));
        Assert.Equal(7, root.GetProperty("sourceClassSha256").EnumerateObject().Count());
        var table = MascotCapsuleActionTable.Parse(root.GetProperty("originalAction").GetBytesFromBase64());
        foreach (var pose in root.GetProperty("poses").EnumerateArray())
        {
            var frame = pose.GetProperty("frame").GetInt32();
            Assert.Equal(table.PatternAt(0, frame), pose.GetProperty("patternMask").GetUInt32());
            Assert.Equal(pose.GetProperty("glbSha256").GetString(),
                Hash(File.ReadAllBytes(Path.Combine(scratch.Output, pose.GetProperty("glb").GetString()!))));
        }

        foreach (var source in Sources)
        {
            Assert.Equal(before[source], Hash(File.ReadAllBytes(Path.Combine(scratch.Input, source))));
        }
    }

    [CorpusTheory]
    [InlineData("source")]
    [InlineData("work")]
    [InlineData("pixels")]
    [InlineData("output")]
    [InlineData("last-alias")]
    public void LateInvalidityAndBudgetsPublishNoEarlierPoses(string failure)
    {
        using var scratch = new Scratch();
        Prepare(scratch.Input);
        var selected = new DhjAnimationCommand.Options(Model, "rider", [0, 1, 2], Texture: Texture);
        DhjAnimationCommand.Limits? limits = failure switch
        {
            "work" => new DhjAnimationCommand.Limits(1),
            "pixels" => new DhjAnimationCommand.Limits(MaximumTexturePixels: 1),
            "output" => new DhjAnimationCommand.Limits(MaximumOutputBytes: 1),
            _ => null
        };
        if (failure == "source")
        {
            File.AppendAllText(Path.Combine(scratch.Input, "bf.class"), "changed");
        }

        if (failure == "last-alias")
        {
            Directory.CreateDirectory(scratch.Output);
            File.Copy(Path.Combine(scratch.Input, Model), Path.Combine(scratch.Output, "animation.json"));
        }

        Assert.Equal(1, DhjAnimationCommand.Execute(scratch.Input, scratch.Output, selected, limits: limits));
        Assert.Equal(failure == "last-alias" ? 1 : 0,
            Directory.Exists(scratch.Output) ? Directory.GetFiles(scratch.Output).Length : 0);
        if (failure == "last-alias")
        {
            Assert.Equal(File.ReadAllBytes(Path.Combine(scratch.Input, Model)),
                File.ReadAllBytes(Path.Combine(scratch.Output, "animation.json")));
        }
    }

    [Theory]
    [InlineData("1,,2")]
    [InlineData("-1")]
    [InlineData("0.5")]
    public void MalformedTickTokensAreNeverInterpretedAsSeconds(string value)
    {
        Assert.Throws<FormatException>(() => DhjAnimationCommand.ParseTicks(value));
    }

    [Fact]
    public void OverflowingTickAndUnboundedArgumentFail()
    {
        Assert.Throws<OverflowException>(() => DhjAnimationCommand.ParseTicks("999999999999999999999999999"));
        Assert.Throws<InvalidDataException>(() => DhjAnimationCommand.ParseTicks(new string('0', 65537)));
    }

    private void Prepare(string input)
    {
        var path = MobileCorpus.Package(paths.SampleBuildsDir, Package,
            Path.Combine("Tony Hawk's Downhill Jam (J2ME - Variants)", "Variants", Package));
        Assert.SkipWhen(!File.Exists(path), "Imported DHJ corpus unavailable.");
        Assert.Equal(Package, Hash(File.ReadAllBytes(path)));
        using var archive = ZipFile.OpenRead(path);
        foreach (var source in Sources)
        {
            var destination = Path.Combine(input, source);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            using var original = archive.GetEntry(source)!.Open();
            using var output = File.Create(destination);
            original.CopyTo(output);
        }
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private sealed class Scratch : IDisposable
    {
        private readonly string _name = "nmt-dhj-animation-" + Guid.NewGuid().ToString("N");
        private readonly string _parent = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
        private readonly string _root;

        public Scratch()
        {
            _root = Path.Combine(_parent, _name);
            Input = Path.Combine(_root, "input");
            Output = Path.Combine(_root, "out");
            Directory.CreateDirectory(Input);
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