using System.CommandLine;
using System.Globalization;
using System.Text.RegularExpressions;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Vid1;
using NeversoftMultitool.Core.Formats.Video;
using NeversoftMultitool.Core.Settings;
using NeversoftMultitool.Tests.Core.Formats.Video;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Checks localized video reporting through real command actions and deterministic converter seams.</summary>
[Collection(nameof(AudioBatchCommandTests))]
public sealed class VideoCommandLocalizationTests
{
    /// <summary>The constructed command retains its catalog after the construction scope ends.</summary>
    /// <param name="commandName">The public video command whose action is invoked.</param>
    [Theory]
    [InlineData("str")]
    [InlineData("vid")]
    [InlineData("sfd")]
    public void Command_CapturedPseudoCatalogSurvivesScopeForMissingAndEmptyInputs(string commandName)
    {
        using var temp = new TempDirectory();
        var missing = Path.Combine(temp.Path, "[missing]{0}");
        var empty = Path.Combine(temp.Path, "empty");
        var output = Path.Combine(temp.Path, "output");
        Directory.CreateDirectory(empty);
        var originalCatalog = CliHelp.Catalog;
        Command command;
        using (CliHelp.Use(ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"), pseudoLocalize: true)))
        {
            command = commandName switch
            {
                "str" => StrCommand.Create(),
                "vid" => VidCommand.Create(),
                "sfd" => SfdCommand.Create(),
                _ => throw new ArgumentOutOfRangeException(nameof(commandName))
            };
        }

        Assert.Same(originalCatalog, CliHelp.Catalog);
        using (CliHelp.Use(ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"))))
        {
            var exitCode = -1;
            var missingText = CliConsoleCapture.Run(() => exitCode = Invoke(command, missing, output));
            Assert.Equal(1, exitCode);
            Assert.Contains("~~~", missingText, StringComparison.Ordinal);
            Assert.Contains("Directory not found: " + missing, missingText, StringComparison.Ordinal);
            Assert.DoesNotContain("CLI.Video.", missingText, StringComparison.Ordinal);

            var emptyText = CliConsoleCapture.Run(() => exitCode = Invoke(command, empty, output));
            Assert.Equal(0, exitCode);
            Assert.Contains("~~~", emptyText, StringComparison.Ordinal);
            Assert.Contains("found in the specified directory.", emptyText, StringComparison.Ordinal);
            Assert.DoesNotContain("CLI.Video.", emptyText, StringComparison.Ordinal);
        }

        Assert.Same(originalCatalog, CliHelp.Catalog);
        Assert.False(Directory.Exists(missing));
        Assert.False(Directory.Exists(output));
        Assert.Empty(Directory.EnumerateFileSystemEntries(empty));
    }

    /// <summary>Localized summaries retain the existing numeric culture, raw diagnostics, and output ownership.</summary>
    /// <param name="commandName">The conversion command.</param>
    /// <param name="writeFrames">The existing VID frame-export mode.</param>
    /// <param name="cultureName">The numeric culture, independent of the English UI catalog.</param>
    [Theory]
    [InlineData("str", false, "en-US")]
    [InlineData("str", false, "fr-FR")]
    [InlineData("sfd", false, "en-US")]
    [InlineData("sfd", false, "fr-FR")]
    [InlineData("vid", false, "en-US")]
    [InlineData("vid", false, "fr-FR")]
    [InlineData("vid", true, "en-US")]
    [InlineData("vid", true, "fr-FR")]
    public void Execute_MixedBatchPreservesNumericCultureRawTextAndOutputs(
        string commandName, bool writeFrames, string cultureName)
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "input");
        var output = Path.Combine(temp.Path, "output");
        var originals = CreateInputs(input, commandName);
        var discovered = Directory.GetFiles(input);
        var calls = new List<string>();
        const string rawError = "decoder [failure] {0}: untouched";
        var originalCulture = CultureInfo.CurrentCulture;
        var originalUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            using var catalog = CliHelp.Use(ExploreStrings.Create(CultureInfo.CurrentUICulture));
            var exitCode = -1;
            var text = CliConsoleCapture.Run(() => exitCode = Execute(commandName, input, output, writeFrames,
                (file, destination, token) =>
                {
                    Assert.Equal(TestContext.Current.CancellationToken, token);
                    Assert.Equal(output, destination);
                    calls.Add(file);
                    if (calls.Count == 2)
                    {
                        return new SfdConvertResult { ErrorMessage = rawError };
                    }

                    File.WriteAllBytes(Path.Combine(destination, Path.GetFileName(file) + ".written"), [0x42]);
                    return new SfdConvertResult { Success = true };
                }));

            Assert.Equal(1, exitCode);
            Assert.Equal(discovered, calls);
            Assert.Contains(rawError, text, StringComparison.Ordinal);
            Assert.DoesNotContain("~~~", text, StringComparison.Ordinal);
            Assert.DoesNotContain("CLI.Video.", text, StringComparison.Ordinal);
            foreach (var file in discovered)
            {
                Assert.Contains(Path.GetFileName(file), text, StringComparison.Ordinal);
                Assert.Equal(originals[file], File.ReadAllBytes(file));
            }

            var summary = Lines(text)[^1];
            var action = writeFrames ? "Exported frames from" : "Converted";
            Assert.Matches("^" + action + @" 2/3 files, 1 failed in \d+" +
                Regex.Escape(CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator) + @"\d{2}s$", summary);
            Assert.Equal(2, Directory.GetFiles(output).Length);
            foreach (var index in new[] { 0, 2 })
            {
                Assert.Equal(new byte[] { 0x42 },
                    File.ReadAllBytes(Path.Combine(output, Path.GetFileName(discovered[index]) + ".written")));
            }
            Assert.False(File.Exists(Path.Combine(output, Path.GetFileName(discovered[1]) + ".written")));
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
        }
    }

    /// <summary>Normal pseudo-localized batches cover successful and failed summaries, fallback errors and STR substitutions.</summary>
    /// <param name="commandName">The command exercised without an external codec.</param>
    [Theory]
    [InlineData("str")]
    [InlineData("vid")]
    [InlineData("sfd")]
    public void Execute_PseudoBatchLocalizesAuthoredMessagesAndPreservesRawNames(string commandName)
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "input");
        var output = Path.Combine(temp.Path, "output");
        var originals = CreateInputs(input, commandName);
        using var catalog = CliHelp.Use(ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"), pseudoLocalize: true));
        var calls = 0;
        var exitCode = -1;
        var text = CliConsoleCapture.Run(() => exitCode = Execute(commandName, input, output, commandName == "vid",
            (_, _, _) =>
            {
                calls++;
                return new SfdConvertResult
                {
                    Success = calls != 3,
                    BlackFramesSubstituted = commandName == "str" && calls == 1 ? 2 : 0
                };
            }, withAudioProbe: true));

        Assert.Equal(1, exitCode);
        Assert.Equal(3, calls);
        var lines = Lines(text);
        Assert.Contains("~~~", lines[0], StringComparison.Ordinal);
        Assert.Contains("~~~", lines[^1], StringComparison.Ordinal);
        Assert.Contains("2/3 files, 1 failed in ", lines[^1], StringComparison.Ordinal);
        Assert.Contains("~~~", Assert.Single(lines, line => line.Contains("Conversion failed", StringComparison.Ordinal)),
            StringComparison.Ordinal);
        Assert.All(lines.Where(line => line.Contains("OK", StringComparison.Ordinal)),
            line => Assert.Contains("~~~", line, StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("OK", StringComparison.Ordinal));
        Assert.DoesNotContain("CLI.Video.", text, StringComparison.Ordinal);
        if (commandName == "str")
        {
            var warning = Assert.Single(lines, line => line.Contains("frames failed to decode", StringComparison.Ordinal));
            Assert.Contains("2 frames failed to decode and were written black", warning, StringComparison.Ordinal);
            Assert.Contains("~~~", warning, StringComparison.Ordinal);
        }
        if (commandName == "vid")
        {
            var probeLines = lines.Where(line => line.Contains("8000 Hz, 2 ch", StringComparison.Ordinal)).ToArray();
            Assert.Equal(3, probeLines.Length);
            Assert.All(probeLines, line => Assert.Contains("~~~", line, StringComparison.Ordinal));
        }
        foreach (var (file, bytes) in originals)
        {
            Assert.Contains(Path.GetFileName(file), text, StringComparison.Ordinal);
            Assert.Equal(bytes, File.ReadAllBytes(file));
        }

        var successfulText = CliConsoleCapture.Run(() => exitCode = Execute(commandName, input, output,
            commandName == "vid", (_, _, _) => new SfdConvertResult { Success = true }));
        Assert.Equal(0, exitCode);
        var successfulSummary = Lines(successfulText)[^1];
        Assert.Contains("~~~", successfulSummary, StringComparison.Ordinal);
        Assert.Contains("3/3 files in ", successfulSummary, StringComparison.Ordinal);
        Assert.DoesNotContain("failed", successfulSummary, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(output));
    }

    private static int Invoke(Command command, string input, string output) =>
        command.Parse([input, "-o", output]).Invoke(new InvocationConfiguration
        {
            EnableDefaultExceptionHandler = false
        });

    private static int Execute(string commandName, string input, string output, bool writeFrames,
        Func<string, string, CancellationToken, SfdConvertResult> convert, bool withAudioProbe = false)
    {
        return commandName switch
        {
            "str" => StrCommand.Execute(input, output, true, convert, TestContext.Current.CancellationToken),
            "sfd" => SfdCommand.Execute(input, output, true, convert, TestContext.Current.CancellationToken),
            "vid" => VidCommand.Execute(input, output, true, writeFrames,
                probeOverride: withAudioProbe ? _ => new Vid1VideoProbeResult
                {
                    Duration = TimeSpan.FromSeconds(2), Width = 16, Height = 16, FrameCount = 60,
                    FrameRate = 30, Variant = Vid1VideoVariant.ThawLongForm, FileSize = 128,
                    HasAudio = true, AudioSampleRate = 8000, AudioChannels = 2
                } : null,
                convertOverride: (file, destination, requestedFrames, token) =>
                {
                    Assert.Equal(writeFrames, requestedFrames);
                    return convert(file, destination, token);
                }, cancellationToken: TestContext.Current.CancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(commandName))
        };
    }

    private static Dictionary<string, byte[]> CreateInputs(string directory, string commandName)
    {
        Directory.CreateDirectory(directory);
        var result = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var stem in new[] { "[first]{x}", "[middle]{0}", "[last]{braces}" })
        {
            var path = Path.Combine(directory, stem + "." + commandName);
            var bytes = commandName == "vid" ? Vid1VideoTestBuilder.CreateVideoVid1() : new byte[16];
            File.WriteAllBytes(path, bytes);
            result.Add(path, bytes);
        }
        return result;
    }

    private static string[] Lines(string text) => text.Split(['\r', '\n'],
        StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private sealed class TempDirectory : IDisposable
    {
        internal TempDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"nmt-video-localization-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        internal string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, true);
            }
        }
    }
}
