using System.IO.Compression;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.Video;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>Exercises nested JAR admission through real member streams and existing retryable snapshot ownership.</summary>
public sealed class NestedJarCapturedInputTests
{
    private static readonly byte[] Payload = [7, 19, 31, 43, 55];

    /// <summary>The registered JAR parent supplies exact nested members and remains independently owned.</summary>
    [Fact]
    public void RealJarParentKeepsListingAndMemberBytesAfterRetirement()
    {
        var package = JarArchiveTests.Package(("audio/clip.bin", Payload));
        using var parent = ArchiveFileSystem.TryOpen(
            JarArchiveTests.Package(("folder/child.jar", package)), "outer.jar", "missing/outer.jar");
        Assert.NotNull(parent);
        var entry = Assert.Single(parent.Entries, candidate => candidate.FullName == "folder/child.jar");
#pragma warning disable xUnit1051 // This case deliberately verifies the retained public one-argument compatibility API.
        using var child = parent.TryOpenNested(entry);
#pragma warning restore xUnit1051
        Assert.NotNull(child);
        Assert.Same(parent, child.Parent);
        Assert.Equal(parent.NestingDepth + 1, child.NestingDepth);
        Assert.Equal(parent.ContainerPath, child.ContainerPath);
        Assert.Equal($"{parent.DisplayPath}::{entry.FullName}", child.DisplayPath);
        parent.Dispose();

        var member = child.FindByPath("audio/clip.bin");
        Assert.NotNull(member);
        Assert.Equal(Payload, child.ReadEntry(member));
        using var cursor = child.OpenRead(member, TestContext.Current.CancellationToken);
        child.Dispose();
        var actual = new byte[Payload.Length];
        cursor.ReadExactly(actual);
        Assert.Equal(Payload, actual);
        Assert.Equal(-1, cursor.ReadByte());
    }

    /// <summary>Duplicate names cannot replace the selected occurrence or leave the child aliasing mutable parent bytes.</summary>
    [Fact]
    public void ExactOccurrenceStreamsOnceAndCapturesIndependentBytes()
    {
        var package = JarArchiveTests.Package(("asset.bin", Payload));
        var first = Entry(package.Length);
        var selected = Entry(package.Length);
        selected.Offset = 1;
        using var input = new ObservedInput(package);
        using var parent = new StreamingParent([first, selected], candidate =>
        {
            Assert.Same(selected, candidate);
            return input;
        });

        using var child = parent.TryOpenNested(selected, TestContext.Current.CancellationToken);

        Assert.NotNull(child);
        Assert.Equal(1, parent.OpenCalls);
        Assert.Equal(package.Length, input.BytesRead);
        Assert.InRange(input.MaximumRequest, 1, 64 * 1024);
        Assert.Equal(1, input.ReleaseAttempts);
        Assert.False(parent.WasDisposed);
        package.AsSpan().Clear();
        parent.Dispose();
        Assert.Equal(Payload, child.ReadEntry(child.FindByPath("asset.bin")!));
    }

    /// <summary>Original JAR manifest, path, collision and central-directory rejection remain null after complete admission.</summary>
    /// <param name="kind">The independently malformed package layout.</param>
    [Theory]
    [InlineData("manifest")]
    [InlineData("path")]
    [InlineData("collision")]
    [InlineData("truncated")]
    public void MalformedPackageRejectsAfterCompleteCapture(string kind)
    {
        var package = RejectedPackage(kind);
        Assert.False(JarArchive.IsJar(package));
        using var input = new ObservedInput(package);
        var entry = Entry(package.Length);
        using var parent = new StreamingParent([entry], _ => input);

        Assert.Null(parent.TryOpenNested(entry, TestContext.Current.CancellationToken));

        Assert.Equal(package.Length, input.BytesRead);
        Assert.Equal(1, input.ReleaseAttempts);
        Assert.False(input.CanRead);
        Assert.False(parent.WasDisposed);
    }

    /// <summary>Complete-source errors precede parsing, and secondary close failure retains the original exception for retry.</summary>
    /// <param name="failClose">Whether the source also refuses its first retirement attempt.</param>
    /// <returns>The explicit retirement retry when failure owns pending input.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SourceReadFailureRetiresOrRetainsItsExactOwner(bool failClose)
    {
        var failure = new IOException("Original unreadable nested JAR tail.");
        using var input = new ObservedInput(new byte[1024])
        {
            ReadFailure = failure, FailureOffset = 37, CloseFailures = failClose ? 1 : 0
        };
        var entry = Entry(1024);
        using var parent = new StreamingParent([entry], _ => input);
        try
        {
            if (failClose)
            {
                Assert.Same(failure, Assert.Throws<IOException>(() => parent.TryOpenNested(entry, TestContext.Current.CancellationToken)));
                Assert.Same(input.CloseFailure, failure.Data["JarArchiveFileSystem.NestedCleanupFailure"]);
                Assert.True(input.CanRead);
            }
            else
            {
                Assert.Null(parent.TryOpenNested(entry, TestContext.Current.CancellationToken));
                Assert.False(input.CanRead);
            }
            Assert.Equal(1, input.ReleaseAttempts);
            Assert.InRange(input.BytesRead, 37, 53);
            Assert.False(parent.WasDisposed);
        }
        finally
        {
            if (failClose)
            {
                await RetireFailureAsync(failure);
            }
        }
        Assert.Equal(failClose ? 2 : 1, input.ReleaseAttempts);
        Assert.False(input.CanRead);
    }

    /// <summary>A fully captured package cannot publish a child until the original cursor retires successfully.</summary>
    /// <returns>The explicit retry of the retained capture and source owner.</returns>
    [Fact]
    public async Task CompletedCaptureWithFailedSourceCloseRemainsRetryable()
    {
        var package = JarArchiveTests.Package(("asset.bin", Payload));
        using var input = new ObservedInput(package) { CloseFailures = 1 };
        var entry = Entry(package.Length);
        using var parent = new StreamingParent([entry], _ => input);
        var error = Assert.Throws<IOException>(() => parent.TryOpenNested(entry, TestContext.Current.CancellationToken));
        try
        {
            Assert.Same(input.CloseFailure, error);
            Assert.Equal(package.Length, input.BytesRead);
            Assert.Equal(1, input.ReleaseAttempts);
            Assert.True(input.CanRead);
            Assert.False(parent.WasDisposed);
        }
        finally
        {
            await RetireFailureAsync(error);
        }
        Assert.Equal(2, input.ReleaseAttempts);
        Assert.False(input.CanRead);
    }

    /// <summary>Cancellation raised by the original source is never normalized into an unsupported JAR result.</summary>
    [Fact]
    public void SourceCancellationPropagatesUnchangedAndRetiresCursor()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.Cancel();
        var failure = new OperationCanceledException(cancellation.Token);
        using var input = new ObservedInput(new byte[1024]) { ReadFailure = failure, FailureOffset = 37 };
        var entry = Entry(1024);
        using var parent = new StreamingParent([entry], _ => input);

        Assert.Same(failure, Assert.Throws<OperationCanceledException>(() => parent.TryOpenNested(entry, TestContext.Current.CancellationToken)));

        Assert.Equal(1, input.ReleaseAttempts);
        Assert.False(input.CanRead);
        Assert.False(parent.WasDisposed);
    }

    /// <summary>A canceled explicit admission token prevents either public route from opening the original occurrence.</summary>
    /// <param name="throughBackend">Uses the compatibility backend instead of the filesystem overload.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreCanceledAdmissionNeverOpensTheSource(bool throughBackend)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.Cancel();
        var entry = Entry(17);
        using var parent = new StreamingParent([entry], _ => throw new InvalidOperationException("Unexpected open."));
        var backend = ArchiveAssetBackend.TryBorrowLegacy(parent);
        Assert.NotNull(backend);

        var failure = Assert.Throws<OperationCanceledException>(() =>
        {
            if (throughBackend)
            {
                backend.TryOpenNested(entry, cancellation.Token);
            }
            else
            {
                ((IArchiveFileSystem)parent).TryOpenNested(entry, cancellation.Token);
            }
        });

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(0, parent.OpenCalls);
        Assert.False(parent.WasDisposed);
    }

    /// <summary>Cancellation during the final source close prevents publishing the already captured package.</summary>
    [Fact]
    public void CancellationDuringOriginalClosePreventsPublication()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var package = JarArchiveTests.Package(("asset.bin", Payload));
        using var input = new ObservedInput(package) { AfterClose = cancellation.Cancel };
        var entry = Entry(package.Length);
        using var parent = new StreamingParent([entry], _ => input);

        var failure = Assert.Throws<OperationCanceledException>(() => parent.TryOpenNested(entry, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(package.Length, input.BytesRead);
        Assert.Equal(1, input.ReleaseAttempts);
        Assert.False(input.CanRead);
        Assert.False(parent.WasDisposed);
    }

    /// <summary>Nesting and extension gates run before the parent opens or materializes any entry.</summary>
    /// <param name="name">The original entry name.</param>
    /// <param name="depth">The parent's current nesting depth.</param>
    [Theory]
    [InlineData("child.jar", ArchiveFileSystem.MaxNestingDepth)]
    [InlineData("child.bin", 0)]
    public void ExistingAdmissionGatesDoNotOpenSources(string name, int depth)
    {
        var entry = Entry(17);
        entry.Name = name;
        using var parent = new StreamingParent([entry], _ => throw new InvalidOperationException("Unexpected open."), depth);
        Assert.Null(parent.TryOpenNested(entry, TestContext.Current.CancellationToken));
        Assert.Equal(0, parent.OpenCalls);
    }

    /// <summary>QZip STORE cannot bypass the original declared array-size gate with a smaller actual stored extent.</summary>
    /// <returns>The asynchronous creation of the tiny stored package.</returns>
    [Fact]
    public async Task StoredJarPreservesDeclaredEntrySizeLimit()
    {
        using var directory = new VideoConversionTestDirectory();
        var path = Path.Combine(directory.Path, "stored.zip");
        var package = JarArchiveTests.Package(("asset.bin", Payload));
        await File.WriteAllBytesAsync(path, package, TestContext.Current.CancellationToken);
        var entry = Entry((long)int.MaxValue + 1);
        entry.CompressedSize = package.Length;
        using var parent = new FileArchiveFileSystem(path, ArchiveAssetType.Zip, [entry], null);
        Assert.Throws<InvalidDataException>(() => parent.ReadEntry(entry));
        Assert.Null(parent.TryOpenNested(entry, TestContext.Current.CancellationToken));
    }

    /// <summary>Synchronous admission and disposal complete even when the caller's context never pumps posted continuations.</summary>
    /// <returns>A bounded wait for both ownership operations on the isolated context thread.</returns>
    [Fact]
    public async Task SynchronousOwnershipDoesNotRequireCallerContextPumping()
    {
        var completion = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var package = JarArchiveTests.Package(("asset.bin", Payload));
        var worker = new Thread(() =>
        {
            var context = new NonPumpingContext();
            SynchronizationContext.SetSynchronizationContext(context);
            try
            {
                using var input = new ObservedInput(package);
                var entry = Entry(package.Length);
                using var parent = new StreamingParent([entry], _ => input);
                using (var child = parent.TryOpenNested(entry))
                {
                    Assert.NotNull(child);
                    Assert.Equal(Payload, child.ReadEntry(child.FindByPath("asset.bin")!));
                }
                completion.SetResult(context.Posts);
            }
            catch (Exception error)
            {
                completion.SetException(error);
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(null);
            }
        }) { IsBackground = true };
        worker.UnsafeStart();
        Assert.Equal(0, await completion.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
    }

    /// <summary>Creates an original descriptor without resolving its name through a parent index.</summary>
    /// <param name="size">The parent's declared entry size.</param>
    /// <returns>A nested JAR occurrence with a stable directory-qualified name.</returns>
    private static ArchiveEntry Entry(long size) => new() { Name = "child.jar", Directory = "packages", Size = size };

    /// <summary>Builds only the malformed central-directory cases relevant to unchanged JAR admission.</summary>
    /// <param name="kind">The manifest, path, collision or truncated layout.</param>
    /// <returns>The complete independently constructed package bytes.</returns>
    private static byte[] RejectedPackage(string kind)
    {
        if (kind == "manifest")
        {
            using var bytes = new MemoryStream();
            using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
            {
                using var member = zip.CreateEntry("asset.bin").Open();
                member.Write(Payload);
            }
            return bytes.ToArray();
        }
        return kind switch
        {
            "path" => JarArchiveTests.Package(("../asset.bin", Payload)),
            "collision" => JarArchiveTests.Package(("asset.bin", Payload), ("ASSET.BIN", Payload)),
            "truncated" => JarArchiveTests.Package(("asset.bin", Payload))[..^10],
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
    }

    /// <summary>Retries the exact existing owner retained on a failed source or preparation boundary.</summary>
    /// <param name="failure">The original exception carrying the ordered retirement marker.</param>
    /// <returns>Completion of one explicit cleanup retry.</returns>
    private static async Task RetireFailureAsync(Exception failure)
    {
        var owner = Assert.IsAssignableFrom<IAsyncDisposable>(failure.Data[StreamingMediaProcess.RetirementDataKey]);
        await owner.DisposeAsync();
    }

    /// <summary>Supplies original occurrences through streams while rejecting the former whole-array path.</summary>
    /// <param name="entries">The original descriptors, including any repeated names.</param>
    /// <param name="open">The original occurrence's cursor factory.</param>
    /// <param name="depth">The parent's existing nesting depth.</param>
    internal sealed class StreamingParent(IReadOnlyList<ArchiveEntry> entries, Func<ArchiveEntry, Stream> open, int depth = 0)
        : ArchiveFileSystemBase("outer.pre", "missing/outer.pre", ArchiveAssetType.Pre, depth, entries, null)
    {
        internal int OpenCalls { get; private set; }
        internal bool WasDisposed { get; private set; }
        internal CancellationToken LastOpenToken { get; private set; }

        /// <inheritdoc />
        public override byte[] ReadEntry(ArchiveEntry entry)
            => throw new InvalidOperationException("Nested JAR admission materialized the parent entry.");

        /// <inheritdoc />
        public override Stream OpenRead(ArchiveEntry entry, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.Contains(entry, Entries);
            OpenCalls++;
            LastOpenToken = cancellationToken;
            return open(entry);
        }

        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
            WasDisposed = true;
            base.Dispose(disposing);
        }
    }

    /// <summary>Provides fragmented seekable reads and observable, optionally failed original-cursor retirement.</summary>
    /// <param name="bytes">The tiny borrowed package bytes.</param>
    internal sealed class ObservedInput(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        private readonly byte[] _readBuffer = new byte[17];

        internal long BytesRead { get; private set; }
        internal int MaximumRequest { get; private set; }
        internal int ReleaseAttempts { get; private set; }
        internal int CloseFailures { get; set; }
        internal Exception? ReadFailure { get; init; }
        internal int FailureOffset { get; init; }
        internal IOException CloseFailure { get; } = new("Original nested JAR cursor refused retirement.");
        internal Action? AfterRead { get; init; }
        internal Action? AfterClose { get; init; }

        /// <inheritdoc />
        public override int Read(Span<byte> buffer)
        {
            MaximumRequest = Math.Max(MaximumRequest, buffer.Length);
            if (ReadFailure is not null && Position >= FailureOffset)
            {
                throw ReadFailure;
            }
            var count = base.Read(_readBuffer, 0, Math.Min(_readBuffer.Length, buffer.Length));
            _readBuffer.AsSpan(0, count).CopyTo(buffer);
            BytesRead += count;
            AfterRead?.Invoke();
            return count;
        }

        /// <inheritdoc />
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ReleaseAttempts++;
                if (CloseFailures > 0)
                {
                    CloseFailures--;
                    throw CloseFailure;
                }
            }
            base.Dispose(disposing);
            if (disposing)
            {
                AfterClose?.Invoke();
            }
        }
    }

    /// <summary>Records posted work without pumping it, exposing synchronous waits that capture the caller's context.</summary>
    private sealed class NonPumpingContext : SynchronizationContext
    {
        private int _posts;
        internal int Posts => _posts;

        /// <inheritdoc />
        public override void Post(SendOrPostCallback d, object? state) => Interlocked.Increment(ref _posts);
    }
}
