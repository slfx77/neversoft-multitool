using System.CommandLine;
using System.Globalization;
using System.Text.RegularExpressions;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Settings;
using NeversoftMultitool.Tests.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Checks localized audio presentation against real managed conversion and original output policy.</summary>
[Collection(nameof(AudioBatchCommandTests))]
public sealed class AudioCommandLocalizationTests
{
    /// <summary>A constructed command retains its catalog after construction, including bracketed input paths.</summary>
    [Fact]
    public void Command_CapturedPseudoCatalogSurvivesScopeForMissingAndEmptyInputs()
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
            command = AudioCommand.Create();
        }

        Assert.Same(previous, CliHelp.Catalog);
        using (CliHelp.Use(ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"))))
        {
            var exitCode = -1;
            var missingText = CliConsoleCapture.Run(() => exitCode = Invoke(command, missing, output));
            Assert.Equal(1, exitCode);
            Assert.Contains("~~~", missingText, StringComparison.Ordinal);
            Assert.Contains("Directory not found: " + missing, missingText, StringComparison.Ordinal);
            Assert.DoesNotContain("CLI.Audio.", missingText, StringComparison.Ordinal);

            var emptyText = CliConsoleCapture.Run(() => exitCode = Invoke(command, empty, output));
            Assert.Equal(0, exitCode);
            Assert.Contains("~~~", emptyText, StringComparison.Ordinal);
            Assert.Contains("No supported audio files found in the specified directory.", emptyText,
                StringComparison.Ordinal);
            Assert.DoesNotContain("CLI.Audio.", emptyText, StringComparison.Ordinal);
        }

        Assert.Same(previous, CliHelp.Catalog);
        Assert.False(Directory.Exists(missing));
        Assert.False(Directory.Exists(output));
        Assert.Empty(Directory.EnumerateFileSystemEntries(empty));
    }

    /// <summary>Localized reporting preserves actual mixed-batch results, raw diagnostics, source bytes and numeric culture.</summary>
    /// <param name="cultureName">The numeric culture, independent of the English presentation catalog.</param>
    /// <param name="pseudoLocalize">Whether the catalog expands authored captions.</param>
    [Theory]
    [InlineData("en-US", false)]
    [InlineData("fr-FR", false)]
    [InlineData("en-US", true)]
    [InlineData("fr-FR", true)]
    public void Execute_MixedBatchRetainsOutputsAndRawDiagnostics(string cultureName, bool pseudoLocalize)
    {
        using var fixture = new FixtureDirectory();
        var input = Path.Combine(fixture.Path, "input");
        var output = Path.Combine(fixture.Path, "output");
        Directory.CreateDirectory(input);
        var originals = new Dictionary<string, byte[]>
        {
            ["[bank]{0}.vab"] = SfxTestBuilder.CreateVab([16, 16]),
            ["[skip]{0}.at3"] = [0x10, 0x20, 0x30, 0x40],
            ["[bad]{0}.vag"] = new byte[4],
            ["[tone]{0}.ott"] = [0x02, 0x4a, 0x3a, 0x40, 0x04, 0x00, 0x02, 0x6a, 0x80, 0x00],
            ["[late]{0}"] = new byte[16]
        };
        foreach (var (name, bytes) in originals)
        {
            File.WriteAllBytes(Path.Combine(input, name), bytes);
        }

        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
            using var scope = CliHelp.Use(ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"), pseudoLocalize));
            var exitCode = -1;
            var text = CliConsoleCapture.Run(() => exitCode = AudioCommand.Execute(input, output, true, 0,
                cancellationToken: TestContext.Current.CancellationToken));
            Assert.Equal(1, exitCode);
            var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            Assert.Contains("Found 5 audio file(s) (1 detected as headerless audio)", lines[0], StringComparison.Ordinal);
            Assert.Contains("Converted 3/5 files (4 WAV files, 1 failed) in ", lines[^1], StringComparison.Ordinal);
            Assert.Contains("1 not this format", lines[^1], StringComparison.Ordinal);
            Assert.Matches(@"in \d+" + Regex.Escape(CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator) +
                @"\d{2}s", lines[^1]);
            Assert.Equal(pseudoLocalize, lines[0].Contains("~~~", StringComparison.Ordinal));
            Assert.Equal(pseudoLocalize, lines[^1].Contains("~~~", StringComparison.Ordinal));
            Assert.Equal(pseudoLocalize, Assert.Single(lines, line => line.Contains("2 samples", StringComparison.Ordinal))
                .Contains("~~~", StringComparison.Ordinal));
            var successes = lines.Where(line => line.Contains(": ", StringComparison.Ordinal) &&
                                               line.Contains("OK", StringComparison.Ordinal)).ToArray();
            Assert.Equal(2, successes.Length);
            Assert.All(successes,
                line => Assert.Equal(pseudoLocalize, line.Contains("~~~", StringComparison.Ordinal)));
            Assert.Contains("[skip]{0}.at3: Not a RIFF/WAVE ATRAC3 container", lines);
            Assert.Contains("[bad]{0}.vag: File too small to contain audio data", lines);
            Assert.Contains("[tone]{0}.ott: " + NokiaOtaAudio.SynthesisNotice, lines);
            Assert.DoesNotContain("CLI.Audio.", text, StringComparison.Ordinal);

            string[] expectedOutputs = ["[bank]{0}/001.wav", "[bank]{0}/002.wav", "[late]{0}.wav", "[tone]{0}.wav"];
            var written = Directory.GetFiles(output, "*", SearchOption.AllDirectories);
            Assert.Equal(expectedOutputs.Order(StringComparer.Ordinal), written.Select(path =>
                Path.GetRelativePath(output, path).Replace('\\', '/')).Order(StringComparer.Ordinal));
            foreach (var path in written)
            {
                var wave = File.ReadAllBytes(path);
                Assert.True(wave.Length > 44);
                Assert.Equal("RIFF"u8.ToArray(), wave[..4]);
                Assert.Equal("WAVE"u8.ToArray(), wave[8..12]);
            }

            foreach (var (name, bytes) in originals)
            {
                Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(input, name)));
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    /// <summary>Invokes the real command action without replacing its exception or exit-code policy.</summary>
    /// <param name="command">The command with its captured catalog.</param>
    /// <param name="input">The original source directory.</param>
    /// <param name="output">The isolated test output directory.</param>
    /// <returns>The command's original exit code.</returns>
    private static int Invoke(Command command, string input, string output) =>
        command.Parse([input, "-o", output]).Invoke(new InvocationConfiguration { EnableDefaultExceptionHandler = false });

    /// <summary>Owns only this test's small generated fixture directory under the repository's TestOutput folder.</summary>
    private sealed class FixtureDirectory : IDisposable
    {
        /// <summary>Creates an isolated fixture beside the source checkout without using system temporary storage.</summary>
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

            Path = System.IO.Path.Combine(repository.FullName, "TestOutput", "audio-localization-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        /// <summary>Gets the uniquely owned test directory.</summary>
        internal string Path { get; }

        /// <summary>Deletes only this test's owned fixture tree after all synchronous conversion has completed.</summary>
        public void Dispose() => Directory.Delete(Path, true);
    }
}
