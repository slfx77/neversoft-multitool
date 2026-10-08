using System.Globalization;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Video;
using NeversoftMultitool.Tests.Core.Formats.Video;
using Spectre.Console;

namespace NeversoftMultitool.Tests.CLI;

[Collection(nameof(AudioBatchCommandTests))]
public sealed class VidCommandTests
{
    /// <summary>Mixed outcomes retain completed outputs, discovery order, requested frame mode and exact batch counters.</summary>
    /// <param name="writeFrames">The command mode forwarded unchanged to every conversion.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Execute_MixedBatchPreservesOrderModeOutputsAndCounters(bool writeFrames)
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "input");
        var output = Path.Combine(temp.Path, "output");
        Directory.CreateDirectory(input);
        foreach (var name in new[] { "[first].vid", "[middle].VID", "[last].ViD" })
        {
            File.WriteAllBytes(Path.Combine(input, name), Vid1VideoTestBuilder.CreateVideoVid1());
        }

        var discovered = Directory.GetFiles(input);
        var calls = new List<string>();
        using var captured = new StringWriter(CultureInfo.InvariantCulture);
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(captured), Ansi = AnsiSupport.No, Interactive = InteractionSupport.No
        });
        console.Profile.Width = 4096;
        var previousConsole = AnsiConsole.Console;
        int result;
        try
        {
            AnsiConsole.Console = console;
            result = VidCommand.Execute(input, output, false, writeFrames,
                convertOverride: (file, destination, requestedFrames, token) =>
                {
                    Assert.Equal(TestContext.Current.CancellationToken, token);
                    Assert.Equal(writeFrames, requestedFrames);
                    Assert.Equal(output, destination);
                    calls.Add(file);
                    if (calls.Count == 2)
                    {
                        return new SfdConvertResult { ErrorMessage = "[returned failure]" };
                    }

                    // The existing override writes a sentinel, not an encoded video or frame fixture.
                    File.WriteAllBytes(Path.Combine(destination, Path.GetFileName(file) + ".written"), [0x42]);
                    return new SfdConvertResult { Success = true };
                }, cancellationToken: TestContext.Current.CancellationToken);
        }
        finally
        {
            AnsiConsole.Console = previousConsole;
        }

        Assert.Equal(1, result);
        Assert.Equal(discovered, calls);
        Assert.Equal(2, Directory.GetFiles(output).Length);
        foreach (var index in new[] { 0, 2 })
        {
            Assert.Equal(new byte[] { 0x42 },
                File.ReadAllBytes(Path.Combine(output, Path.GetFileName(discovered[index]) + ".written")));
        }

        Assert.False(File.Exists(Path.Combine(output, Path.GetFileName(discovered[1]) + ".written")));
        var lines = captured.ToString().Split(['\r', '\n'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal(2, lines.Length);
        Assert.Equal("Found 3 VID1 file(s)", lines[0]);
        Assert.StartsWith($"{(writeFrames ? "Exported frames from" : "Converted")} 2/3 files, 1 failed in ", lines[1]);
    }

    /// <summary>Thrown cancellation retains the handler's exact exception and prevents later conversions.</summary>
    /// <param name="foreignToken">Whether the exception carries a token other than the command token.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Execute_ThrownCancellationPropagatesOriginalInstance(bool foreignToken)
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "input");
        var output = Path.Combine(temp.Path, "output");
        Directory.CreateDirectory(input);
        File.WriteAllBytes(Path.Combine(input, "first.vid"), Vid1VideoTestBuilder.CreateVideoVid1());
        File.WriteAllBytes(Path.Combine(input, "second.vid"), Vid1VideoTestBuilder.CreateVideoVid1());
        using var commandCancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var foreignCancellation = new CancellationTokenSource();
        var expected = new OperationCanceledException("Converter cancellation.",
            foreignToken ? foreignCancellation.Token : commandCancellation.Token);
        var calls = 0;

        var actual = Assert.ThrowsAny<OperationCanceledException>(() => VidCommand.Execute(
            input, output, false, true,
            convertOverride: (_, _, requestedFrames, token) =>
            {
                Assert.True(requestedFrames);
                Assert.Equal(commandCancellation.Token, token);
                calls++;
                (foreignToken ? foreignCancellation : commandCancellation).Cancel();
                throw expected;
            }, cancellationToken: commandCancellation.Token));

        Assert.Same(expected, actual);
        Assert.Equal(1, calls);
        Assert.Empty(Directory.EnumerateFileSystemEntries(output));
    }

    [Fact]
    public void SelectCandidatePaths_FiltersExtensionAndRemovesOnlyExactDuplicates()
    {
        var lowerCasePath = Path.Combine("input", "clip.vid");
        var upperCasePath = Path.Combine("input", "CLIP.VID");
        var mixedCasePath = Path.Combine("input", "mixed.ViD");
        var unrelatedPath = Path.Combine("input", "clip.txt");

        var result = VidCommand.SelectCandidatePaths(
            [lowerCasePath, lowerCasePath, upperCasePath, mixedCasePath, unrelatedPath]);

        Assert.Equal([lowerCasePath, upperCasePath, mixedCasePath], result);
    }

    [Fact]
    public void FindDuplicateOutputStems_UsesExactStemIdentity()
    {
        var lowerCasePath = Path.Combine("input", "clip.vid");
        var sameStemPath = Path.Combine("input", "clip.VID");
        var upperCasePath = Path.Combine("input", "CLIP.VID");

        Assert.Equal(
            ["clip"],
            VidCommand.FindDuplicateOutputStems([lowerCasePath, sameStemPath]));
        Assert.Empty(VidCommand.FindDuplicateOutputStems([lowerCasePath, upperCasePath]));
    }

    [Fact]
    public void Execute_MissingAndNoWorkInputsPreserveExitContractsWithoutConverter()
    {
        using var temp = new TempDirectory();
        var missing = Path.Combine(temp.Path, "[missing]");
        var empty = Path.Combine(temp.Path, "empty");
        var rejected = Path.Combine(temp.Path, "rejected");
        var missingOutput = Path.Combine(temp.Path, "missing-output");
        var emptyOutput = Path.Combine(temp.Path, "empty-output");
        var rejectedOutput = Path.Combine(temp.Path, "rejected-output");
        Directory.CreateDirectory(empty);
        Directory.CreateDirectory(rejected);
        File.WriteAllBytes(Path.Combine(rejected, "[invalid].VID"), "NOPE"u8.ToArray());
        var calls = 0;
        Func<string, string, bool, CancellationToken, SfdConvertResult> convert = (_, _, _, _) =>
        {
            calls++;
            throw new InvalidOperationException("Converter must not run");
        };

        Assert.Equal(1, Execute(missing, missingOutput, false, convert));
        Assert.Equal(0, Execute(empty, emptyOutput, false, convert));
        Assert.Equal(0, Execute(rejected, rejectedOutput, false, convert));
        Assert.Equal(0, calls);
        Assert.False(Directory.Exists(missingOutput));
        Assert.False(Directory.Exists(emptyOutput));
        Assert.False(Directory.Exists(rejectedOutput));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Execute_BracketedConversionResultPreservesModeAndExitContract(
        bool writeFrames,
        bool success)
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "input");
        var output = Path.Combine(temp.Path, "output");
        Directory.CreateDirectory(input);
        File.WriteAllBytes(
            Path.Combine(input, "[sample].vid"),
            Vid1VideoTestBuilder.CreateVideoVid1());
        var calls = 0;

        var result = Execute(input, output, writeFrames, (_, _, requestedFrames, _) =>
        {
            calls++;
            Assert.Equal(writeFrames, requestedFrames);
            return new SfdConvertResult
            {
                Success = success,
                ErrorMessage = success ? null : "[broken]"
            };
        });

        Assert.Equal(success ? 0 : 1, result);
        Assert.Equal(1, calls);
        Assert.True(Directory.Exists(output));
        Assert.Empty(Directory.EnumerateFileSystemEntries(output));
    }

    [Fact]
    public void Execute_ConverterCancellationIsReassertedAfterFailedResult()
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "input");
        var output = Path.Combine(temp.Path, "output");
        Directory.CreateDirectory(input);
        File.WriteAllBytes(
            Path.Combine(input, "[cancelled].vid"),
            Vid1VideoTestBuilder.CreateVideoVid1());
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            TestContext.Current.CancellationToken);
        var calls = 0;

        Assert.Throws<OperationCanceledException>(() => VidCommand.Execute(
            input,
            output,
            true,
            true,
            convertOverride: (_, _, _, _) =>
            {
                calls++;
                cancellation.Cancel();
                return new SfdConvertResult { ErrorMessage = "Cancelled" };
            },
            cancellationToken: cancellation.Token));

        Assert.Equal(1, calls);
        Assert.True(Directory.Exists(output));
        Assert.Empty(Directory.EnumerateFileSystemEntries(output));
    }

    [Fact]
    public void Execute_ProbeCancellationIsReassertedBeforeOutputOrConversion()
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "input");
        var output = Path.Combine(temp.Path, "output");
        Directory.CreateDirectory(input);
        File.WriteAllBytes(Path.Combine(input, "[cancelled].vid"), []);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            TestContext.Current.CancellationToken);
        var probeCalls = 0;
        var convertCalls = 0;

        Assert.Throws<OperationCanceledException>(() => VidCommand.Execute(
            input,
            output,
            true,
            false,
            _ =>
            {
                probeCalls++;
                cancellation.Cancel();
                return null;
            },
            (_, _, _, _) =>
            {
                convertCalls++;
                throw new InvalidOperationException("Converter must not run");
            },
            cancellation.Token));

        Assert.Equal(1, probeCalls);
        Assert.Equal(0, convertCalls);
        Assert.False(Directory.Exists(output));
    }

    private static int Execute(
        string input,
        string output,
        bool writeFrames,
        Func<string, string, bool, CancellationToken, SfdConvertResult> converter)
    {
        return VidCommand.Execute(
            input,
            output,
            true,
            writeFrames,
            convertOverride: converter,
            cancellationToken: TestContext.Current.CancellationToken);
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), $"nmt-vid-command-{Guid.NewGuid():N}");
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
