using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Tests.Core.Formats.Archives;
using Spectre.Console;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Checks retained compressed-PRE command output, aliases and original cancellation/failure boundaries.</summary>
[Collection(nameof(AudioBatchCommandTests))]
public sealed class RetainedCompressedPreCommandTests : IDisposable
{
    private static readonly byte[] First = [0x10, 0x20, 0x30];
    private static readonly byte[] Second = [0x40, 0x50, 0x60, 0x70];
    private static readonly byte[] PriorSecond = [0x98, 0x99];
    private static readonly byte[] IncompleteSecond = [0xFF, 0x41];
    private static readonly (string Extension, string Stem)[] Aliases =
    [
        (".pre", "[fixture]"), (".prd", "[fixture].prd"), (".prf", "[fixture].prf"),
        (".prg", "[fixture].prg"), (".prx", "[fixture]")
    ];
    private readonly string _outputRoot;
    private readonly string _directory;

    /// <summary>Creates a bounded synthetic source/output directory under the checkout's TestOutput root.</summary>
    public RetainedCompressedPreCommandTests()
    {
        DirectoryInfo? repository = new(AppContext.BaseDirectory);
        while (repository != null && !File.Exists(Path.Combine(repository.FullName, "NeversoftMultitool.slnx")))
        {
            repository = repository.Parent;
        }
        if (repository == null)
        {
            throw new DirectoryNotFoundException("Cannot locate the NeversoftMultitool test checkout.");
        }
        _outputRoot = Path.Combine(repository.FullName, "TestOutput");
        _directory = Path.Combine(_outputRoot, "retained-compressed-pre-command-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    /// <summary>All existing aliases preserve the PRE-v3 banner, full names, payloads and localized output stems.</summary>
    [Fact]
    public async Task AliasesPreserveVerboseOutputAndOriginalNaming()
    {
        foreach (var alias in Aliases)
        {
            var fixture = await CreateFixtureAsync(alias.Extension);
            var output = Path.Combine(_directory, "output-" + alias.Extension[1..]);
            using var captured = new StringWriter(CultureInfo.InvariantCulture);

            Assert.Equal(0, await InvokeAsync(fixture.Input, output, captured, TestContext.Current.CancellationToken));

            var lines = captured.ToString().Split(['\r', '\n'],
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            Assert.Equal(5, lines.Length);
            Assert.Equal("PRE v3 archive detected (LZSS compressed)", lines[0]);
            Assert.Equal("Found 2 files", lines[1]);
            Assert.Equal("[1/2] assets/[first].bin", lines[2]);
            Assert.Equal("[2/2] assets/second.bin", lines[3]);
            Assert.StartsWith("Extracted 2 files in ", lines[4], StringComparison.Ordinal);
            Assert.EndsWith("s", lines[4], StringComparison.Ordinal);
            await AssertOutputsAsync(output, alias.Stem, 2);
            await AssertOriginalReleasedAsync(fixture);
        }
    }

    /// <summary>Cancellation from the banner still permits listing/count before the existing extraction boundary.</summary>
    [Fact]
    public async Task BannerCancellationStillReportsCountThenPropagates()
    {
        var fixture = await CreateFixtureAsync();
        var output = Path.Combine(_directory, "output");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var captured = new RetainedWadCommandWriter("PRE v3 archive detected (LZSS compressed)", cancellation.Cancel);

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            InvokeAsync(fixture.Input, output, captured, cancellation.Token));

        Assert.True(captured.Triggered);
        Assert.True(cancellation.IsCancellationRequested);
        Assert.True(failure.CancellationToken.IsCancellationRequested);
        Assert.Contains("Found 2 files", captured.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("[1/2]", captured.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Extracted ", captured.ToString(), StringComparison.Ordinal);
        Assert.True(Directory.Exists(output));
        Assert.Empty(Directory.EnumerateFileSystemEntries(output));
        await AssertOriginalReleasedAsync(fixture);
    }

    /// <summary>Completed-entry cancellation retains confirmed bytes and preserves success after the final callback.</summary>
    /// <param name="cancelAfterEntry">The one-based completed member whose verbose line cancels the command.</param>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task EntryCancellationPreservesOriginalBoundary(int cancelAfterEntry)
    {
        var fixture = await CreateFixtureAsync();
        var output = Path.Combine(_directory, "output");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var status = cancelAfterEntry == 1 ? "[1/2] assets/[first].bin" : "[2/2] assets/second.bin";
        using var captured = new RetainedWadCommandWriter(status, cancellation.Cancel);
        if (cancelAfterEntry == 2)
        {
            Assert.Equal(0, await InvokeAsync(fixture.Input, output, captured, cancellation.Token));
            Assert.Contains("Extracted 2 files in ", captured.ToString(), StringComparison.Ordinal);
        }
        else
        {
            var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                InvokeAsync(fixture.Input, output, captured, cancellation.Token));
            Assert.True(failure.CancellationToken.IsCancellationRequested);
            Assert.DoesNotContain("[2/2]", captured.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("Extracted ", captured.ToString(), StringComparison.Ordinal);
        }
        Assert.True(captured.Triggered);
        Assert.True(cancellation.IsCancellationRequested);
        Assert.Contains("Found 2 files", captured.ToString(), StringComparison.Ordinal);
        await AssertOutputsAsync(output, "[fixture]", cancelAfterEntry);
        await AssertOriginalReleasedAsync(fixture);
    }

    /// <summary>A malformed second LZSS member preserves the first raw output and an existing second destination.</summary>
    [Fact]
    public async Task CompressedMemberFailurePreservesPriorOutputAndFirstCompletion()
    {
        var fixture = await CreateFixtureAsync(malformedSecond: true);
        var output = Path.Combine(_directory, "output");
        var folder = Path.Combine(output, "[fixture]", "assets");
        Directory.CreateDirectory(folder);
        var secondPath = Path.Combine(folder, "second.bin");
        await File.WriteAllBytesAsync(secondPath, PriorSecond, TestContext.Current.CancellationToken);
        using var captured = new StringWriter(CultureInfo.InvariantCulture);

        Assert.Equal(1, await InvokeAsync(fixture.Input, output, captured, TestContext.Current.CancellationToken));

        var text = captured.ToString();
        Assert.Contains("PRE v3 archive detected (LZSS compressed)", text, StringComparison.Ordinal);
        Assert.Contains("Found 2 files", text, StringComparison.Ordinal);
        Assert.Contains("[1/2] assets/[first].bin", text, StringComparison.Ordinal);
        Assert.Single(text.Split('\n'), line => line.TrimStart().StartsWith("[1/2]", StringComparison.Ordinal));
        Assert.Contains("Error: LZSS stream ended after 1 of 4 decompressed bytes.", text, StringComparison.Ordinal);
        Assert.DoesNotContain("[2/2]", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Extracted ", text, StringComparison.Ordinal);
        Assert.Equal(First, await File.ReadAllBytesAsync(Path.Combine(folder, "[first].bin"),
            TestContext.Current.CancellationToken));
        Assert.Equal(PriorSecond, await File.ReadAllBytesAsync(secondPath, TestContext.Current.CancellationToken));
        Assert.Equal(2, Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length);
        await AssertOriginalReleasedAsync(fixture);
    }

    /// <summary>Authors a small raw member followed by a compressed member using the independent archive fixture.</summary>
    /// <param name="extension">An existing compressed-PRE command alias.</param>
    /// <param name="malformedSecond">Whether the second member ends before its declared decoded size.</param>
    /// <returns>The source path and unchanged original archive bytes.</returns>
    private async Task<(string Input, byte[] Bytes)> CreateFixtureAsync(string extension = ".pre",
        bool malformedSecond = false)
    {
        var input = Path.Combine(_directory, "[fixture]" + extension);
        var bytes = malformedSecond
            ? CompressedPreRetainedFixture.Build(3,
                ("assets/[first].bin", First, First.Length, false, 1u),
                ("assets/second.bin", IncompleteSecond, Second.Length, true, 2u))
            : CompressedPreRetainedFixture.Simple(3,
                ("assets/[first].bin", First, false), ("assets/second.bin", Second, true));
        await File.WriteAllBytesAsync(input, bytes, TestContext.Current.CancellationToken);
        return (input, bytes);
    }

    /// <summary>Checks exact completed payloads and excludes later or leftover staging files.</summary>
    /// <param name="output">The independently selected destination.</param>
    /// <param name="stem">The expected original naming-policy directory.</param>
    /// <param name="completed">The number of published members expected at the reporting boundary.</param>
    private static async Task AssertOutputsAsync(string output, string stem, int completed)
    {
        var folder = Path.Combine(output, stem, "assets");
        Assert.Equal(First, await File.ReadAllBytesAsync(Path.Combine(folder, "[first].bin"),
            TestContext.Current.CancellationToken));
        var second = Path.Combine(folder, "second.bin");
        Assert.Equal(completed == 2, File.Exists(second));
        if (completed == 2)
        {
            Assert.Equal(Second, await File.ReadAllBytesAsync(second, TestContext.Current.CancellationToken));
        }
        Assert.Equal(completed, Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length);
    }

    /// <summary>Verifies original archive bytes and exclusive availability after every command outcome.</summary>
    /// <param name="fixture">The exact synthetic input authored by the current test.</param>
    private static async Task AssertOriginalReleasedAsync((string Input, byte[] Bytes) fixture)
    {
        Assert.Equal(fixture.Bytes, await File.ReadAllBytesAsync(fixture.Input, TestContext.Current.CancellationToken));
        using var exclusive = File.Open(fixture.Input, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Equal(fixture.Bytes.Length, exclusive.Length);
    }

    /// <summary>Invokes the real parsed command and always restores the isolated global Spectre console.</summary>
    /// <param name="input">The original archive path.</param>
    /// <param name="output">The explicit output destination.</param>
    /// <param name="writer">The captured output or synchronous cancellation observer.</param>
    /// <param name="cancellationToken">The actual command token.</param>
    /// <returns>The command exit code, with its default exception handler disabled.</returns>
    private static async Task<int> InvokeAsync(string input, string output, TextWriter writer,
        CancellationToken cancellationToken)
    {
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(writer), Ansi = AnsiSupport.No, Interactive = InteractionSupport.No
        });
        console.Profile.Width = 4096;
        var previousConsole = AnsiConsole.Console;
        try
        {
            AnsiConsole.Console = console;
            return await ArchiveCommand.Create().Parse([input, "-o", output, "-v"]).InvokeAsync(
                new InvocationConfiguration { EnableDefaultExceptionHandler = false }, cancellationToken);
        }
        finally
        {
            AnsiConsole.Console = previousConsole;
        }
    }

    /// <summary>Removes only the current bounded test directory and its synthetic inputs/outputs.</summary>
    public void Dispose() => TestDirectoryCleanup.Delete(_directory, _outputRoot, "retained-compressed-pre-command-");
}
