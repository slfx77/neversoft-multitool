using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Tests.Core.Formats.Archives;
using Spectre.Console;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Checks retained DDX command reporting, exact outputs and original cancellation/failure boundaries.</summary>
[Collection(nameof(AudioBatchCommandTests))]
public sealed class RetainedDdxCommandTests : IDisposable
{
    private const string FirstName = "Textures/[first].dds";
    private const string SecondName = "Audio/second.dds";
    private static readonly byte[] First = [0x44, 0x44, 0x53, 0x20, 0x11, 0x12, 0x13];
    private static readonly byte[] Second = [0x44, 0x44, 0x53, 0x20, 0x21, 0x22];
    private readonly string _outputRoot;
    private readonly string _directory;

    /// <summary>Creates only a bounded synthetic source/output directory under this checkout's TestOutput.</summary>
    public RetainedDdxCommandTests()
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
        _directory = Path.Combine(_outputRoot, "retained-ddx-command-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    /// <summary>The actual command retains its listed input and preserves texture counts, DDX names and output stems.</summary>
    [Fact]
    public async Task VerboseExtractionRetainsListedInputAndOriginalOutput()
    {
        var fixture = await CreateFixtureAsync();
        var output = Path.Combine(_directory, "output");
        using var captured = new RetainedWadCommandWriter("Found 2 textures", () => AssertInputRetained(fixture.Input));

        Assert.Equal(0, await InvokeAsync(fixture.Input, output, captured, TestContext.Current.CancellationToken));

        Assert.True(captured.Triggered);
        var lines = captured.ToString().Split(['\r', '\n'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal(5, lines.Length);
        Assert.Equal("DDX texture archive detected", lines[0]);
        Assert.Equal("Found 2 textures", lines[1]);
        Assert.Equal("[1/2] " + FirstName, lines[2]);
        Assert.Equal("[2/2] " + SecondName, lines[3]);
        Assert.StartsWith("Extracted 2 files in ", lines[4], StringComparison.Ordinal);
        Assert.EndsWith("s", lines[4], StringComparison.Ordinal);
        await AssertOutputsAsync(output, 2);
        await AssertOriginalReleasedAsync(fixture);
    }

    /// <summary>Banner-observer cancellation still permits the historical uncancelable listing/count, then propagates.</summary>
    [Fact]
    public async Task BannerCancellationStillReportsTextureCountThenPropagates()
    {
        var fixture = await CreateFixtureAsync();
        var output = Path.Combine(_directory, "output");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var captured = new RetainedWadCommandWriter("DDX texture archive detected", cancellation.Cancel);

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            InvokeAsync(fixture.Input, output, captured, cancellation.Token));

        Assert.True(captured.Triggered);
        Assert.True(cancellation.IsCancellationRequested);
        Assert.True(failure.CancellationToken.IsCancellationRequested);
        Assert.Contains("Found 2 textures", captured.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("[1/2]", captured.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Extracted ", captured.ToString(), StringComparison.Ordinal);
        Assert.True(Directory.Exists(output));
        Assert.Empty(Directory.EnumerateFileSystemEntries(output));
        await AssertOriginalReleasedAsync(fixture);
    }

    /// <summary>Entry-observer cancellation retains confirmed bytes and preserves normal success after the final callback.</summary>
    /// <param name="cancelAfterEntry">The one-based completed texture whose verbose status requests cancellation.</param>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task EntryCancellationPreservesCompletedOutputsAndOriginalBoundary(int cancelAfterEntry)
    {
        var fixture = await CreateFixtureAsync();
        var output = Path.Combine(_directory, "output");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var status = cancelAfterEntry == 1 ? "[1/2] " + FirstName : "[2/2] " + SecondName;
        using var captured = new RetainedWadCommandWriter(status, () =>
        {
            AssertInputRetained(fixture.Input);
            cancellation.Cancel();
        });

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
        Assert.Contains("Found 2 textures", captured.ToString(), StringComparison.Ordinal);
        await AssertOutputsAsync(output, cancelAfterEntry);
        await AssertOriginalReleasedAsync(fixture);
    }

    /// <summary>A throwing first-entry observer preserves its published payload and returns the original error exit code.</summary>
    [Fact]
    public async Task ProgressObserverFailurePreservesFirstOutputAndReleasesSource()
    {
        var fixture = await CreateFixtureAsync();
        var output = Path.Combine(_directory, "output");
        var failure = new IOException("DDX progress [observer] failed.");
        using var captured = new RetainedWadCommandWriter("[1/2] " + FirstName, () =>
        {
            AssertInputRetained(fixture.Input);
            throw failure;
        });

        Assert.Equal(1, await InvokeAsync(fixture.Input, output, captured, TestContext.Current.CancellationToken));

        Assert.True(captured.Triggered);
        var text = captured.ToString();
        Assert.Contains("DDX texture archive detected", text, StringComparison.Ordinal);
        Assert.Contains("Found 2 textures", text, StringComparison.Ordinal);
        Assert.Contains("[1/2] " + FirstName, text, StringComparison.Ordinal);
        Assert.Contains("Error: DDX progress [observer] failed.", text, StringComparison.Ordinal);
        Assert.DoesNotContain("[2/2]", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Extracted ", text, StringComparison.Ordinal);
        await AssertOutputsAsync(output, 1);
        await AssertOriginalReleasedAsync(fixture);
    }

    /// <summary>A malformed header retains the banner/error and existing empty output-directory convention.</summary>
    [Fact]
    public async Task MalformedListingReturnsFailureBeforeCountAndReleasesSource()
    {
        var fixture = await CreateFixtureAsync(malformedHeader: true);
        var output = Path.Combine(_directory, "output");
        using var captured = new StringWriter(CultureInfo.InvariantCulture);

        Assert.Equal(1, await InvokeAsync(fixture.Input, output, captured, TestContext.Current.CancellationToken));

        Assert.Contains("DDX texture archive detected", captured.ToString(), StringComparison.Ordinal);
        Assert.Contains("Error: DDX header is truncated (4 bytes, expected at least 16)",
            captured.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Found ", captured.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Extracted ", captured.ToString(), StringComparison.Ordinal);
        Assert.True(Directory.Exists(output));
        Assert.Empty(Directory.EnumerateFileSystemEntries(output));
        await AssertOriginalReleasedAsync(fixture);
    }

    /// <summary>Authors independent DDX metadata around two opaque DDS-like payloads; no texture decoder is involved.</summary>
    /// <param name="malformedHeader">Whether only four bytes of the required header are present.</param>
    /// <returns>The original input path and authored archive bytes.</returns>
    private async Task<(string Input, byte[] Bytes)> CreateFixtureAsync(bool malformedHeader = false)
    {
        var input = Path.Combine(_directory, "[fixture].ddx");
        var bytes = malformedHeader ? new byte[4] : DdxRetainedFixture.Build((FirstName, First), (SecondName, Second));
        await File.WriteAllBytesAsync(input, bytes, TestContext.Current.CancellationToken);
        return (input, bytes);
    }

    /// <summary>Requires the original physical source to stay owned through listing and every synchronous callback.</summary>
    /// <param name="input">The original fixture path observed by the actual command.</param>
    private static void AssertInputRetained(string input)
    {
        var failure = Assert.Throws<IOException>(() =>
        {
            using var unexpected = File.Open(input, FileMode.Open, FileAccess.Read, FileShare.None);
        });
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(32, failure.HResult & 0xFFFF); // ERROR_SHARING_VIOLATION
        }
    }

    /// <summary>Checks exact published bytes and excludes later outputs or leftover staging files.</summary>
    /// <param name="output">The independently selected output directory.</param>
    /// <param name="completed">The expected count of published textures.</param>
    private static async Task AssertOutputsAsync(string output, int completed)
    {
        var folder = Path.Combine(output, "[fixture]");
        Assert.Equal(First, await File.ReadAllBytesAsync(Path.Combine(folder, FirstName), TestContext.Current.CancellationToken));
        var second = Path.Combine(folder, SecondName);
        Assert.Equal(completed == 2, File.Exists(second));
        if (completed == 2)
        {
            Assert.Equal(Second, await File.ReadAllBytesAsync(second, TestContext.Current.CancellationToken));
        }
        Assert.Equal(completed, Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length);
    }

    /// <summary>Verifies original archive bytes and exclusive availability after the command drains every outcome.</summary>
    /// <param name="fixture">The exact synthetic input authored by this test.</param>
    private static async Task AssertOriginalReleasedAsync((string Input, byte[] Bytes) fixture)
    {
        Assert.Equal(fixture.Bytes, await File.ReadAllBytesAsync(fixture.Input, TestContext.Current.CancellationToken));
        using var exclusive = File.Open(fixture.Input, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Equal(fixture.Bytes.Length, exclusive.Length);
    }

    /// <summary>Invokes the actual parsed command and restores its serialized global Spectre console.</summary>
    /// <param name="input">The original DDX path.</param>
    /// <param name="output">The explicit destination.</param>
    /// <param name="writer">The captured console and optional synchronous observer.</param>
    /// <param name="cancellationToken">The command cancellation token.</param>
    /// <returns>The command exit code, with default exception handling disabled.</returns>
    private static async Task<int> InvokeAsync(string input, string output, TextWriter writer, CancellationToken cancellationToken)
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

    /// <summary>Removes only the current bounded directory after command-owned input retirement.</summary>
    public void Dispose() => TestDirectoryCleanup.Delete(_directory, _outputRoot, "retained-ddx-command-");
}
