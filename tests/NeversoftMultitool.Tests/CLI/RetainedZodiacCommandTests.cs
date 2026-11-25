using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Tests.Core.Formats.Archives;
using Slfx77.Multitool.Core.Operations;
using Spectre.Console;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Checks the actual Zodiac command's output, original boundaries and retained failed-cleanup retry.</summary>
[Collection(nameof(AudioBatchCommandTests))]
public sealed class RetainedZodiacCommandTests : IDisposable
{
    private const string FirstName = "assets/[first].bin";
    private const string SecondName = "audio/second.bin";
    private static readonly byte[] First = [0x11, 0x12, 0x13];
    private static readonly byte[] Second = [0x21, 0x22];
    private readonly string _outputRoot;
    private readonly string _directory;

    /// <summary>Creates only the current test's bounded synthetic source/output directory under TestOutput.</summary>
    public RetainedZodiacCommandTests()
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
        _directory = Path.Combine(_outputRoot, "retained-zodiac-command-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    /// <summary>The real command keeps its listed source locked and preserves the original banner/count/full paths.</summary>
    /// <returns>Completion after exact outputs and normal original-source release are verified.</returns>
    [Fact]
    public async Task VerboseExtractionRetainsListedInputAndOriginalOutput()
    {
        var token = TestContext.Current.CancellationToken;
        var fixture = await CreateFixtureAsync("[fixture].dat");
        var output = Path.Combine(_directory, "output");
        using var captured = new RetainedWadCommandWriter("Found 2 files", () => AssertInputRetained(fixture.Input));

        Assert.Equal(0, await InvokeAsync(ArchiveCommand.Create(), fixture.Input, output, captured, false, token));

        Assert.True(captured.Triggered);
        var lines = captured.ToString().Split(['\r', '\n'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal(5, lines.Length);
        Assert.Equal("Zodiac THSL archive detected", lines[0]);
        Assert.Equal("Found 2 files", lines[1]);
        Assert.Equal("[1/2] " + FirstName, lines[2]);
        Assert.Equal("[2/2] " + SecondName, lines[3]);
        Assert.StartsWith("Extracted 2 files in ", lines[4], StringComparison.Ordinal);
        Assert.EndsWith("s", lines[4], StringComparison.Ordinal);
        await AssertOutputsAsync(output, fixture.Input, 2);
        await AssertOriginalReleasedAsync(fixture);
    }

    /// <summary>Banner/count observer cancellation preserves both reports before the original Execute boundary.</summary>
    /// <param name="status">The actual report whose observer cancels the command.</param>
    /// <returns>Completion after cancellation propagation, empty output and source release.</returns>
    [Theory]
    [InlineData("Zodiac THSL archive detected")]
    [InlineData("Found 2 files")]
    public async Task ReportingCancellationPreservesCountThenPropagates(string status)
    {
        var fixture = await CreateFixtureAsync("[fixture].dat");
        var output = Path.Combine(_directory, "output");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var captured = new RetainedWadCommandWriter(status, cancellation.Cancel);

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            InvokeAsync(ArchiveCommand.Create(), fixture.Input, output, captured, false, cancellation.Token));

        Assert.True(captured.Triggered);
        Assert.True(failure.CancellationToken.IsCancellationRequested);
        Assert.Contains("Zodiac THSL archive detected", captured.ToString(), StringComparison.Ordinal);
        Assert.Contains("Found 2 files", captured.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("[1/2]", captured.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Extracted ", captured.ToString(), StringComparison.Ordinal);
        Assert.True(Directory.Exists(output));
        Assert.Empty(Directory.EnumerateFileSystemEntries(output));
        await AssertOriginalReleasedAsync(fixture);
    }

    /// <summary>Entry-report cancellation keeps published bytes and returns normal success after the final callback.</summary>
    /// <param name="cancelAfterEntry">The completed entry whose report requests cancellation.</param>
    /// <returns>Completion after the original per-entry boundary and source retirement are observed.</returns>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task EntryCancellationPreservesCompletedOutputsAndOriginalBoundary(int cancelAfterEntry)
    {
        var fixture = await CreateFixtureAsync("[fixture].dat");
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
            Assert.Equal(0, await InvokeAsync(ArchiveCommand.Create(), fixture.Input, output, captured, false, cancellation.Token));
            Assert.Contains("Extracted 2 files in ", captured.ToString(), StringComparison.Ordinal);
        }
        else
        {
            var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                InvokeAsync(ArchiveCommand.Create(), fixture.Input, output, captured, false, cancellation.Token));
            Assert.True(failure.CancellationToken.IsCancellationRequested);
            Assert.DoesNotContain("[2/2]", captured.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("Extracted ", captured.ToString(), StringComparison.Ordinal);
        }
        Assert.True(captured.Triggered);
        Assert.Contains("Found 2 files", captured.ToString(), StringComparison.Ordinal);
        await AssertOutputsAsync(output, fixture.Input, cancelAfterEntry);
        await AssertOriginalReleasedAsync(fixture);
    }

    /// <summary>Invalid metadata and ordinary probe I/O retain the original unsupported.dat result with no banner.</summary>
    /// <param name="locked">Whether a valid source is exclusively locked instead of containing an invalid table.</param>
    /// <returns>Completion after the original failure disposition and unchanged source bytes are verified.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnrecognizedOrLockedDatPreservesUnsupportedDisposition(bool locked)
    {
        var token = TestContext.Current.CancellationToken;
        var fixture = await CreateFixtureAsync("[fixture].dat", malformed: !locked);
        var output = Path.Combine(_directory, "output");
        using var captured = new StringWriter(CultureInfo.InvariantCulture);
        using (var sourceLock = locked ? File.Open(fixture.Input, FileMode.Open, FileAccess.Read, FileShare.None) : null)
        {
            Assert.Equal(1, await InvokeAsync(ArchiveCommand.Create(), fixture.Input, output, captured, false, token));
        }

        Assert.Equal("Unsupported archive format: .dat", captured.ToString().Trim());
        Assert.True(Directory.Exists(output));
        Assert.Empty(Directory.EnumerateFileSystemEntries(output));
        await AssertOriginalReleasedAsync(fixture);
    }

    /// <summary>An ordinary throwing progress observer keeps its published output and original error text/exit.</summary>
    /// <returns>Completion after the original error disposition and source release are checked.</returns>
    [Fact]
    public async Task ProgressObserverFailurePreservesFirstOutputAndReleasesSource()
    {
        var fixture = await CreateFixtureAsync("[fixture].dat");
        var output = Path.Combine(_directory, "output");
        var failure = new IOException("Zodiac progress [observer] failed.");
        using var captured = new RetainedWadCommandWriter("[1/2] " + FirstName, () =>
        {
            AssertInputRetained(fixture.Input);
            throw failure;
        });

        Assert.Equal(1, await InvokeAsync(ArchiveCommand.Create(), fixture.Input, output, captured, false,
            TestContext.Current.CancellationToken));

        Assert.True(captured.Triggered);
        Assert.Contains("Error: " + failure.Message, captured.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("[2/2]", captured.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Extracted ", captured.ToString(), StringComparison.Ordinal);
        await AssertOutputsAsync(output, fixture.Input, 1);
        await AssertOriginalReleasedAsync(fixture);
    }

    /// <summary>The same default-invoked command retains a marked observer owner and drains it before source/new input.</summary>
    /// <returns>Completion after an actual failed cleanup, next-invocation retry and normal second extraction.</returns>
    [Fact]
    public async Task FailedOutputOwnerSurvivesInvocationAndRetriesBeforeNextSource()
    {
        var token = TestContext.Current.CancellationToken;
        var original = await CreateFixtureAsync("[fixture].dat");
        var next = await CreateFixtureAsync("[next].dat");
        var output = Path.Combine(_directory, "output");
        var nextOutput = Path.Combine(_directory, "next-output");
        var command = ArchiveCommand.Create();
        var events = new List<string>();
        var pending = new DeclaredOutputOwner(() =>
        {
            AssertInputRetained(original.Input);
            using var exclusiveNext = File.Open(next.Input, FileMode.Open, FileAccess.Read, FileShare.None);
            events.Add("cleanup");
        });
        var failure = new IOException("Zodiac original [observer] failed.");
        failure.Data[StagedStreamExport.OutputRetirementDataKey] = pending;
        using var firstCapture = new RetainedWadCommandWriter("[1/2] " + FirstName, () =>
        {
            events.Add("observer");
            throw failure;
        });

        Assert.Equal(1, await InvokeAsync(command, original.Input, output, firstCapture, true, token));

        Assert.Equal(1, pending.Attempts);
        Assert.True(firstCapture.Triggered);
        Assert.Contains("Error: " + failure.Message, firstCapture.ToString(), StringComparison.Ordinal);
        Assert.Contains("Error: " + pending.Failure.Message, firstCapture.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("[2/2]", firstCapture.ToString(), StringComparison.Ordinal);
        Assert.IsAssignableFrom<IAsyncDisposable>(failure.Data["RetainedArchiveInput.ZodiacRetirement"]);
        Assert.Same(pending, failure.Data[StagedStreamExport.OutputRetirementDataKey]);
        AssertInputRetained(original.Input);
        await AssertOutputsAsync(output, original.Input, 1);
        using var secondCapture = new RetainedWadCommandWriter("Zodiac THSL archive detected", () =>
        {
            events.Add("new source");
            using var exclusiveOriginal = File.Open(original.Input, FileMode.Open, FileAccess.Read, FileShare.None);
            AssertInputRetained(next.Input);
        });

        Assert.Equal(0, await InvokeAsync(command, next.Input, nextOutput, secondCapture, true, token));

        Assert.True(secondCapture.Triggered);
        Assert.Equal(2, pending.Attempts);
        Assert.Collection(events,
            value => Assert.Equal("observer", value),
            value => Assert.Equal("cleanup", value),
            value => Assert.Equal("cleanup", value),
            value => Assert.Equal("new source", value));
        await AssertOutputsAsync(nextOutput, next.Input, 2);
        await AssertOriginalReleasedAsync(original);
        await AssertOriginalReleasedAsync(next);
    }

    /// <summary>Authors only tiny native Zodiac metadata and opaque payloads, without a decoder or original corpus.</summary>
    /// <param name="filename">The original physical.dat name used by the actual command.</param>
    /// <param name="malformed">Whether to author a zero directory count instead of a valid archive.</param>
    /// <returns>The exact path and bytes used for preservation assertions.</returns>
    private async Task<(string Input, byte[] Bytes)> CreateFixtureAsync(string filename, bool malformed = false)
    {
        var input = Path.Combine(_directory, filename);
        var bytes = malformed ? new byte[4] : ZodiacArchiveTests.Build((FirstName, First), (SecondName, Second));
        await File.WriteAllBytesAsync(input, bytes, TestContext.Current.CancellationToken);
        return (input, bytes);
    }

    /// <summary>Requires a real original source handle to remain held through callbacks and pending cleanup.</summary>
    /// <param name="input">The observed original physical source.</param>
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

    /// <summary>Checks original naming/bytes and excludes unreported members and stale temporary files.</summary>
    /// <param name="output">The explicit destination.</param>
    /// <param name="input">The actual source naming path.</param>
    /// <param name="completed">The expected published-member count.</param>
    /// <returns>Completion after exact opaque payload checks.</returns>
    private static async Task AssertOutputsAsync(string output, string input, int completed)
    {
        var folder = Path.Combine(output, Path.GetFileNameWithoutExtension(input));
        var token = TestContext.Current.CancellationToken;
        Assert.Equal(First, await File.ReadAllBytesAsync(Path.Combine(folder, FirstName), token));
        var second = Path.Combine(folder, SecondName);
        Assert.Equal(completed == 2, File.Exists(second));
        if (completed == 2)
        {
            Assert.Equal(Second, await File.ReadAllBytesAsync(second, token));
        }
        Assert.Equal(completed, Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length);
    }

    /// <summary>Checks unchanged physical input bytes and exclusive availability after normal retirement.</summary>
    /// <param name="fixture">The independently authored source.</param>
    /// <returns>Completion after original bytes are compared.</returns>
    private static async Task AssertOriginalReleasedAsync((string Input, byte[] Bytes) fixture)
    {
        Assert.Equal(fixture.Bytes, await File.ReadAllBytesAsync(fixture.Input, TestContext.Current.CancellationToken));
        using var exclusive = File.Open(fixture.Input, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Equal(fixture.Bytes.Length, exclusive.Length);
    }

    /// <summary>Invokes an actual reusable Command while restoring the serialized global Spectre console.</summary>
    /// <param name="command">The command graph whose existing dictionary retains failed retirement.</param>
    /// <param name="input">The actual source.</param>
    /// <param name="output">The explicit destination.</param>
    /// <param name="writer">The exact console capture and optional observer.</param>
    /// <param name="defaultExceptionHandler">Whether to preserve normal invocation exception normalization.</param>
    /// <param name="cancellationToken">The actual command token.</param>
    /// <returns>The normal command exit, or unchanged exception when handling is disabled.</returns>
    private static async Task<int> InvokeAsync(Command command, string input, string output, TextWriter writer,
        bool defaultExceptionHandler, CancellationToken cancellationToken)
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
            return await command.Parse([input, "-o", output, "-v"]).InvokeAsync(
                new InvocationConfiguration { EnableDefaultExceptionHandler = defaultExceptionHandler }, cancellationToken);
        }
        finally
        {
            AnsiConsole.Console = previousConsole;
        }
    }

    /// <summary>Supplies one declared cleanup fault without pretending to inject an actual disk-close failure.</summary>
    /// <param name="observe">Checks source ownership before each explicit retirement attempt.</param>
    private sealed class DeclaredOutputOwner(Action observe) : IAsyncDisposable
    {
        internal int Attempts { get; private set; }
        internal IOException Failure { get; } = new("Zodiac declared cleanup failed once.");

        /// <summary>Fails once, then completes the exact retained cleanup stage.</summary>
        /// <returns>The original synthetic cleanup failure or successful retry.</returns>
        public ValueTask DisposeAsync()
        {
            Attempts++;
            observe();
            return Attempts == 1 ? ValueTask.FromException(Failure) : ValueTask.CompletedTask;
        }
    }

    /// <summary>Deletes only this test's bounded synthetic directory after owned inputs have retired.</summary>
    public void Dispose() => TestDirectoryCleanup.Delete(_directory, _outputRoot, "retained-zodiac-command-");
}
