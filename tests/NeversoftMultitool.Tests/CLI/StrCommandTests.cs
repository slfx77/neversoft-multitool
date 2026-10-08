using System.Globalization;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Video;
using Spectre.Console;

namespace NeversoftMultitool.Tests.CLI;

[Collection(nameof(AudioBatchCommandTests))]
public sealed class StrCommandTests
{
    /// <summary>Quiet batches retain earlier outputs, continue after returned failures and always report black substitutions.</summary>
    [Fact]
    public void Execute_MixedQuietBatchPreservesOrderOutputsCountersAndBlackFrameWarning()
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "input");
        var output = Path.Combine(temp.Path, "output");
        Directory.CreateDirectory(input);
        foreach (var name in new[] { "[first].str", "[middle].STR", "[last].Str" })
        {
            File.WriteAllBytes(Path.Combine(input, name), new byte[16]);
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
            result = StrCommand.Execute(input, output, false, (file, destination, token) =>
            {
                Assert.Equal(TestContext.Current.CancellationToken, token);
                Assert.Equal(output, destination);
                calls.Add(file);
                if (calls.Count == 2)
                {
                    return new SfdConvertResult { ErrorMessage = "[returned failure]" };
                }

                // The existing override writes a sentinel, not an encoded video fixture.
                File.WriteAllBytes(Path.Combine(destination, Path.GetFileName(file) + ".written"), [0x42]);
                return new SfdConvertResult { Success = true, BlackFramesSubstituted = calls.Count == 3 ? 2 : 0 };
            }, TestContext.Current.CancellationToken);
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
        Assert.Equal(3, lines.Length);
        Assert.Equal("Found 3 STR file(s)", lines[0]);
        Assert.Equal("2 frames failed to decode and were written black", lines[1]);
        Assert.StartsWith("Converted 2/3 files, 1 failed in ", lines[2]);
    }

    /// <summary>Thrown cancellation keeps the converter's exact exception and never starts a later input.</summary>
    /// <param name="foreignToken">Whether the converter exception belongs to a token other than the command token.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Execute_ThrownCancellationPropagatesOriginalInstance(bool foreignToken)
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "input");
        var output = Path.Combine(temp.Path, "output");
        Directory.CreateDirectory(input);
        File.WriteAllBytes(Path.Combine(input, "first.str"), new byte[16]);
        File.WriteAllBytes(Path.Combine(input, "second.str"), new byte[16]);
        using var commandCancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var foreignCancellation = new CancellationTokenSource();
        var expected = new OperationCanceledException("Converter cancellation.",
            foreignToken ? foreignCancellation.Token : commandCancellation.Token);
        var calls = 0;

        var actual = Assert.ThrowsAny<OperationCanceledException>(() => StrCommand.Execute(
            input, output, false, (_, _, token) =>
            {
                Assert.Equal(commandCancellation.Token, token);
                calls++;
                (foreignToken ? foreignCancellation : commandCancellation).Cancel();
                throw expected;
            }, commandCancellation.Token));

        Assert.Same(expected, actual);
        Assert.Equal(1, calls);
        Assert.Empty(Directory.EnumerateFileSystemEntries(output));
    }

    [Fact]
    public void SelectCandidatePaths_KeepsEveryStrExtensionCaseAndRemovesOnlyExactDuplicates()
    {
        var lowerCasePath = Path.Combine("input", "clip.str");
        var upperCasePath = Path.Combine("input", "CLIP.STR");
        var mixedCasePath = Path.Combine("input", "mixed.Str");
        var unrelatedPath = Path.Combine("input", "not-video.txt");

        var result = StrCommand.SelectCandidatePaths(
            [lowerCasePath, lowerCasePath, upperCasePath, mixedCasePath, unrelatedPath]);

        Assert.Equal([lowerCasePath, upperCasePath, mixedCasePath], result);
    }

    [Fact]
    public void FindDuplicateOutputStems_UsesExactStemIdentity()
    {
        var lowerCasePath = Path.Combine("input", "clip.str");
        var sameStemPath = Path.Combine("input", "clip.STR");
        var upperCasePath = Path.Combine("input", "CLIP.STR");

        Assert.Equal(
            ["clip"],
            StrCommand.FindDuplicateOutputStems([lowerCasePath, sameStemPath]));
        Assert.Empty(StrCommand.FindDuplicateOutputStems([lowerCasePath, upperCasePath]));
    }

    [Fact]
    public void Execute_MissingAndEmptyInputsPreserveExitContractsWithoutConverter()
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
        File.WriteAllBytes(Path.Combine(rejected, "[short].str"), new byte[15]);
        var afsHeader = new byte[16];
        "AFS\0"u8.CopyTo(afsHeader);
        File.WriteAllBytes(Path.Combine(rejected, "[archive].STR"), afsHeader);
        var calls = 0;
        Func<string, string, CancellationToken, SfdConvertResult> convert = (_, _, _) =>
        {
            calls++;
            throw new InvalidOperationException("Converter must not run");
        };

        Assert.Equal(1, Execute(missing, missingOutput, convert));
        Assert.Equal(0, Execute(empty, emptyOutput, convert));
        Assert.Equal(0, Execute(rejected, rejectedOutput, convert));
        Assert.Equal(0, calls);
        Assert.False(Directory.Exists(missingOutput));
        Assert.False(Directory.Exists(emptyOutput));
        Assert.False(Directory.Exists(rejectedOutput));
    }

    [Fact]
    public void Execute_BracketedConversionFailureReturnsFailureWithoutMarkupException()
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "input");
        var output = Path.Combine(temp.Path, "output");
        Directory.CreateDirectory(input);
        File.WriteAllBytes(Path.Combine(input, "[bad].str"), new byte[16]);
        var calls = 0;

        var result = Execute(input, output, (_, _, _) =>
        {
            calls++;
            return new SfdConvertResult { ErrorMessage = "[broken]" };
        });

        Assert.Equal(1, result);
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
        File.WriteAllBytes(Path.Combine(input, "[cancelled].str"), new byte[16]);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            TestContext.Current.CancellationToken);
        var calls = 0;

        Assert.Throws<OperationCanceledException>(() => StrCommand.Execute(
            input,
            output,
            true,
            (_, _, _) =>
            {
                calls++;
                cancellation.Cancel();
                return new SfdConvertResult { ErrorMessage = "Cancelled" };
            },
            cancellation.Token));

        Assert.Equal(1, calls);
        Assert.True(Directory.Exists(output));
        Assert.Empty(Directory.EnumerateFileSystemEntries(output));
    }

    private static int Execute(
        string input,
        string output,
        Func<string, string, CancellationToken, SfdConvertResult> converter)
    {
        return StrCommand.Execute(
            input,
            output,
            true,
            converter,
            TestContext.Current.CancellationToken);
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), $"nmt-str-command-{Guid.NewGuid():N}");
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
