using System.CommandLine;
using System.Globalization;
using System.IO.Compression;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.Archives;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Operations;
using Slfx77.Multitool.Media.Processes;
using Spectre.Console;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Checks the three remaining mobile command routes against their distinct original boundaries.</summary>
[Collection(nameof(AudioBatchCommandTests))]
public sealed class RetainedMobileCommandTests : IDisposable
{
    private const int Jar = 0;
    private const int Resource = 1;
    private const int Jamdat = 2;
    private static readonly byte[] First = [1, 2, 3];
    private static readonly byte[] Later = [0x21, 0x22];
    private readonly string _outputRoot;
    private readonly string _directory;

    /// <summary>Owns one bounded synthetic directory without consulting original game content.</summary>
    public RetainedMobileCommandTests()
    {
        DirectoryInfo? repository = new(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "NeversoftMultitool.slnx")))
        {
            repository = repository.Parent;
        }
        if (repository is null)
        {
            throw new DirectoryNotFoundException("Cannot locate the NeversoftMultitool test checkout.");
        }
        _outputRoot = Path.Combine(repository.FullName, "TestOutput");
        _directory = Path.Combine(_outputRoot, "retained-mobile-command-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    /// <summary>The actual command retains every accepted original and preserves banner, count, full names and bytes.</summary>
    /// <param name="format">The existing JAR, resource or numeric companion route.</param>
    /// <returns>Completion after actual extraction and exclusive access after retirement.</returns>
    [Theory]
    [InlineData(Jar)]
    [InlineData(Resource)]
    [InlineData(Jamdat)]
    public async Task VerboseCommandRetainsOriginalsAndPreservesReports(int format)
    {
        var fixture = await CreateFixtureAsync(format, "source");
        var output = Path.Combine(_directory, "output");
        using var captured = new RetainedWadCommandWriter("Found 2 files", () => AssertHeld(fixture));

        Assert.Equal(0, await InvokeAsync(ArchiveCommand.Create(), fixture, output, captured, false,
            TestContext.Current.CancellationToken));

        Assert.True(captured.Triggered);
        var lines = Lines(captured);
        Assert.Equal(5, lines.Length);
        Assert.Equal(fixture.Banner, lines[0]);
        Assert.Equal("Found 2 files", lines[1]);
        Assert.Equal("[1/2] " + fixture.Names[0], lines[2]);
        Assert.Equal("[2/2] " + fixture.Names[1], lines[3]);
        Assert.StartsWith("Extracted 2 files in ", lines[4], StringComparison.Ordinal);
        await AssertOutputsAsync(fixture, output, 2);
        await AssertReleasedAsync(fixture);
    }

    /// <summary>Banner/count cancellation still permits the original reports before Execute observes it.</summary>
    /// <param name="format">The existing mobile route.</param>
    /// <param name="atCount">Whether count, instead of banner, requests cancellation.</param>
    /// <returns>Completion after cancellation and empty output are observed.</returns>
    [Theory]
    [InlineData(Jar, false)]
    [InlineData(Jar, true)]
    [InlineData(Resource, false)]
    [InlineData(Resource, true)]
    [InlineData(Jamdat, false)]
    [InlineData(Jamdat, true)]
    public async Task ReportingCancellationPreservesCountBeforeExecute(int format, bool atCount)
    {
        var fixture = await CreateFixtureAsync(format, "source");
        var output = Path.Combine(_directory, "output");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var captured = new RetainedWadCommandWriter(atCount ? "Found 2 files" : fixture.Banner, cancellation.Cancel);

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            InvokeAsync(ArchiveCommand.Create(), fixture, output, captured, false, cancellation.Token));

        Assert.True(failure.CancellationToken.IsCancellationRequested);
        Assert.True(captured.Triggered);
        Assert.Contains(fixture.Banner, captured.ToString(), StringComparison.Ordinal);
        Assert.Contains("Found 2 files", captured.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("[1/2]", captured.ToString(), StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(output));
        await AssertReleasedAsync(fixture);
    }

    /// <summary>Member callbacks keep their original first/final cancellation observation points.</summary>
    /// <param name="format">The existing mobile route.</param>
    /// <param name="completed">The callback requesting cancellation.</param>
    /// <returns>Completion after exact published bytes and retirement are checked.</returns>
    [Theory]
    [InlineData(Jar, 1)]
    [InlineData(Jar, 2)]
    [InlineData(Resource, 1)]
    [InlineData(Resource, 2)]
    [InlineData(Jamdat, 1)]
    [InlineData(Jamdat, 2)]
    public async Task EntryCancellationPreservesCompletedBoundary(int format, int completed)
    {
        var fixture = await CreateFixtureAsync(format, "source");
        var output = Path.Combine(_directory, "output");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var status = string.Create(CultureInfo.InvariantCulture, $"[{completed}/2] ") + fixture.Names[completed - 1];
        using var captured = new RetainedWadCommandWriter(status, cancellation.Cancel);
        if (completed == 2)
        {
            Assert.Equal(0, await InvokeAsync(ArchiveCommand.Create(), fixture, output, captured, false, cancellation.Token));
            Assert.Contains("Extracted 2 files in ", captured.ToString(), StringComparison.Ordinal);
        }
        else
        {
            var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                InvokeAsync(ArchiveCommand.Create(), fixture, output, captured, false, cancellation.Token));
            Assert.True(failure.CancellationToken.IsCancellationRequested);
            Assert.DoesNotContain("[2/2]", captured.ToString(), StringComparison.Ordinal);
        }
        Assert.True(captured.Triggered);
        await AssertOutputsAsync(fixture, output, completed);
        await AssertReleasedAsync(fixture);
    }

    /// <summary>The original distinct probe/refusal policies remain visible through actual command invocation.</summary>
    /// <param name="format">The existing mobile route.</param>
    /// <param name="kind">The independent malformed, empty, naming, companion or I/O condition.</param>
    /// <returns>Completion after unchanged source bytes and no extraction are verified.</returns>
    [Theory]
    [InlineData(Jar, "malformed")]
    [InlineData(Jar, "empty")]
    [InlineData(Jar, "locked")]
    [InlineData(Resource, "malformed")]
    [InlineData(Resource, "name")]
    [InlineData(Resource, "locked")]
    [InlineData(Jamdat, "name")]
    [InlineData(Jamdat, "missing")]
    [InlineData(Jamdat, "locked")]
    public async Task ProbeDispositionPreservesOriginalReports(int format, string kind)
    {
        var fixture = await CreateFixtureAsync(format, "source");
        var output = Path.Combine(_directory, "output");
        if (kind == "malformed" || kind == "empty")
        {
            byte[] bytes = new byte[4];
            if (kind == "empty")
            {
                using var memory = new MemoryStream();
                var empty = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true);
                await empty.DisposeAsync();
                bytes = memory.ToArray();
            }
            await File.WriteAllBytesAsync(fixture.Input, bytes, TestContext.Current.CancellationToken);
            fixture.Sources[fixture.Input] = bytes;
        }
        else if (kind == "name")
        {
            var next = Path.Combine(Path.GetDirectoryName(fixture.Input)!, format == Resource ? "table.raw" : "other.0");
            File.Move(fixture.Input, next);
            var bytes = fixture.Sources[fixture.Input];
            fixture.Sources.Remove(fixture.Input);
            fixture.Sources.Add(next, bytes);
            fixture = fixture with { Input = next };
        }
        else if (kind == "missing")
        {
            var missing = Path.Combine(Path.GetDirectoryName(fixture.Input)!, "game.2");
            File.Delete(missing);
            Assert.True(fixture.Sources.Remove(missing));
        }
        using var captured = new StringWriter(CultureInfo.InvariantCulture);
        using (var sourceLock = kind == "locked" ? File.Open(fixture.Input, FileMode.Open, FileAccess.Read, FileShare.None) : null)
        {
            Assert.Equal(1, await InvokeAsync(ArchiveCommand.Create(), fixture, output, captured, false,
                TestContext.Current.CancellationToken));
        }
        var line = Assert.Single(Lines(captured));
        if (format == Resource && kind == "locked")
        {
            Assert.StartsWith("Error: ", line, StringComparison.Ordinal);
            Assert.DoesNotContain("Unsupported archive", line, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal("Unsupported archive format: " + Path.GetExtension(fixture.Input), line);
        }
        Assert.Empty(Directory.EnumerateFileSystemEntries(output));
        await AssertReleasedAsync(fixture);
    }

    /// <summary>A pre-canceled actual command does not reach even an exclusively locked candidate source.</summary>
    /// <param name="format">The existing mobile route.</param>
    /// <returns>Completion after zero reports/output and unchanged source availability.</returns>
    [Theory]
    [InlineData(Jar)]
    [InlineData(Resource)]
    [InlineData(Jamdat)]
    public async Task PreCanceledCommandStopsBeforeProbe(int format)
    {
        var fixture = await CreateFixtureAsync(format, "source");
        var output = Path.Combine(_directory, "output");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();
        using var captured = new StringWriter(CultureInfo.InvariantCulture);
        using (var sourceLock = File.Open(fixture.Input, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                InvokeAsync(ArchiveCommand.Create(), fixture, output, captured, false, cancellation.Token));
            Assert.True(failure.CancellationToken.IsCancellationRequested);
        }
        Assert.Equal(string.Empty, captured.ToString());
        Assert.False(Directory.Exists(output));
        await AssertReleasedAsync(fixture);
    }

    /// <summary>The same command retries actual declared prerequisites before old originals and new admission.</summary>
    /// <param name="format">The existing mobile route and its actual cleanup marker family.</param>
    /// <returns>Completion after failed retirement, ordered retry and successful next extraction.</returns>
    [Theory]
    [InlineData(Jar)]
    [InlineData(Resource)]
    [InlineData(Jamdat)]
    public async Task PendingOwnerRetriesBeforeOriginalsAndNextAdmission(int format)
    {
        var original = await CreateFixtureAsync(format, "source");
        var next = await CreateFixtureAsync(format, "next");
        var command = ArchiveCommand.Create();
        var events = new List<string>();
        SeekableInputSnapshot? snapshot = null;
        var pending = new DeclaredOwner(() =>
        {
            AssertHeld(original);
            foreach (var path in next.Sources.Keys)
            {
                using var exclusive = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
            }
            if (snapshot is not null)
            {
                Assert.True(snapshot.Stream.CanRead);
            }
            events.Add("cleanup");
        });
        var failure = new IOException("Original mobile [observer] failed.");
        var marker = format == Jar ? StagedStreamExport.OutputRetirementDataKey : StreamingMediaProcess.RetirementDataKey;
        failure.Data[marker] = pending;
        if (format == Jar)
        {
            snapshot = CreateSnapshot();
            Assert.Same(failure, JarArchive.RetireMemberSnapshot(snapshot, failure));
            Assert.Same(snapshot, failure.Data["SeekableInputSnapshot.InputRetirement"]);
            Assert.Equal(0, pending.Attempts);
            Assert.True(snapshot.Stream.CanRead);
        }
        using var firstCapture = new RetainedWadCommandWriter("[1/2] " + original.Names[0], () =>
        {
            events.Add("observer");
            throw failure;
        });
        var firstOutput = Path.Combine(_directory, "output");
        Assert.Equal(1, await InvokeAsync(command, original, firstOutput, firstCapture, true,
            TestContext.Current.CancellationToken));
        Assert.Equal(1, pending.Attempts);
        Assert.Same(pending, failure.Data[marker]);
        Assert.Contains("Error: " + failure.Message, firstCapture.ToString(), StringComparison.Ordinal);
        Assert.Contains("Error: " + pending.Failure.Message, firstCapture.ToString(), StringComparison.Ordinal);
        AssertHeld(original);
        await AssertOutputsAsync(original, firstOutput, 1);
        using var secondCapture = new RetainedWadCommandWriter(next.Banner, () =>
        {
            events.Add("new source");
            AssertAvailable(original);
            AssertHeld(next);
            if (snapshot is not null)
            {
                Assert.Throws<ObjectDisposedException>(() => snapshot.Stream.ReadByte());
            }
        });
        var nextOutput = Path.Combine(_directory, "next-output");
        Assert.Equal(0, await InvokeAsync(command, next, nextOutput, secondCapture, true,
            TestContext.Current.CancellationToken));
        Assert.True(secondCapture.Triggered);
        Assert.Equal(2, pending.Attempts);
        Assert.Collection(events,
            value => Assert.Equal("observer", value), value => Assert.Equal("cleanup", value),
            value => Assert.Equal("cleanup", value), value => Assert.Equal("new source", value));
        await AssertOutputsAsync(next, nextOutput, 2);
        await AssertReleasedAsync(original);
        await AssertReleasedAsync(next);
    }

    /// <summary>The real captured RAW probe avoids payload reads; later listing preserves the original read failure.</summary>
    /// <returns>Completion after probe/list separation, original failure and source ownership are observed.</returns>
    [Fact]
    public async Task ResourceIndexProbeDefersPayloadReadsUntilListing()
    {
        var source = new PrefixFailureStream(RetainedJ2meResourceInputTests.Build(First)) { Position = 3 };
        await using var input = new RetainedArchiveInput(source, "res2.raw", ArchiveExtractionFormat.J2meResource);
        Assert.True(input.TryIsJ2meResourceArchive(CancellationToken.None));
        Assert.Equal(25L, source.BytesRead);
        Assert.Equal(0, source.PayloadReadAttempts);
        Assert.Equal(3L, source.Position);
        Assert.Throws<InvalidOperationException>(() => input.Entries);
        Assert.Same(source.Failure, Record.Exception(() => input.TryLoadListing(CancellationToken.None)));
        Assert.Equal(1, source.PayloadReadAttempts);
        Assert.Equal(0, source.DisposeCount);
        await input.DisposeAsync();
        Assert.Equal(1, source.DisposeCount);
    }

    /// <summary>The actual public JAR facade preserves primary error and holds its source behind failed output/snapshot cleanup.</summary>
    /// <returns>Completion after a failing and successful explicit retirement attempt.</returns>
    [Fact]
    public async Task PublicJarFacadeKeepsOriginalBehindPendingOutputAndSnapshot()
    {
        var fixture = await CreateFixtureAsync(Jar, "source");
        var snapshot = CreateSnapshot();
        var pending = new DeclaredOwner(() =>
        {
            AssertHeld(fixture);
            Assert.True(snapshot.Stream.CanRead);
        });
        var failure = new IOException("Original public JAR observer failed.");
        failure.Data[StagedStreamExport.OutputRetirementDataKey] = pending;
        Assert.Same(failure, JarArchive.RetireMemberSnapshot(snapshot, failure));
        var output = Path.Combine(_directory, "output");
        Assert.Same(failure, Record.Exception(() => JarArchive.ExtractFiles(fixture.Input, output,
            (_, _) => throw failure, TestContext.Current.CancellationToken)));
        Assert.Equal(0, pending.Attempts);
        AssertHeld(fixture);
        var retirement = Assert.IsAssignableFrom<IAsyncDisposable>(RecursiveUnpackRetirement.GetPending(failure));
        Assert.Same(pending.Failure, await Assert.ThrowsAsync<IOException>(async () => await retirement.DisposeAsync()));
        Assert.True(snapshot.Stream.CanRead);
        AssertHeld(fixture);
        await retirement.DisposeAsync();
        Assert.Equal(2, pending.Attempts);
        Assert.Throws<ObjectDisposedException>(() => snapshot.Stream.ReadByte());
        await AssertOutputsAsync(fixture, output, 1);
        await AssertReleasedAsync(fixture);
    }

    private async Task<Fixture> CreateFixtureAsync(int format, string name)
    {
        var directory = Path.Combine(_directory, name);
        Directory.CreateDirectory(directory);
        var sources = new Dictionary<string, byte[]>();
        var token = TestContext.Current.CancellationToken;
        if (format == Jamdat)
        {
            var data = await JamdatArchiveFixture.WriteAsync(directory, 4096, 4096, token);
            for (var offset = 0; offset < data.Data.Length; offset += 4096)
            {
                sources.Add(Path.Combine(directory, string.Create(CultureInfo.InvariantCulture, $"game.{offset / 4096}")),
                    data.Data.AsSpan(offset, Math.Min(4096, data.Data.Length - offset)).ToArray());
            }
            return new Fixture(data.Path, sources, "JAMDAT split bundle archive detected",
                ["member_000.bin", "member_001.bin"],
                [Enumerable.Repeat((byte)1, 4096).ToArray(), Enumerable.Repeat((byte)2, 4096).ToArray()]);
        }
        if (format == Jar)
        {
            var path = Path.Combine(directory, "[fixture].jar");
            var bytes = JarArchiveTests.Package(("assets/[later].bin", Later));
            await File.WriteAllBytesAsync(path, bytes, token);
            sources.Add(path, bytes);
            return new Fixture(path, sources, "JAR archive detected", ["META-INF/MANIFEST.MF", "assets/[later].bin"],
                ["Manifest-Version: 1.0\r\nMIDlet-Name: Synthetic\r\n"u8.ToArray(), Later]);
        }
        var resourcePath = Path.Combine(directory, "res2.raw");
        var resourceBytes = RetainedJ2meResourceInputTests.Build(First);
        await File.WriteAllBytesAsync(resourcePath, resourceBytes, token);
        sources.Add(resourcePath, resourceBytes);
        return new Fixture(resourcePath, sources, "J2ME resources archive detected",
            ["resource_017_type_00.bin", "resource_066_type_03.mid"],
            [First, [.. "MThd"u8, 0, 0, 0, 6, 0, 0, 0, 1, 0, 96]]);
    }

    private static string[] Lines(TextWriter capture) => capture.ToString()!.Split(['\r', '\n'],
        StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static void AssertHeld(Fixture fixture)
    {
        foreach (var path in fixture.Sources.Keys)
        {
            Assert.Throws<IOException>(() =>
            {
                using var unexpected = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
            });
        }
    }

    private static void AssertAvailable(Fixture fixture)
    {
        foreach (var path in fixture.Sources.Keys)
        {
            using var available = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
        }
    }

    private static async Task AssertReleasedAsync(Fixture fixture)
    {
        foreach (var source in fixture.Sources)
        {
            Assert.Equal(source.Value, await File.ReadAllBytesAsync(source.Key, TestContext.Current.CancellationToken));
        }
        AssertAvailable(fixture);
    }

    private static async Task AssertOutputsAsync(Fixture fixture, string output, int completed)
    {
        var folder = Path.Combine(output, Path.GetFileNameWithoutExtension(fixture.Input));
        for (var i = 0; i < completed; i++)
        {
            Assert.Equal(fixture.Payloads[i], await File.ReadAllBytesAsync(Path.Combine(folder, fixture.Names[i]),
                TestContext.Current.CancellationToken));
        }
        Assert.Equal(completed, Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length);
    }

    private static SeekableInputSnapshot CreateSnapshot() => SeekableInputSnapshot.CreateGenerated(
        (output, _) => output.Write(First), First.Length, CancellationToken.None);

    private static async Task<int> InvokeAsync(Command command, Fixture fixture, string output, TextWriter writer,
        bool defaultExceptionHandler, CancellationToken cancellationToken)
    {
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(writer), Ansi = AnsiSupport.No, Interactive = InteractionSupport.No
        });
        console.Profile.Width = 4096;
        var previous = AnsiConsole.Console;
        try
        {
            AnsiConsole.Console = console;
            return await command.Parse([fixture.Input, "-o", output, "-v"]).InvokeAsync(
                new InvocationConfiguration { EnableDefaultExceptionHandler = defaultExceptionHandler }, cancellationToken);
        }
        finally { AnsiConsole.Console = previous; }
    }

    private sealed record Fixture(string Input, Dictionary<string, byte[]> Sources, string Banner, string[] Names, byte[][] Payloads);

    /// <summary>Declares a cleanup owner; this does not pretend to inject a physical disk-close failure.</summary>
    private sealed class DeclaredOwner(Action observe) : IAsyncDisposable
    {
        internal int Attempts { get; private set; }
        internal IOException Failure { get; } = new("Declared mobile cleanup failed once.");
        public ValueTask DisposeAsync()
        {
            Attempts++;
            observe();
            return Attempts == 1 ? ValueTask.FromException(Failure) : ValueTask.CompletedTask;
        }
    }

    /// <summary>Uses contained MemoryStream delegation so Span and array reads cannot recurse through virtual base methods.</summary>
    private sealed class PrefixFailureStream(byte[] bytes) : Stream
    {
        private readonly MemoryStream _source = new(bytes, writable: false);
        internal IOException Failure { get; } = new("Original RAW prefix read failed.");
        internal long BytesRead { get; private set; }
        internal int PayloadReadAttempts { get; private set; }
        internal int DisposeCount { get; private set; }
        public override bool CanRead => _source.CanRead;
        public override bool CanSeek => _source.CanSeek;
        public override bool CanWrite => false;
        public override long Length => _source.Length;
        public override long Position { get => _source.Position; set => _source.Position = value; }
        public override int Read(Span<byte> buffer)
        {
            if (_source.Position >= 25)
            {
                PayloadReadAttempts++;
                throw Failure;
            }
            var read = _source.Read(buffer);
            BytesRead += read;
            return read;
        }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override long Seek(long offset, SeekOrigin origin) => _source.Seek(offset, origin);
        public override void Flush() => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing && DisposeCount == 0)
            {
                DisposeCount++;
                _source.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>Removes only this test's bounded directory after actual owners have retired.</summary>
    public void Dispose() => TestDirectoryCleanup.Delete(_directory, _outputRoot, "retained-mobile-command-");
}
