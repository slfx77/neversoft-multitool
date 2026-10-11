using System.Text;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.CLI;

[Collection(nameof(AudioBatchCommandTests))]
public sealed class DdmCommandTests(ITestOutputHelper testOutput)
{
    /// <summary>Both specialized DDM routes retain confirmed GLBs after Blender failure without changing original error visibility or completed-input accounting.</summary>
    /// <param name="placed">Whether an explicit valid PSX layout selects the placed export loop.</param>
    /// <param name="verbose">Whether the original per-input error lines are requested.</param>
    /// <returns>Completion after independently validating both retained GLBs and checking that the original inputs are unchanged.</returns>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Execute_BothWriterFailureRetainsOutputsFromPlacedOrStandaloneInputs(bool placed, bool verbose)
    {
        var validator = GbaGlbExportValidator.Require();
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "input");
        var output = Path.Combine(temp.Path, "output");
        var missingHelper = Path.Combine(temp.Path, "missing-helper[fixture].exe");
        var original = CreateOneTriangleDdm();
        Directory.CreateDirectory(input);
        foreach (var name in new[] { "[first]", "[last]" })
        {
            await File.WriteAllBytesAsync(Path.Combine(input, name + ".ddm"), original,
                TestContext.Current.CancellationToken);
        }
        string? psx = null;
        byte[]? layout = null;
        if (placed)
        {
            psx = Path.Combine(temp.Path, "[layout].psx");
            layout = DdmObservedParserFixtureSource.CreatePsx("triangle", 0, 0, 0);
            await File.WriteAllBytesAsync(psx, layout, TestContext.Current.CancellationToken);
        }
        var result = -1;
        var text = CliConsoleCapture.Run(() => result = DdmCommand.Execute(
            input, output, null, verbose, null, psx, MeshOutputFormat.Both, missingHelper,
            TestContext.Current.CancellationToken));

        Assert.Equal(1, result);
        Assert.Contains("Converted 0/2 files (0 triangles), 2 failed", text, StringComparison.Ordinal);
        Assert.Equal(placed, text.Contains("2 placed level(s)", StringComparison.Ordinal));
        Assert.Equal(2, Directory.GetFiles(output, "*.glb").Length);
        Assert.Empty(Directory.GetFiles(output, "*.blend"));
        Assert.False(File.Exists(missingHelper));
        foreach (var name in new[] { "[first]", "[last]" })
        {
            var retained = "retained " + name + ".ddm -> " + name + ".glb";
            var position = text.IndexOf(retained, StringComparison.Ordinal);
            Assert.True(position >= 0, "Each failed input must report its confirmed output.");
            Assert.Equal(position, text.LastIndexOf(retained, StringComparison.Ordinal));
            var error = name + ": error:";
            if (verbose)
            {
                var errorPosition = text.IndexOf(error, StringComparison.Ordinal);
                Assert.True(errorPosition >= 0 && errorPosition < position,
                    "The unchanged original error must precede retained-output status.");
            }
            else
            {
                Assert.DoesNotContain(error, text, StringComparison.Ordinal);
            }
            Assert.DoesNotContain(name + ": 1 triangles", text, StringComparison.Ordinal);
            var path = Path.Combine(output, name + ".glb");
            Assert.DoesNotContain(path, text, StringComparison.Ordinal);
            var bytes = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);
            Assert.Equal("glTF"u8.ToArray(), bytes[..4]);
            await GbaGlbExportValidator.ValidateAsync(validator, path, testOutput);
            Assert.Equal(original, await File.ReadAllBytesAsync(Path.Combine(input, name + ".ddm"),
                TestContext.Current.CancellationToken));
        }
        if (psx is not null)
        {
            Assert.Equal(layout, await File.ReadAllBytesAsync(psx, TestContext.Current.CancellationToken));
        }
    }

    /// <summary>The original all-level loop continues after partial writer failures and preserves each level's retained GLB and aggregate failure count.</summary>
    /// <returns>Completion after validating actual outputs from both failed levels.</returns>
    [Fact]
    public async Task ExecuteAll_BothWriterFailureContinuesToLaterLevelAndRetainsItsOutput()
    {
        var validator = GbaGlbExportValidator.Require();
        using var temp = new TempDirectory();
        var parent = Path.Combine(temp.Path, "parent");
        var output = Path.Combine(temp.Path, "output");
        var missingHelper = Path.Combine(temp.Path, "missing-helper[fixture].exe");
        var original = CreateOneTriangleDdm();
        foreach (var name in new[] { "[first]", "[last]" })
        {
            var directory = Path.Combine(parent, name);
            Directory.CreateDirectory(directory);
            await File.WriteAllBytesAsync(Path.Combine(directory, name + ".ddm"), original,
                TestContext.Current.CancellationToken);
        }
        var result = -1;
        var text = CliConsoleCapture.Run(() => result = DdmCommand.ExecuteAll(
            parent, output, null, false, null, null, MeshOutputFormat.Both, missingHelper,
            TestContext.Current.CancellationToken));

        Assert.Equal(1, result);
        Assert.Equal(2, Directory.GetFiles(output, "*.glb", SearchOption.AllDirectories).Length);
        Assert.Empty(Directory.GetFiles(output, "*.blend", SearchOption.AllDirectories));
        Assert.Contains("Converted 0/1 files (0 triangles), 1 failed", text, StringComparison.Ordinal);
        Assert.Contains("0/2 levels", text, StringComparison.Ordinal);
        Assert.Contains("2 errors", text, StringComparison.Ordinal);
        Assert.DoesNotContain(": error:", text, StringComparison.Ordinal);
        var previous = -1;
        foreach (var name in new[] { "[first]", "[last]" })
        {
            var retained = "retained " + name + ".ddm -> " + name + ".glb";
            var position = text.IndexOf(retained, StringComparison.Ordinal);
            Assert.True(position > previous, "All-level processing must preserve the existing sorted level order.");
            previous = position;
            var path = Path.Combine(output, name, name + ".glb");
            Assert.DoesNotContain(path, text, StringComparison.Ordinal);
            var bytes = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);
            Assert.Equal("glTF"u8.ToArray(), bytes[..4]);
            await GbaGlbExportValidator.ValidateAsync(validator, path, testOutput);
            Assert.Equal(original, await File.ReadAllBytesAsync(Path.Combine(parent, name, name + ".ddm"),
                TestContext.Current.CancellationToken));
        }
        Assert.False(File.Exists(missingHelper));
    }

    /// <summary>Mixed batches keep normal GLB accounting or confirmed partial outputs and continue after each original failure.</summary>
    /// <param name="format">Original one-writer or combined-writer mode.</param>
    /// <param name="verbose">Whether original successful per-file lines are requested.</param>
    /// <returns>Completion after independently validating both actual GLBs.</returns>
    [Theory]
    [InlineData(MeshOutputFormat.Glb, false)]
    [InlineData(MeshOutputFormat.Glb, true)]
    [InlineData(MeshOutputFormat.Both, false)]
    [InlineData(MeshOutputFormat.Both, true)]
    public async Task ExportFiles_MixedBatchPreservesNormalCountsAndConfirmedPartialOutputs(
        MeshOutputFormat format, bool verbose)
    {
        var validator = GbaGlbExportValidator.Require();
        using var temp = new TempDirectory();
        var output = Path.Combine(temp.Path, "batch");
        var first = Path.Combine(temp.Path, "[first].ddm");
        var bad = Path.Combine(temp.Path, "[bad].ddm");
        var last = Path.Combine(temp.Path, "[last].ddm");
        await File.WriteAllBytesAsync(first, CreateOneTriangleDdm(), TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(bad, "NOPE"u8.ToArray(), TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(last, CreateOneTriangleDdm(), TestContext.Current.CancellationToken);
        var result = -1;
        var text = CliConsoleCapture.Run(() => result = MeshExportCliOptions.ExportFiles(
            [first, bad, last], output, ModelSourceKind.Ddm, format,
            Path.Combine(temp.Path, "missing-helper[fixture].exe"), verbose,
            TestContext.Current.CancellationToken));

        Assert.Equal(1, result);
        Assert.Equal(2, Directory.GetFiles(output, "*.glb", SearchOption.AllDirectories).Length);
        Assert.Empty(Directory.GetFiles(output, "*.blend", SearchOption.AllDirectories));
        Assert.False(File.Exists(Path.Combine(output, "[bad].glb")));
        var partial = format == MeshOutputFormat.Both;
        Assert.Contains(partial ? "Converted 0/3 files (0 triangles), 3 failed"
            : "Converted 2/3 files (2 triangles), 1 failed", text, StringComparison.Ordinal);
        if (partial)
        {
            Assert.Contains("retained [first].ddm -> [first].glb", text, StringComparison.Ordinal);
            Assert.Contains("retained [last].ddm -> [last].glb", text, StringComparison.Ordinal);
            Assert.DoesNotContain("retained [bad].ddm", text, StringComparison.Ordinal);
            Assert.Contains("[first].ddm:", text, StringComparison.Ordinal);
            Assert.Contains("[last].ddm:", text, StringComparison.Ordinal);
            Assert.DoesNotContain("[first].ddm: 1 triangles ->", text, StringComparison.Ordinal);
        }
        else
        {
            Assert.DoesNotContain("retained", text, StringComparison.Ordinal);
            if (verbose)
            {
                Assert.Contains("[first].ddm: 1 triangles -> [first].glb", text, StringComparison.Ordinal);
                Assert.Contains("[last].ddm: 1 triangles -> [last].glb", text, StringComparison.Ordinal);
            }
        }
        Assert.Contains("[bad].ddm:", text, StringComparison.Ordinal);
        foreach (var name in new[] { "[first].glb", "[last].glb" })
        {
            var path = Path.Combine(output, name);
            AssertGlb(path);
            Assert.DoesNotContain(path, text, StringComparison.Ordinal);
            await GbaGlbExportValidator.ValidateAsync(validator, path, testOutput);
        }
        Assert.Equal("NOPE"u8.ToArray(), await File.ReadAllBytesAsync(bad, TestContext.Current.CancellationToken));
    }

    /// <summary>Partial combined exports retain the existing collision planner and report each mirrored path relative to the batch root.</summary>
    /// <param name="verbose">Whether original successful per-file lines are requested.</param>
    /// <returns>Completion after both distinct retained GLBs are independently validated.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExportFiles_DuplicateStemsRetainMirroredPathsAndCallerOrder(bool verbose)
    {
        var validator = GbaGlbExportValidator.Require();
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "input");
        var output = Path.Combine(temp.Path, "output");
        var first = Path.Combine(input, "[zeta]", "[shared].ddm");
        var last = Path.Combine(input, "[alpha]", "[shared].ddm");
        Directory.CreateDirectory(Path.GetDirectoryName(first)!);
        Directory.CreateDirectory(Path.GetDirectoryName(last)!);
        await File.WriteAllBytesAsync(first, CreateOneTriangleDdm(), TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(last, CreateOneTriangleDdm(), TestContext.Current.CancellationToken);
        var result = -1;
        var text = CliConsoleCapture.Run(() => result = MeshExportCliOptions.ExportFiles(
            [first, last], output, ModelSourceKind.Ddm, MeshOutputFormat.Both,
            Path.Combine(temp.Path, "missing-helper.exe"), verbose,
            TestContext.Current.CancellationToken, inputRoot: input));

        Assert.Equal(1, result);
        Assert.Contains("2 file(s) share an output name", text, StringComparison.Ordinal);
        Assert.Contains("Converted 0/2 files (0 triangles), 2 failed", text, StringComparison.Ordinal);
        Assert.Equal(2, Directory.GetFiles(output, "*.glb", SearchOption.AllDirectories).Length);
        Assert.Empty(Directory.GetFiles(output, "*.blend", SearchOption.AllDirectories));
        var earlier = -1;
        foreach (var folder in new[] { "[zeta]", "[alpha]" })
        {
            var relative = Path.Combine(folder, "[shared].glb");
            var status = "retained [shared].ddm -> " + relative;
            var position = text.IndexOf(status, StringComparison.Ordinal);
            Assert.True(position > earlier, "Retained status must follow caller input order.");
            earlier = position;
            var path = Path.Combine(output, relative);
            AssertGlb(path);
            Assert.DoesNotContain(path, text, StringComparison.Ordinal);
            await GbaGlbExportValidator.ValidateAsync(validator, path, testOutput);
        }
    }

    /// <summary>Cancellation at a later input preserves an earlier completed file and propagates the original token without classifying cancellation as failure.</summary>
    /// <returns>Completion after validating the retained first file and checking the canceled input has no output.</returns>
    [Fact]
    public async Task ExportFiles_LaterInputCancellationPreservesCompletedOutputAndOriginalToken()
    {
        var validator = GbaGlbExportValidator.Require();
        using var temp = new TempDirectory();
        var output = Path.Combine(temp.Path, "output");
        var first = Path.Combine(temp.Path, "first.ddm");
        var last = Path.Combine(temp.Path, "last.ddm");
        await File.WriteAllBytesAsync(first, CreateOneTriangleDdm(), TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(last, CreateOneTriangleDdm(), TestContext.Current.CancellationToken);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        OperationCanceledException? failure = null;
        var text = CliConsoleCapture.Run(() => failure = Assert.Throws<OperationCanceledException>(() =>
            MeshExportCliOptions.ExportFiles([first, last], output, ModelSourceKind.Ddm,
                MeshOutputFormat.Glb, null, true, cancellation.Token,
                hasPlacedPsxCompanion: file =>
                {
                    if (file == last)
                    {
                        Assert.True(File.Exists(Path.Combine(output, "first.glb")));
                        cancellation.Cancel(); // The synchronous original input callback cancels on its own stack.
                    }
                    return false;
                })));

        Assert.NotNull(failure);
        Assert.Equal(cancellation.Token, failure.CancellationToken);
        var glb = Assert.Single(Directory.GetFiles(output, "*.glb"));
        Assert.Equal("first.glb", Path.GetFileName(glb));
        Assert.Contains("first.ddm: 1 triangles -> first.glb", text, StringComparison.Ordinal);
        Assert.DoesNotContain("retained last.ddm", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Converted", text, StringComparison.Ordinal);
        Assert.DoesNotContain("failed", text, StringComparison.Ordinal);
        await GbaGlbExportValidator.ValidateAsync(validator, glb, testOutput);
    }

    [Fact]
    public void FindDuplicateOutputStems_UsesExactStemIdentity()
    {
        var lowerCasePath = Path.Combine("input", "clip.ddm");
        var sameStemPath = Path.Combine("input", "clip.DDM");
        var upperCasePath = Path.Combine("input", "CLIP.DdM");

        Assert.Equal(
            ["clip"],
            DdmCommand.FindDuplicateOutputStems([lowerCasePath, sameStemPath]));
        Assert.Empty(DdmCommand.FindDuplicateOutputStems([lowerCasePath, upperCasePath]));
    }

    [Fact]
    public void Execute_MissingAndEmptyDirectories_PreserveExitContracts()
    {
        using var temp = new TempDirectory();
        var missing = Path.Combine(temp.Path, "[missing]");
        var empty = Path.Combine(temp.Path, "empty");
        var missingOutput = Path.Combine(temp.Path, "missing-output");
        var emptyOutput = Path.Combine(temp.Path, "empty-output");
        Directory.CreateDirectory(empty);

        Assert.Equal(1, Execute(missing, missingOutput));
        Assert.Equal(0, Execute(empty, emptyOutput));
        Assert.False(Directory.Exists(missingOutput));
        Assert.False(Directory.Exists(emptyOutput));
    }

    [Fact]
    public void Execute_MixedBracketedBatch_PreservesValidArtifactAndReturnsFailure()
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "input");
        var output = Path.Combine(temp.Path, "output");
        var textures = Path.Combine(temp.Path, "[textures]");
        var ddx = Path.Combine(temp.Path, "[ddx]");
        Directory.CreateDirectory(input);
        Directory.CreateDirectory(textures);
        Directory.CreateDirectory(ddx);
        File.WriteAllBytes(Path.Combine(input, "[good].ddm"), CreateOneTriangleDdm());
        File.WriteAllBytes(Path.Combine(input, "[bad].ddm"), "NOPE"u8.ToArray());

        var result = Execute(input, output, textures, true, ddx);

        Assert.Equal(1, result);
        var goodOutput = Path.Combine(output, "[good].glb");
        AssertGlb(goodOutput);
        Assert.False(File.Exists(Path.Combine(output, "[bad].glb")));
        Assert.Equal(goodOutput, Assert.Single(Directory.EnumerateFiles(output)));
    }

    [Fact]
    public void Execute_EmptyAcceptedDdm_ReturnsFailureWithoutArtifact()
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "input");
        var output = Path.Combine(temp.Path, "output");
        Directory.CreateDirectory(input);
        File.WriteAllBytes(Path.Combine(input, "[empty].ddm"), CreateEmptyDdm());

        Assert.Equal(1, Execute(input, output, verbose: true));
        Assert.True(Directory.Exists(output));
        Assert.Empty(Directory.EnumerateFileSystemEntries(output));
    }

    /// <summary>A valid explicit layout file remains accepted as the companion path, preserving the original successful export assertions.</summary>
    /// <returns>Completion after validating the actual placed GLB on hosts with the existing validator support.</returns>
    [Fact]
    public async Task Execute_ExplicitPsxFile_IsAcceptedAsACompanionPath()
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "input");
        var output = Path.Combine(temp.Path, "output");
        var psx = Path.Combine(temp.Path, "[layout].psx");
        Directory.CreateDirectory(input);
        await File.WriteAllBytesAsync(Path.Combine(input, "level.ddm"), CreateOneTriangleDdm(),
            TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(psx, DdmObservedParserFixtureSource.CreatePsx("triangle", 0, 0, 0),
            TestContext.Current.CancellationToken);

        Assert.Equal(0, Execute(input, output, psxPath: psx));
        AssertGlb(Path.Combine(output, "level.glb"));
        if (OperatingSystem.IsWindows())
        {
            await GbaGlbExportValidator.ValidateAsync(GbaGlbExportValidator.Require(),
                Path.Combine(output, "level.glb"), testOutput);
        }
    }

    /// <summary>An existing explicit file with malformed layout bytes fails without exporting an unplaced substitute.</summary>
    [Fact]
    public void Execute_MalformedExplicitPsxFile_RemainsFailureWithoutArtifact()
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "input");
        var output = Path.Combine(temp.Path, "output");
        var psx = Path.Combine(temp.Path, "[layout].psx");
        Directory.CreateDirectory(input);
        File.WriteAllBytes(Path.Combine(input, "level.ddm"), CreateOneTriangleDdm());
        File.WriteAllBytes(psx, "NOPE"u8.ToArray());

        var text = CliConsoleCapture.Run(() => Assert.Equal(1, Execute(input, output, verbose: true, psxPath: psx)));
        Assert.Contains("no valid placement layout", text, StringComparison.Ordinal);
        Assert.Contains("Converted 0/1 files (0 triangles), 1 failed", text, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(output));
    }

    [Fact]
    public void Execute_PreCancelled_PropagatesWithoutOutput()
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "input");
        var output = Path.Combine(temp.Path, "output");
        Directory.CreateDirectory(input);
        File.WriteAllBytes(Path.Combine(input, "level.ddm"), CreateOneTriangleDdm());
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            TestContext.Current.CancellationToken);
        cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            Execute(input, output, cancellationToken: cancellation.Token));
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public void ExecuteAll_MissingEmptyAndPreCancelled_PreserveContracts()
    {
        using var temp = new TempDirectory();
        var missing = Path.Combine(temp.Path, "[missing]");
        var empty = Path.Combine(temp.Path, "empty");
        var missingOutput = Path.Combine(temp.Path, "missing-output");
        var emptyOutput = Path.Combine(temp.Path, "empty-output");
        var cancelledOutput = Path.Combine(temp.Path, "cancelled-output");
        Directory.CreateDirectory(empty);

        Assert.Equal(1, ExecuteAll(missing, missingOutput));
        Assert.Equal(0, ExecuteAll(empty, emptyOutput));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            TestContext.Current.CancellationToken);
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            ExecuteAll(empty, cancelledOutput, cancellationToken: cancellation.Token));

        Assert.False(Directory.Exists(missingOutput));
        Assert.False(Directory.Exists(emptyOutput));
        Assert.False(Directory.Exists(cancelledOutput));
    }

    [Fact]
    public void ExecuteAll_MixedLevels_PreservesValidArtifactAndAggregatesFailure()
    {
        using var temp = new TempDirectory();
        var parent = Path.Combine(temp.Path, "parent");
        var goodLevel = Path.Combine(parent, "[good-level]");
        var badLevel = Path.Combine(parent, "[bad-level]");
        var output = Path.Combine(temp.Path, "output");
        Directory.CreateDirectory(goodLevel);
        Directory.CreateDirectory(badLevel);
        File.WriteAllBytes(Path.Combine(goodLevel, "good.ddm"), CreateOneTriangleDdm());
        File.WriteAllBytes(Path.Combine(badLevel, "bad.ddm"), "NOPE"u8.ToArray());

        Assert.Equal(1, ExecuteAll(parent, output, verbose: true));
        AssertGlb(Path.Combine(output, "[good-level]", "good.glb"));
        var badOutput = Path.Combine(output, "[bad-level]");
        Assert.True(Directory.Exists(badOutput));
        Assert.Empty(Directory.EnumerateFileSystemEntries(badOutput));
    }

    [Fact]
    public void ExecuteAll_ForwardsExplicitDdxDirectoryToEachLevel()
    {
        using var temp = new TempDirectory();
        var parent = Path.Combine(temp.Path, "parent");
        var firstLevel = Path.Combine(parent, "first");
        var secondLevel = Path.Combine(parent, "second");
        var output = Path.Combine(temp.Path, "output");
        var ddx = Path.Combine(temp.Path, "[ddx]");
        Directory.CreateDirectory(firstLevel);
        Directory.CreateDirectory(secondLevel);
        Directory.CreateDirectory(ddx);
        File.WriteAllBytes(Path.Combine(firstLevel, "first.ddm"), CreateOneTriangleDdm());
        File.WriteAllBytes(Path.Combine(secondLevel, "second.ddm"), CreateOneTriangleDdm());
        File.WriteAllBytes(Path.Combine(ddx, "first.ddx"), "NOPE"u8.ToArray());
        File.WriteAllBytes(Path.Combine(ddx, "second.ddx"), "NOPE"u8.ToArray());

        var result = DdmCommand.Create()
            .Parse([parent, "--all", "--output", output, "--ddx", ddx])
            .Invoke();

        Assert.Equal(1, result);
        foreach (var levelName in new[] { "first", "second" })
        {
            var levelOutput = Path.Combine(output, levelName);
            Assert.True(Directory.Exists(levelOutput));
            Assert.Empty(Directory.EnumerateFileSystemEntries(levelOutput));
        }
    }

    private static int Execute(
        string input,
        string output,
        string? textures = null,
        bool verbose = false,
        string? ddxPath = null,
        string? psxPath = null,
        CancellationToken? cancellationToken = null)
    {
        return DdmCommand.Execute(
            input,
            output,
            textures,
            verbose,
            ddxPath,
            psxPath,
            MeshOutputFormat.Glb,
            null,
            cancellationToken ?? TestContext.Current.CancellationToken);
    }

    private static int ExecuteAll(
        string parent,
        string output,
        string? textures = null,
        bool verbose = false,
        string? ddxPath = null,
        string? psxPath = null,
        CancellationToken? cancellationToken = null)
    {
        return DdmCommand.ExecuteAll(
            parent,
            output,
            textures,
            verbose,
            ddxPath,
            psxPath,
            MeshOutputFormat.Glb,
            null,
            cancellationToken ?? TestContext.Current.CancellationToken);
    }

    private static byte[] CreateEmptyDdm()
    {
        var data = new byte[12];
        data[0] = 1;
        return data;
    }

    private static byte[] CreateOneTriangleDdm()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, true);

        writer.Write(1u);
        writer.Write(416u);
        writer.Write(1u);
        writer.Write(20u);
        writer.Write(408u);

        writer.Write(0u);
        writer.Write(0x12345678u);
        writer.Write(0f);
        writer.Write(0f);
        writer.Write(0f);
        writer.Write(0u);
        writer.Write(0u);
        WriteFixedAscii(writer, "triangle", 64);
        for (var i = 0; i < 7; i++)
        {
            writer.Write(0f);
        }

        writer.Write(1u);
        writer.Write(3u);
        writer.Write(3u);
        writer.Write(1u);

        WriteFixedAscii(writer, "mat", 64);
        WriteFixedAscii(writer, "No_Texture_Map", 64);
        writer.Write(0u);
        writer.Write((byte)255);
        writer.Write((byte)255);
        writer.Write((byte)255);
        writer.Write((byte)255);
        writer.Write(0f);
        writer.Write(0f);
        writer.Write(0f);
        writer.Write(0u);

        WriteVertex(writer, 0f, 0f, 0f, 0f, 0f);
        WriteVertex(writer, 1f, 0f, 0f, 1f, 0f);
        WriteVertex(writer, 0f, 1f, 0f, 0f, 1f);

        writer.Write((ushort)0);
        writer.Write((ushort)1);
        writer.Write((ushort)2);
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write((ushort)3);
        writer.Flush();

        var data = stream.ToArray();
        Assert.Equal(428, data.Length);
        return data;
    }

    private static void WriteVertex(
        BinaryWriter writer,
        float x,
        float y,
        float z,
        float u,
        float v)
    {
        writer.Write(x);
        writer.Write(y);
        writer.Write(z);
        writer.Write(0f);
        writer.Write(0f);
        writer.Write(1f);
        writer.Write((byte)255);
        writer.Write((byte)255);
        writer.Write((byte)255);
        writer.Write((byte)255);
        writer.Write(u);
        writer.Write(v);
    }

    private static void WriteFixedAscii(BinaryWriter writer, string value, int byteLength)
    {
        var bytes = new byte[byteLength];
        Encoding.ASCII.GetBytes(value).CopyTo(bytes, 0);
        writer.Write(bytes);
    }

    private static void AssertGlb(string path)
    {
        Assert.True(File.Exists(path), $"Expected GLB at {path}");
        Assert.Equal("glTF"u8.ToArray(), File.ReadAllBytes(path)[..4]);
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), $"nmt-ddm-command-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, true);
            }
        }
    }
}
