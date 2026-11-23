using System.Buffers.Binary;
using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using NeversoftMultitool.Tests.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.CLI;

[Collection(nameof(AudioBatchCommandTests))]
public sealed class MeshInfoCommandTests(TestPaths paths)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RegisteredInfoPrintsTriangleCountsWithoutWritingAnExport(bool json)
    {
        var temp = Directory.CreateTempSubdirectory("nmt-mesh-info-");
        try
        {
            var path = Path.Combine(temp.FullName, "one triangle.DDM");
            await File.WriteAllBytesAsync(path, DdmObservedParserFixtureSource.CreateDdm("triangle"),
                TestContext.Current.CancellationToken);
            var (exitCode, output) = await InvokeInfo(path, json);
            Assert.Equal(1, exitCode);
            if (json)
            {
                using var info = JsonDocument.Parse(output);
                AssertCounts(info.RootElement, 3, 1);
                AssertMaterialPreparation(info.RootElement, "nmt.ddm.textureStages");
            }
            else
            {
                Assert.Contains("vertices: 3", output, StringComparison.Ordinal);
                Assert.Contains("faces: 1", output, StringComparison.Ordinal);
            }
            Assert.Equal([path], Directory.GetFileSystemEntries(temp.FullName));
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task DdmSuffixAloneDoesNotIdentifyUnrelatedContent()
    {
        var temp = Directory.CreateTempSubdirectory("nmt-mesh-not-ddm-");
        try
        {
            var path = Path.Combine(temp.FullName, "renamed.ddm");
            await File.WriteAllBytesAsync(path, "These bytes are not a DDM header."u8.ToArray(),
                TestContext.Current.CancellationToken);
            var (exitCode, output) = await InvokeInfo(path, json: true);
            using var info = JsonDocument.Parse(output);
            Assert.Equal(1, exitCode);
            Assert.Equal("NotAModel", info.RootElement.GetProperty("status").GetString());
            Assert.False(info.RootElement.TryGetProperty("vertices", out _));
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Fact]
    public void MeshWithInputAndOutputStillSelectsTheExportCommand()
    {
        var result = Program.BuildRootCommand().Parse(["mesh", "triangle.ddm", "-o", "converted"]);
        Assert.Empty(result.Errors);
        Assert.Equal("mesh", result.CommandResult.Command.Name);
    }

    [Fact]
    public async Task FormatsListsBothInspectionReadersAndTheRegisteredWriters()
    {
        var (exitCode, output) = await InvokeMesh(["mesh", "formats", "--json"]);
        Assert.Equal(0, exitCode);
        using var document = JsonDocument.Parse(output);
        var catalog = document.RootElement;
        Assert.Equal("multitool.mesh-formats/1", catalog.GetProperty("schema").GetString());
        foreach (var formatId in new[] { "nmt.ddm", "nmt.psx" })
        {
            var reader = Assert.Single(catalog.GetProperty("readers").EnumerateArray(),
                row => row.GetProperty("formatId").GetString() == formatId);
            Assert.True(reader.GetProperty("supportsInspectionWithoutPixelDecoding").GetBoolean());
        }
        var formats = catalog.GetProperty("writers").EnumerateArray()
            .Select(row => row.GetProperty("format").GetString()).ToArray();
        Assert.Contains("glb", formats);
        Assert.Contains("blend", formats);
    }

    [Fact]
    public void ExecutableWritesOneJsonDocumentToStdoutForEachInspectionCommand()
    {
        var directory = Directory.CreateTempSubdirectory("nmt-mesh-stdout-");
        try
        {
            var source = Path.Combine(directory.FullName, "model.ddm");
            File.WriteAllBytes(source, DdmObservedParserFixtureSource.CreateDdm("triangle"));
            AssertJson(["mesh", "formats", "--json"], "multitool.mesh-formats/1", 0);
            AssertJson(["mesh", "info", source, "--json"], "multitool.mesh-info/1", 1);
        }
        finally
        {
            directory.Delete(recursive: true);
        }

        static void AssertJson(string[] args, string schema, int expectedExitCode)
        {
            Assert.True(Program.IsCliMode(args));
            var previousWriter = Console.Out;
            var previousEncoding = Console.OutputEncoding;
            using var stdout = new StringWriter(CultureInfo.InvariantCulture);
            try
            {
                Console.SetOut(stdout);
                var decoration = CliConsoleCapture.Run(() => Assert.Equal(expectedExitCode, Program.Main(args)));
                Assert.Empty(decoration);
            }
            finally
            {
                Console.OutputEncoding = previousEncoding;
                Console.SetOut(previousWriter);
            }
            using var document = JsonDocument.Parse(stdout.ToString());
            Assert.Equal(schema, document.RootElement.GetProperty("schema").GetString());
        }
    }

    [Theory]
    [InlineData(false, "Rgb")]
    [InlineData(true, "Rgba")]
    [InlineData(null, "Unknown")]
    public async Task PublicInfoReportsTheNamedDdxMemberAndItsVisibleBc1Channels(bool? visibleAlpha, string channels)
    {
        var directory = Directory.CreateTempSubdirectory("nmt-ddm-companion-");
        try
        {
            var token = TestContext.Current.CancellationToken;
            var source = Path.Combine(directory.FullName, "example.DDM");
            await File.WriteAllBytesAsync(source, DdmObservedParserFixtureSource.CreateDdm("triangle", [0, 1, 2], "Tile"),
                token);
            var firstName = visibleAlpha.HasValue ? "tile.dds" : "unrelated.dds";
            var duplicateName = visibleAlpha.HasValue ? "TILE.DDS" : "UNRELATED.DDS";
            var ddx = DdxArchiveTests.BuildDdx((firstName, CreateClippedBc1(visibleAlpha == true)),
                (duplicateName, CreateClippedBc1(visibleAlpha != true)));
            await File.WriteAllBytesAsync(Path.ChangeExtension(source, ".DDX"), ddx, token);

            var (exitCode, output) = await InvokeInfo(source, json: true);
            Assert.Equal(1, exitCode);
            using var info = JsonDocument.Parse(output);
            AssertCounts(info.RootElement, 3, 1);
            AssertMaterialPreparation(info.RootElement, "nmt.ddm.textureStages");
            var texture = Assert.Single(info.RootElement.GetProperty("textures").EnumerateArray());
            Assert.Equal("Tile", texture.GetProperty("name").GetString());
            Assert.Equal(channels, texture.GetProperty("channels").GetString());
            if (visibleAlpha.HasValue)
            {
                Assert.Equal("DDS", texture.GetProperty("container").GetString());
                Assert.Equal("BC1", texture.GetProperty("compression").GetString());
                Assert.Equal(3, texture.GetProperty("width").GetInt32());
                Assert.Equal(1, texture.GetProperty("height").GetInt32());
                Assert.Equal(4d, texture.GetProperty("bitsPerPixel").GetDouble());
                var mips = texture.GetProperty("mipLevels");
                Assert.Equal(2, mips.GetArrayLength());
                Assert.Equal(1, mips[1].GetProperty("width").GetInt32());
            }
            else
            {
                Assert.Equal(JsonValueKind.Null, texture.GetProperty("width").ValueKind);
                Assert.False(string.IsNullOrWhiteSpace(texture.GetProperty("missingReason").GetString()));
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static byte[] CreateClippedBc1(bool visibleAlpha)
    {
        var dds = DdmTextureSourceStateTests.CreateDds();
        BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(16), 3);
        // Equal endpoints enable punch-through. Mip 0 selects only padded x=3 and y=1.
        dds.AsSpan(128).Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(132), (3u << 6) | (3u << 8));
        // In the 1x1 mip only selector 0 addresses a visible texel. Selector 1 is padding.
        BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(140), visibleAlpha ? 3u : 3u << 2);
        return dds;
    }

    [CorpusFact]
    public async Task OriginalThps2xEarthReportsSourceDomainVerticesAndDrawableStripFaces()
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "THPS2X originals are unavailable.");
        var file = Path.Combine(paths.SampleBuildsDir, "Tony Hawk's Pro Skater 2X (2001-11-3, Xbox - Final)",
            "frontend", "earth.DDM");
        Assert.SkipWhen(!File.Exists(file), "The THPS2X frontend earth.DDM original is unavailable.");
        Assert.SkipWhen(!File.Exists(Path.ChangeExtension(file, ".DDX")), "The original earth.DDX is unavailable.");
        var (exitCode, output) = await InvokeInfo(file, json: true);
        Assert.Equal(1, exitCode);
        using var info = JsonDocument.Parse(output);
        AssertMaterialPreparation(info.RootElement, "nmt.ddm.textureStages");
        // The sphere01 object has one 658-index strip. 118 three-index windows are degenerate.
        AssertCounts(info.RootElement, 347, 540);
        var texture = Assert.Single(info.RootElement.GetProperty("textures").EnumerateArray());
        Assert.Equal("Mother Earth", texture.GetProperty("name").GetString());
        Assert.Equal("BC1", texture.GetProperty("compression").GetString());
        Assert.Equal(1024, texture.GetProperty("width").GetInt32());
        Assert.Equal(512, texture.GetProperty("height").GetInt32());
    }

    [CorpusFact]
    public async Task RetailPlayStationBankCountsAuthoredQuadsAndSharedPoints()
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "THPS1 originals are unavailable.");
        var file = Path.Combine(paths.SampleBuildsDir, "Tony Hawk's Pro Skater (1999-8-22, PSX - Final)",
            "CD", "skburn_o.psx");
        Assert.SkipWhen(!File.Exists(file), "The original THPS1 skburn_o.psx object bank is unavailable.");
        var (exitCode, output) = await InvokeInfo(file, json: true);
        Assert.Equal(0, exitCode);
        using var info = JsonDocument.Parse(output);
        var model = info.RootElement;
        // The native draw packets contain 16 triangles and 48 quads sharing 65 stored points.
        AssertCounts(model, 65, 64);
        Assert.False(model.GetProperty("isAnimated").GetBoolean());
        Assert.False(model.GetProperty("hasSkeleton").GetBoolean());
        Assert.Empty(model.GetProperty("textures").EnumerateArray());
    }

    private static Task<(int ExitCode, string Output)> InvokeInfo(string path, bool json) =>
        InvokeMesh(json ? ["mesh", "info", path, "--json"] : ["mesh", "info", path]);

    private static async Task<(int ExitCode, string Output)> InvokeMesh(string[] args)
    {
        var parsed = Program.BuildRootCommand().Parse(args);
        Assert.Empty(parsed.Errors);
        Assert.Equal(args[1], parsed.CommandResult.Command.Name);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        var code = await parsed.InvokeAsync(new InvocationConfiguration
        {
            Output = output,
            EnableDefaultExceptionHandler = false
        }, TestContext.Current.CancellationToken);
        return (code, output.ToString());
    }

    private static void AssertCounts(JsonElement info, int vertices, int faces)
    {
        Assert.Equal("multitool.mesh-info/1", info.GetProperty("schema").GetString());
        Assert.Equal("Completed", info.GetProperty("status").GetString());
        Assert.Equal(vertices, info.GetProperty("vertices").GetInt32());
        Assert.Equal(faces, info.GetProperty("faces").GetInt32());
    }

    internal static void AssertMaterialPreparation(JsonElement info, string code)
    {
        Assert.Equal("Completed", info.GetProperty("status").GetString());
        Assert.Null(info.GetProperty("cleanupFailure").GetString());
        var writers = info.GetProperty("writers").EnumerateArray().ToArray();
        Assert.Equal(["blend", "glb"], writers.Select(writer => writer.GetProperty("format").GetString()).Order());
        Assert.All(writers, writer => Assert.Contains(code, writer.GetProperty("failure").GetString(), StringComparison.Ordinal));
    }
}
