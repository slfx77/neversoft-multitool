using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Tests.Core.Formats.Archives;
using Spectre.Console;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Checks PAK CLI probing, ordered reporting, cancellation and retained input retirement.</summary>
[Collection(nameof(AudioBatchCommandTests))]
public sealed class RetainedPakCommandTests : IDisposable
{
    private static readonly byte[] First = [0x10, 0x20, 0x30];
    private static readonly byte[] Second = [0x40, 0x50, 0x60, 0x70];
    private readonly string _outputRoot;
    private readonly string _directory;

    /// <summary>Creates a bounded source/output scope under this checkout's TestOutput root.</summary>
    public RetainedPakCommandTests()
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
        _directory = Path.Combine(_outputRoot, "retained-pak-command-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    /// <summary>The actual verbose route keeps its banner, full paths, exact payloads and original output stem.</summary>
    /// <param name="fileName">An existing compound PAK or APK CLI route.</param>
    [Theory]
    [InlineData("[fixture].pak.ps2")]
    [InlineData("[fixture].apk.ngc")]
    public async Task SuccessfulCommandPreservesOutputAndVerboseOrder(string fileName)
    {
        var fixture = await CreateFixtureAsync(fileName);
        var output = Path.Combine(_directory, "output");
        using var captured = new StringWriter(CultureInfo.InvariantCulture);

        Assert.Equal(0, await InvokeAsync(fixture.Input, output, captured, TestContext.Current.CancellationToken));

        var lines = captured.ToString().Split(['\r', '\n'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal(5, lines.Length);
        Assert.Equal("PAK archive detected", lines[0]);
        Assert.Equal("Found 2 files", lines[1]);
        Assert.Equal("[1/2] assets/[first].bin", lines[2]);
        Assert.Equal("[2/2] assets/second.bin", lines[3]);
        Assert.StartsWith("Extracted 2 files in ", lines[4], StringComparison.Ordinal);
        Assert.EndsWith("s", lines[4], StringComparison.Ordinal);
        await AssertOutputsAsync(output, Path.GetFileNameWithoutExtension(fileName), 2);
        await AssertOriginalReleasedAsync(fixture);
    }

    /// <summary>Unrecognized bytes and primary-open failures retain the original raw-data message and exit code.</summary>
    /// <param name="locked">Whether a valid input is exclusively held instead of containing raw non-table bytes.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProbeFailureReturnsRawDataMessageWithoutBanner(bool locked)
    {
        var fixture = await CreateFixtureAsync();
        if (!locked)
        {
            byte[] raw = [0x10, 0x20, 0x30, 0x40];
            await File.WriteAllBytesAsync(fixture.Input, raw, TestContext.Current.CancellationToken);
            fixture = (fixture.Input, raw);
        }
        var output = Path.Combine(_directory, "output");
        using var captured = new StringWriter(CultureInfo.InvariantCulture);
        using (var held = locked ? File.Open(fixture.Input, FileMode.Open, FileAccess.Read, FileShare.None) : null)
        {
            Assert.Equal(1, await InvokeAsync(fixture.Input, output, captured, TestContext.Current.CancellationToken));
        }

        Assert.Equal("PAK raw data file (no entry table, not an extractable archive)", captured.ToString().Trim());
        Assert.True(Directory.Exists(output));
        Assert.Empty(Directory.EnumerateFileSystemEntries(output));
        await AssertOriginalReleasedAsync(fixture);
    }

    /// <summary>A table that needs absent companion data is still listed before extraction reports its failure.</summary>
    [Fact]
    public async Task MissingCompanionReportsCountBeforeErrorWithoutPublishingFiles()
    {
        var fixture = await CreateFixtureAsync(companionPayload: true);
        var output = Path.Combine(_directory, "output");
        using var captured = new StringWriter(CultureInfo.InvariantCulture);

        Assert.Equal(1, await InvokeAsync(fixture.Input, output, captured, TestContext.Current.CancellationToken));

        var text = captured.ToString();
        Assert.StartsWith("PAK archive detected" + Environment.NewLine + "Found 2 files" + Environment.NewLine,
            text, StringComparison.Ordinal);
        Assert.Contains("Error: ", text, StringComparison.Ordinal);
        Assert.DoesNotContain("PAK raw data file", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Extracted ", text, StringComparison.Ordinal);
        Assert.True(Directory.Exists(output));
        Assert.Empty(Directory.EnumerateFileSystemEntries(output));
        await AssertOriginalReleasedAsync(fixture);
    }

    /// <summary>Banner-observer cancellation preserves the uncancelled listing before the extraction boundary.</summary>
    [Fact]
    public async Task BannerCancellationStillReportsCountThenPropagates()
    {
        var fixture = await CreateFixtureAsync();
        var output = Path.Combine(_directory, "output");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var captured = new RetainedWadCommandWriter("PAK archive detected", cancellation.Cancel);

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            InvokeAsync(fixture.Input, output, captured, cancellation.Token));

        Assert.True(captured.Triggered);
        Assert.True(cancellation.IsCancellationRequested);
        Assert.True(failure.CancellationToken.IsCancellationRequested);
        Assert.Contains("Found 2 files", captured.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Extracted ", captured.ToString(), StringComparison.Ordinal);
        Assert.True(Directory.Exists(output));
        Assert.Empty(Directory.EnumerateFileSystemEntries(output));
        await AssertOriginalReleasedAsync(fixture);
    }

    /// <summary>Entry-observer cancellation preserves completed files and succeeds after the final callback.</summary>
    /// <param name="cancelAfterEntry">The one-based completed entry that requests cancellation.</param>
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
            Assert.True(failure.CancellationToken.IsCancellationRequested);
            Assert.DoesNotContain("Extracted ", captured.ToString(), StringComparison.Ordinal);
        }
        Assert.True(captured.Triggered);
        Assert.True(cancellation.IsCancellationRequested);
        Assert.Contains("Found 2 files", captured.ToString(), StringComparison.Ordinal);
        await AssertOutputsAsync(output, "[fixture]", cancelAfterEntry);
        await AssertOriginalReleasedAsync(fixture);
    }

    /// <summary>Creates two named payloads with the common independent PAK test fixture writer.</summary>
    /// <param name="fileName">The original naming path's filename.</param>
    /// <param name="companionPayload">Whether payload offsets require a deliberately absent companion.</param>
    /// <returns>The original path and byte sequence used to check preservation.</returns>
    private async Task<(string Input, byte[] Primary)> CreateFixtureAsync(string fileName = "[fixture].pak",
        bool companionPayload = false)
    {
        var input = Path.Combine(_directory, fileName);
        byte[] primary;
        if (companionPayload)
        {
            primary = PakRetainedArchiveFixture.Pair(1, First, Second).Primary;
        }
        else if (fileName.EndsWith(".ngc", StringComparison.OrdinalIgnoreCase))
        {
            primary = PakRetainedArchiveFixture.Stored(true, true,
                ("assets/[first].bin", PakRetainedArchiveFixture.QbType, 0u, First),
                ("assets/second.bin", PakRetainedArchiveFixture.QbType, 0u, Second));
        }
        else
        {
            primary = PakRetainedArchiveFixture.Little(("assets/[first].bin", First), ("assets/second.bin", Second));
        }
        await File.WriteAllBytesAsync(input, primary, TestContext.Current.CancellationToken);
        return (input, primary);
    }

    /// <summary>Checks exact published bytes, completed-file count and absence of leftover staging outputs.</summary>
    /// <param name="output">The test's separate output directory.</param>
    /// <param name="stem">The original path's last-extension-only extraction stem.</param>
    /// <param name="completed">The expected number of complete files at the reporting boundary.</param>
    private static async Task AssertOutputsAsync(string output, string stem, int completed)
    {
        var extracted = Path.Combine(output, stem, "assets");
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

    /// <summary>Checks original bytes and proves command completion released the primary source handle.</summary>
    /// <param name="fixture">The exact physical original created by this test.</param>
    private static async Task AssertOriginalReleasedAsync((string Input, byte[] Primary) fixture)
    {
        Assert.Equal(fixture.Primary, await File.ReadAllBytesAsync(fixture.Input, TestContext.Current.CancellationToken));
        using var exclusive = File.Open(fixture.Input, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Equal(fixture.Primary.Length, exclusive.Length);
    }

    /// <summary>Invokes the real parsed command with isolated output and restores the global console afterward.</summary>
    /// <param name="input">The original PAK input.</param>
    /// <param name="output">The explicitly chosen test destination.</param>
    /// <param name="writer">The capture or synchronous reporting observer.</param>
    /// <param name="cancellationToken">The original command token.</param>
    /// <returns>The real exit code with default exception handling disabled.</returns>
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

    /// <summary>Removes only this test's controlled synthetic source/output directory.</summary>
    public void Dispose() => TestDirectoryCleanup.Delete(_directory, _outputRoot, "retained-pak-command-");
}
