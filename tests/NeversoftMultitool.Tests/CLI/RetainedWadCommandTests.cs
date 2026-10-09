using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Tests.Core.Formats.Archives;
using Spectre.Console;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Checks WAD CLI output, original cancellation boundaries and retained companion retirement.</summary>
[Collection(nameof(AudioBatchCommandTests))]
public sealed class RetainedWadCommandTests : IDisposable
{
    private static readonly byte[] First = [0x10, 0x20, 0x30];
    private static readonly byte[] Second = [0x40, 0x50, 0x60, 0x70];
    private readonly string _outputRoot;
    private readonly string _directory;

    /// <summary>Creates a bounded synthetic source/output directory under this checkout's TestOutput root.</summary>
    public RetainedWadCommandTests()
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
        _directory = Path.Combine(_outputRoot, "retained-wad-command-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    /// <summary>The real verbose command preserves banner/count, normalized FullName order, exact bytes and ownership.</summary>
    [Fact]
    public async Task SuccessfulCommandPreservesOutputAndVerboseOrder()
    {
        var fixture = await CreateFixtureAsync();
        var output = Path.Combine(_directory, "output");
        using var captured = new StringWriter(CultureInfo.InvariantCulture);

        Assert.Equal(0, await InvokeAsync(fixture.Input, output, captured, TestContext.Current.CancellationToken));

        var lines = captured.ToString().Split(['\r', '\n'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal(5, lines.Length);
        Assert.Equal("WAD archive detected", lines[0]);
        Assert.Equal("Found 2 files", lines[1]);
        Assert.Equal("[1/2] assets/[first].bin", lines[2]);
        Assert.Equal("[2/2] assets/second.bin", lines[3]);
        Assert.StartsWith("Extracted 2 files in ", lines[4], StringComparison.Ordinal);
        Assert.EndsWith("s", lines[4], StringComparison.Ordinal);
        await AssertOutputsAsync(output, 2);
        await AssertOriginalsReleasedAsync(fixture);
    }

    /// <summary>Unlike noncancellable listing routes, WAD observes banner cancellation before publishing a count.</summary>
    [Fact]
    public async Task BannerCancellationStopsBeforeCountAndLeavesCreatedOutputDirectoryEmpty()
    {
        var fixture = await CreateFixtureAsync();
        var output = Path.Combine(_directory, "output");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var captured = new RetainedWadCommandWriter("WAD archive detected", cancellation.Cancel);

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            InvokeAsync(fixture.Input, output, captured, cancellation.Token));

        Assert.True(cancellation.IsCancellationRequested);
        Assert.True(failure.CancellationToken.IsCancellationRequested);
        Assert.True(captured.Triggered);
        Assert.DoesNotContain("Found ", captured.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Extracted ", captured.ToString(), StringComparison.Ordinal);
        Assert.True(Directory.Exists(output));
        Assert.Empty(Directory.EnumerateFileSystemEntries(output));
        await AssertOriginalsReleasedAsync(fixture);
    }

    /// <summary>Reporting cancellation preserves completed entries and succeeds when the final callback has already run.</summary>
    /// <param name="cancelAfterEntry">The completed entry whose verbose line requests cancellation.</param>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task CompletedEntryCancellationPreservesOriginalBoundary(int cancelAfterEntry)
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
            Assert.True(cancellation.IsCancellationRequested);
            Assert.True(failure.CancellationToken.IsCancellationRequested);
            Assert.DoesNotContain("Extracted ", captured.ToString(), StringComparison.Ordinal);
        }
        Assert.True(captured.Triggered);
        Assert.Contains("Found 2 files", captured.ToString(), StringComparison.Ordinal);
        await AssertOutputsAsync(output, cancelAfterEntry);
        await AssertOriginalsReleasedAsync(fixture);
    }

    /// <summary>Missing or malformed HED input retains exit 1, escaped diagnostics and the empty output-root convention.</summary>
    /// <param name="malformed">Whether the existing HED has an invalid PS1 terminator instead of being absent.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompanionFailureReturnsOneAndLeavesOutputRootEmpty(bool malformed)
    {
        var fixture = await CreateFixtureAsync(writeIndex: malformed, malformedIndex: malformed);
        var output = Path.Combine(_directory, "output");
        using var captured = new StringWriter(CultureInfo.InvariantCulture);

        Assert.Equal(1, await InvokeAsync(fixture.Input, output, captured, TestContext.Current.CancellationToken));

        Assert.Contains("WAD archive detected", captured.ToString(), StringComparison.Ordinal);
        Assert.Contains(malformed ? "Error: Invalid HED file: missing 0xFF terminator"
            : "Error: Companion HED file not found:", captured.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Found ", captured.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Extracted ", captured.ToString(), StringComparison.Ordinal);
        Assert.True(Directory.Exists(output));
        Assert.Empty(Directory.EnumerateFileSystemEntries(output));
        await AssertOriginalsReleasedAsync(fixture);
    }

    /// <summary>Authors only small original bytes and independent HED records using the existing fixture helper.</summary>
    /// <param name="writeIndex">Whether a physical same-stem companion is present.</param>
    /// <param name="malformedIndex">Whether its final PS1 marker is deliberately invalid.</param>
    /// <returns>The naming paths and exact input bytes required for preservation assertions.</returns>
    private async Task<(string Input, string Hed, byte[] Carrier, byte[]? Index)> CreateFixtureAsync(
        bool writeIndex = true, bool malformedIndex = false)
    {
        var input = Path.Combine(_directory, "[fixture].wad");
        var hed = Path.ChangeExtension(input, ".HED");
        byte[] carrier = [.. First, .. Second];
        byte[]? index = null;
        if (writeIndex)
        {
            index = malformedIndex
                ? WadRetainedArchiveFixture.Ps1Index(("first.bin", 0, (uint)First.Length),
                    ("second.bin", (uint)First.Length, (uint)Second.Length))
                : WadRetainedArchiveFixture.ThugIndex(("assets/[first].bin", 0, (uint)First.Length),
                    (@"\assets\second.bin", (uint)First.Length, (uint)Second.Length));
            if (malformedIndex)
            {
                index[^1] = 0xFE;
            }
            await File.WriteAllBytesAsync(hed, index, TestContext.Current.CancellationToken);
        }
        await File.WriteAllBytesAsync(input, carrier, TestContext.Current.CancellationToken);
        return (input, hed, carrier, index);
    }

    /// <summary>Checks exact published bytes and excludes later entries or leftover staging files.</summary>
    /// <param name="output">The independently selected output root.</param>
    /// <param name="completed">The number of complete outputs expected before the reporting boundary.</param>
    private static async Task AssertOutputsAsync(string output, int completed)
    {
        var extracted = Path.Combine(output, "[fixture]", "assets");
        Assert.Equal(First, await File.ReadAllBytesAsync(Path.Combine(extracted, "[first].bin"),
            TestContext.Current.CancellationToken));
        var second = Path.Combine(extracted, "second.bin");
        Assert.Equal(completed == 2, File.Exists(second));
        if (completed == 2)
        {
            Assert.Equal(Second, await File.ReadAllBytesAsync(second, TestContext.Current.CancellationToken));
        }
        Assert.Equal(completed, Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length);
    }

    /// <summary>Verifies both original byte sequences and proves no retained source handle survives command completion.</summary>
    /// <param name="fixture">The exact physical sources authored by this test.</param>
    private static async Task AssertOriginalsReleasedAsync((string Input, string Hed, byte[] Carrier, byte[]? Index) fixture)
    {
        Assert.Equal(fixture.Carrier, await File.ReadAllBytesAsync(fixture.Input, TestContext.Current.CancellationToken));
        using var carrier = File.Open(fixture.Input, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Equal(fixture.Carrier.Length, carrier.Length);
        if (fixture.Index is { } index)
        {
            Assert.Equal(index, await File.ReadAllBytesAsync(fixture.Hed, TestContext.Current.CancellationToken));
            using var companion = File.Open(fixture.Hed, FileMode.Open, FileAccess.Read, FileShare.None);
            Assert.Equal(index.Length, companion.Length);
        }
        else
        {
            Assert.False(File.Exists(fixture.Hed));
        }
    }

    /// <summary>Runs the actual parsed command with isolated Spectre output and always restores the global console.</summary>
    /// <param name="input">The test's original WAD path.</param>
    /// <param name="output">The independently selected destination.</param>
    /// <param name="writer">The output capture or cancellation observer.</param>
    /// <param name="cancellationToken">The command's original token.</param>
    /// <returns>The real command exit code, with default exception handling disabled.</returns>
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

    /// <summary>Retires only this test's controlled synthetic directory.</summary>
    public void Dispose() => TestDirectoryCleanup.Delete(_directory, _outputRoot, "retained-wad-command-");
}
