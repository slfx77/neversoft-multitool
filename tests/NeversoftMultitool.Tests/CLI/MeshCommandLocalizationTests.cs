using System.CommandLine;
using System.Globalization;
using System.Text.RegularExpressions;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Settings;
using NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;
using SharpGLTF.Schema2;
using Slfx77.Multitool.Core.Localization;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Checks localized mesh reporting through actual conversion, failed inputs and retained writer output.</summary>
/// <param name="testOutput">Records independent validation of every produced GLB.</param>
[Collection(nameof(AudioBatchCommandTests))]
public sealed class MeshCommandLocalizationTests(ITestOutputHelper testOutput)
{
    /// <summary>A command retains its construction catalog for validation and discovery after its scope has retired.</summary>
    [Fact]
    public void Command_CapturedPseudoCatalogSurvivesScopeForValidationAndDiscovery()
    {
        using var fixture = new FixtureDirectory();
        var missing = Path.Combine(fixture.Path, "[missing]{0}");
        var empty = Path.Combine(fixture.Path, "empty");
        var output = Path.Combine(fixture.Path, "output");
        Directory.CreateDirectory(empty);
        var previous = CliHelp.Catalog;
        Command command;
        using (CliHelp.Use(ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"), pseudoLocalize: true)))
        {
            command = MeshCommand.Create();
        }

        Assert.Same(previous, CliHelp.Catalog);
        using (CliHelp.Use(ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"))))
        {
            var exitCode = -1;
            var missingText = CliConsoleCapture.Run(() => exitCode = Invoke(command, missing, "-o", output));
            Assert.Equal(1, exitCode);
            Assert.Contains("Path not found: " + missing, missingText, StringComparison.Ordinal);

            var emptyText = CliConsoleCapture.Run(() => exitCode = Invoke(command, empty, "-o", output));
            Assert.Equal(0, exitCode);
            Assert.Contains("No supported mesh files found.", emptyText, StringComparison.Ordinal);

            var invalidText = CliConsoleCapture.Run(() => exitCode = Invoke(command, missing, "-o", output,
                "--format", "[invalid]{0}"));
            Assert.Equal(1, exitCode);
            Assert.Contains("--format must be one of: glb, blend, both", invalidText, StringComparison.Ordinal);
            foreach (var text in new[] { missingText, emptyText, invalidText })
            {
                Assert.Contains("~~~", text, StringComparison.Ordinal);
                Assert.DoesNotContain("CLI.Mesh.", text, StringComparison.Ordinal);
            }
        }

        Assert.Same(previous, CliHelp.Catalog);
        Assert.False(Directory.Exists(missing));
        Assert.False(Directory.Exists(output));
        Assert.Empty(Directory.EnumerateFileSystemEntries(empty));
    }

    /// <summary>Actual mixed conversion retains the valid model, original parser diagnostic and caller's numeric culture.</summary>
    /// <param name="cultureName">The numeric culture, independent of the presentation catalog.</param>
    /// <param name="pseudoLocalize">Whether authored captions receive pseudo-localization.</param>
    /// <returns>Completion after independent validation and source-preservation checks.</returns>
    [Theory]
    [InlineData("en-US", false)]
    [InlineData("fr-FR", false)]
    [InlineData("en-US", true)]
    [InlineData("fr-FR", true)]
    public async Task Execute_MixedBatchPreservesConversionDiagnosticsAndNumericCulture(string cultureName,
        bool pseudoLocalize)
    {
        var validator = GbaGlbExportValidator.Require();
        using var fixture = new FixtureDirectory();
        var input = Path.Combine(fixture.Path, "input");
        var output = Path.Combine(fixture.Path, "output");
        Directory.CreateDirectory(input);
        var originals = new Dictionary<string, byte[]>
        {
            ["[bad]{0}.ddm"] = "NOPE"u8.ToArray(),
            ["[good]{0}.ddm"] = DdmObservedParserFixtureSource.CreateDdm("sample")
        };
        foreach (var (name, bytes) in originals)
        {
            File.WriteAllBytes(Path.Combine(input, name), bytes);
        }

        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
            var catalog = ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"), pseudoLocalize);
            var exitCode = -1;
            var text = CliConsoleCapture.Run(() => exitCode = Execute(input, output, catalog));
            Assert.Equal(1, exitCode);
            var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            Assert.Contains("Found 2 mesh file(s)", lines[0], StringComparison.Ordinal);
            Assert.Contains("Converted 1/2 files (1 triangles) in ", lines[^1], StringComparison.Ordinal);
            Assert.Contains("1 failed", lines[^1], StringComparison.Ordinal);
            Assert.Matches(@"in \d+" + Regex.Escape(CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator) +
                @"\ds", lines[^1]);
            var error = Assert.Single(lines, line => line.Contains("error [bad]{0}.ddm:", StringComparison.Ordinal));
            Assert.Contains("[bad]{0}.ddm: DDM file header range (0, 12) exceeds the 4-byte file", error,
                StringComparison.Ordinal);
            var success = Assert.Single(lines, line => line.Contains("ok [good]{0}.ddm", StringComparison.Ordinal));
            Assert.Contains("[good]{0}.ddm (DDM Mesh): 1 triangles -> [good]{0}.glb", success,
                StringComparison.Ordinal);
            Assert.True(Array.IndexOf(lines, error) < Array.IndexOf(lines, success),
                "An earlier malformed input must not prevent the later valid conversion.");
            foreach (var line in new[] { lines[0], error, success, lines[^1] })
            {
                Assert.Equal(pseudoLocalize, line.Contains("~~~", StringComparison.Ordinal));
            }
            Assert.DoesNotContain("CLI.Mesh.", text, StringComparison.Ordinal);

            var glb = Assert.Single(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
            Assert.Equal("[good]{0}.glb", Path.GetFileName(glb));
            AssertSingleTriangle(glb);
            await GbaGlbExportValidator.ValidateAsync(validator, glb, testOutput);
            foreach (var (name, bytes) in originals)
            {
                var path = Path.Combine(input, name);
                Assert.Equal(bytes, File.ReadAllBytes(path));
                using var released = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
                Assert.Equal(bytes.LongLength, released.Length);
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    /// <summary>A localized command retains a confirmed GLB after the real Blender writer rejects its missing helper.</summary>
    /// <returns>Completion after validating the retained model without marking the failed pair as converted.</returns>
    [Fact]
    public async Task Command_CapturedPseudoCatalogRetainsGlbAndRawBlenderFailure()
    {
        var validator = GbaGlbExportValidator.Require();
        using var fixture = new FixtureDirectory();
        var input = Path.Combine(fixture.Path, "[model]{0}.ddm");
        var output = Path.Combine(fixture.Path, "output");
        var helper = Path.Combine(fixture.Path, "missing[helper]{0}.exe");
        var original = DdmObservedParserFixtureSource.CreateDdm("sample");
        File.WriteAllBytes(input, original);
        var previous = CliHelp.Catalog;
        Command command;
        using (CliHelp.Use(ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"), pseudoLocalize: true)))
        {
            command = MeshCommand.Create();
        }
        Assert.Same(previous, CliHelp.Catalog);

        var exitCode = -1;
        var text = CliConsoleCapture.Run(() => exitCode = Invoke(command, input, "-o", output, "--verbose",
            "--format", "both", "--blender-helper", helper));
        Assert.Equal(1, exitCode);
        var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var error = Assert.Single(lines, line => line.Contains("error [model]{0}.ddm:", StringComparison.Ordinal));
        Assert.Contains("Blender was not found at the specified path: " + helper, error, StringComparison.Ordinal);
        var retained = Assert.Single(lines,
            line => line.Contains("retained [model]{0}.ddm -> [model]{0}.glb", StringComparison.Ordinal));
        Assert.True(Array.IndexOf(lines, error) < Array.IndexOf(lines, retained));
        Assert.Contains("Converted 0/1 files (0 triangles)", lines[^1], StringComparison.Ordinal);
        Assert.Contains("1 failed", lines[^1], StringComparison.Ordinal);
        foreach (var line in new[] { lines[0], error, retained, lines[^1] })
        {
            Assert.Contains("~~~", line, StringComparison.Ordinal);
        }
        Assert.DoesNotContain("ok [model]{0}.ddm", text, StringComparison.Ordinal);
        Assert.DoesNotContain("CLI.Mesh.", text, StringComparison.Ordinal);
        Assert.False(File.Exists(helper));
        var glb = Assert.Single(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
        Assert.Equal("[model]{0}.glb", Path.GetFileName(glb));
        Assert.DoesNotContain(glb, text, StringComparison.Ordinal);
        AssertSingleTriangle(glb);
        await GbaGlbExportValidator.ValidateAsync(validator, glb, testOutput);
        Assert.Equal(original, File.ReadAllBytes(input));
        using var released = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Equal(original.LongLength, released.Length);
        Assert.Same(previous, CliHelp.Catalog);
    }

    /// <summary>Reads the real writer output and requires exactly the fixture's single triangle.</summary>
    private static void AssertSingleTriangle(string glb)
    {
        using var stream = File.OpenRead(glb);
        var model = ModelRoot.ReadGLB(stream);
        var primitive = Assert.Single(Assert.Single(model.LogicalMeshes).Primitives);
        Assert.Single(primitive.GetTriangleIndices());
    }

    /// <summary>Invokes the real command action while allowing unexpected exceptions to reach the test.</summary>
    private static int Invoke(Command command, params string[] arguments) =>
        command.Parse(arguments).Invoke(new InvocationConfiguration { EnableDefaultExceptionHandler = false });

    /// <summary>Runs the existing mesh conversion with an explicit presentation catalog and unchanged options.</summary>
    private static int Execute(string input, string output, IStringCatalog catalog) =>
        MeshCommand.Execute(input, output, null, null, null, null, null, 1f, WorldzoneTimeOfDay.All, null, true,
            MeshOutputFormat.Glb, null, MeshAnimationExportOptions.None, TestContext.Current.CancellationToken,
            catalog: catalog);

    /// <summary>Owns only this test's generated source bytes and outputs inside the repository's TestOutput directory.</summary>
    private sealed class FixtureDirectory : IDisposable
    {
        /// <summary>Creates a unique directory without changing original game fixtures or using system temporary storage.</summary>
        internal FixtureDirectory()
        {
            DirectoryInfo? repository = new(AppContext.BaseDirectory);
            while (repository != null && !File.Exists(System.IO.Path.Combine(repository.FullName, "NeversoftMultitool.slnx")))
            {
                repository = repository.Parent;
            }
            if (repository == null)
            {
                throw new DirectoryNotFoundException("Cannot locate the NeversoftMultitool test checkout.");
            }
            Path = System.IO.Path.Combine(repository.FullName, "TestOutput", "mesh-localization-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        /// <summary>Gets the newly created directory exclusively owned by this test.</summary>
        internal string Path { get; }

        /// <summary>Deletes the owned tree after conversion, file reads and validator retirement have finished.</summary>
        public void Dispose() => Directory.Delete(Path, true);
    }
}
