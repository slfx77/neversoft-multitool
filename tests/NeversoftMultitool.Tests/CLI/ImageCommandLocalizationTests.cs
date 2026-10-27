using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Settings;
using NeversoftMultitool.Tests.Core.Formats.Texture;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Checks localized image reporting through actual conversion and preserved output policies.</summary>
[Collection(nameof(AudioBatchCommandTests))]
public sealed class ImageCommandLocalizationTests
{
    /// <summary>The command retains its construction catalog for missing, unsupported and empty inputs.</summary>
    [Fact]
    public void Command_CapturedPseudoCatalogSurvivesScopeForInputFailures()
    {
        using var fixture = new FixtureDirectory();
        var missing = Path.Combine(fixture.Path, "[missing]{0}");
        var unsupported = Path.Combine(fixture.Path, "[unsupported]{0}.bin");
        var empty = Path.Combine(fixture.Path, "empty");
        var output = Path.Combine(fixture.Path, "output");
        var unsupportedBytes = "NOPE"u8.ToArray();
        File.WriteAllBytes(unsupported, unsupportedBytes);
        Directory.CreateDirectory(empty);
        var previous = CliHelp.Catalog;
        Command command;
        using (CliHelp.Use(ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"), pseudoLocalize: true)))
        {
            command = ImageCommand.Create();
        }

        Assert.Same(previous, CliHelp.Catalog);
        using (CliHelp.Use(ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"))))
        {
            foreach (var (input, expected) in new[]
                     {
                         (missing, "Input file or directory was not found."),
                         (unsupported, "Input is not a readable image or supported archive."),
                         (empty, "Exported 0 image(s); 0 failed.")
                     })
            {
                var exitCode = -1;
                var text = CliConsoleCapture.Run(() => exitCode = command.Parse([input, "-o", output])
                    .Invoke(new InvocationConfiguration { EnableDefaultExceptionHandler = false }));
                Assert.Equal(1, exitCode);
                Assert.Contains(expected, text, StringComparison.Ordinal);
                Assert.Contains("~~~", text, StringComparison.Ordinal);
                Assert.DoesNotContain("CLI.Image.", text, StringComparison.Ordinal);
            }
        }

        Assert.Same(previous, CliHelp.Catalog);
        Assert.Equal(unsupportedBytes, File.ReadAllBytes(unsupported));
        Assert.False(Directory.Exists(missing));
        Assert.False(Directory.Exists(output));
        Assert.Empty(Directory.EnumerateFileSystemEntries(empty));
    }

    /// <summary>Localized mixed-batch reports preserve raw decoder diagnostics, original names, pixels and exit codes.</summary>
    /// <param name="cultureName">The numeric culture independent of the English presentation catalog.</param>
    /// <param name="pseudoLocalize">Whether authored captions receive pseudo-localization.</param>
    [Theory]
    [InlineData("en-US", false)]
    [InlineData("fr-FR", false)]
    [InlineData("en-US", true)]
    [InlineData("fr-FR", true)]
    public void Execute_MixedBatchPreservesOutputsAndRawDiagnostics(string cultureName, bool pseudoLocalize)
    {
        using var fixture = new FixtureDirectory();
        var input = Path.Combine(fixture.Path, "input");
        var output = Path.Combine(fixture.Path, "output");
        Directory.CreateDirectory(input);
        var originals = new Dictionary<string, byte[]>
        {
            ["[bad]{0}.png"] = "NOPE"u8.ToArray(),
            ["[good]{0}.bmp"] = StandardImageFileTests.CreateIndexedBmp()
        };
        foreach (var (name, bytes) in originals)
        {
            File.WriteAllBytes(Path.Combine(input, name), bytes);
        }

        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            var numericCulture = CultureInfo.GetCultureInfo(cultureName);
            CultureInfo.CurrentCulture = numericCulture;
            using var scope = CliHelp.Use(ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"), pseudoLocalize));
            var exitCode = -1;
            var text = CliConsoleCapture.Run(() => exitCode = ImageCommand.Execute(input, output, true,
                TestContext.Current.CancellationToken));
            Assert.Equal(1, exitCode);
            Assert.Same(numericCulture, CultureInfo.CurrentCulture);
            var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            Assert.Equal(3, lines.Length);
            var diagnostic = StandardImageFile.Parse(originals["[bad]{0}.png"]).ErrorMessage;
            Assert.False(string.IsNullOrWhiteSpace(diagnostic));
            Assert.Contains("Invalid image: [bad]{0}.png: " + diagnostic, lines[0], StringComparison.Ordinal);
            Assert.Contains("OK [good]{0}.bmp (2x2)", lines[1], StringComparison.Ordinal);
            Assert.Contains("Exported 1 image(s); 1 failed.", lines[2], StringComparison.Ordinal);
            foreach (var line in lines)
            {
                Assert.Equal(pseudoLocalize, line.Contains("~~~", StringComparison.Ordinal));
            }
            Assert.DoesNotContain("CLI.Image.", text, StringComparison.Ordinal);

            var produced = Assert.Single(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
            Assert.Equal("[good]{0}.bmp.png", Path.GetFileName(produced));
            var decoded = StandardImageFile.Parse(File.ReadAllBytes(produced));
            Assert.True(decoded.Success);
            Assert.Equal(StandardImageFile.Parse(originals["[good]{0}.bmp"]).Textures[0].Pixels,
                decoded.Textures[0].Pixels);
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

    /// <summary>An output collision retains the first completed image and both source files.</summary>
    [Fact]
    public void Execute_LocalizedCollisionPreservesFirstOutputAndSources()
    {
        using var fixture = new FixtureDirectory();
        var input = Path.Combine(fixture.Path, "input");
        var output = Path.Combine(fixture.Path, "output");
        Directory.CreateDirectory(input);
        var bitmapName = "[same]{0}.bmp";
        var pngName = bitmapName + ".png";
        var bitmap = StandardImageFileTests.CreateIndexedBmp();
        var png = StandardImageFileTests.CreateIndexedPng();
        File.WriteAllBytes(Path.Combine(input, bitmapName), bitmap);
        File.WriteAllBytes(Path.Combine(input, pngName), png);
        using var scope = CliHelp.Use(ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"), pseudoLocalize: true));
        var exitCode = -1;
        var text = CliConsoleCapture.Run(() => exitCode = ImageCommand.Execute(input, output, true,
            TestContext.Current.CancellationToken));
        Assert.Equal(1, exitCode);
        Assert.Contains("Image export failed:", text, StringComparison.Ordinal);
        Assert.Contains("Images map to the same output: " + pngName, text, StringComparison.Ordinal);
        Assert.Contains("~~~", text, StringComparison.Ordinal);
        Assert.DoesNotContain("CLI.Image.", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Exported ", text, StringComparison.Ordinal);
        var produced = Assert.Single(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
        Assert.Equal(pngName, Path.GetFileName(produced));
        var decoded = StandardImageFile.Parse(File.ReadAllBytes(produced));
        Assert.True(decoded.Success);
        Assert.Equal(StandardImageFile.Parse(bitmap).Textures[0].Pixels, decoded.Textures[0].Pixels);
        Assert.Equal(bitmap, File.ReadAllBytes(Path.Combine(input, bitmapName)));
        Assert.Equal(png, File.ReadAllBytes(Path.Combine(input, pngName)));
    }

    /// <summary>Localized failure reporting still rejects an output that would replace its original PNG.</summary>
    [Fact]
    public void Execute_LocalizedSourceOverwriteFailurePreservesOriginal()
    {
        using var fixture = new FixtureDirectory();
        var source = Path.Combine(fixture.Path, "[image]{0}.png");
        var png = StandardImageFileTests.CreateIndexedPng();
        File.WriteAllBytes(source, png);
        using var scope = CliHelp.Use(ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"), pseudoLocalize: true));
        var exitCode = -1;
        var text = CliConsoleCapture.Run(() => exitCode = ImageCommand.Execute(source, fixture.Path, true,
            TestContext.Current.CancellationToken));
        Assert.Equal(1, exitCode);
        Assert.Contains("Image export failed:", text, StringComparison.Ordinal);
        Assert.Contains("~~~", text, StringComparison.Ordinal);
        Assert.DoesNotContain("CLI.Image.", text, StringComparison.Ordinal);
        Assert.Equal(png, File.ReadAllBytes(source));
        Assert.Equal(source, Assert.Single(Directory.GetFiles(fixture.Path, "*", SearchOption.AllDirectories)));
    }

    /// <summary>Cancellation propagates before discovery and creates neither a failure message nor output.</summary>
    [Fact]
    public void Execute_CancellationRemainsAnExceptionWithoutOutput()
    {
        using var fixture = new FixtureDirectory();
        var output = Path.Combine(fixture.Path, "output");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        using var scope = CliHelp.Use(ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"), pseudoLocalize: true));
        var text = CliConsoleCapture.Run(() => Assert.Throws<OperationCanceledException>(() =>
            ImageCommand.Execute(fixture.Path, output, true, cancellation.Token)));
        Assert.Equal(string.Empty, text);
        Assert.False(Directory.Exists(output));
    }

    /// <summary>Owns only a small generated fixture tree under the repository's TestOutput folder.</summary>
    private sealed class FixtureDirectory : IDisposable
    {
        /// <summary>Creates an isolated fixture without using system temporary storage.</summary>
        /// <exception cref="DirectoryNotFoundException">The test checkout cannot be located.</exception>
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
            Path = System.IO.Path.Combine(repository.FullName, "TestOutput", "image-localization-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        /// <summary>Gets the uniquely owned test directory.</summary>
        internal string Path { get; }

        /// <summary>Deletes only this test's owned fixture tree after synchronous work has completed.</summary>
        public void Dispose() => Directory.Delete(Path, true);
    }
}
