using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Nds;
using NeversoftMultitool.Tests.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Nds;

/// <summary>Checks bounded SDAT capture, original publication counters and extraction cancellation boundaries.</summary>
public sealed class SdatStreamingExtractionTests
{
    /// <summary>A stable 40 MiB snapshot closes its original before outputs and copies exact opaque bytes with fixed workspace.</summary>
    [Fact]
    public async Task OwningFortyMiBCaptureUsesBoundedMemoryAndRetiresOriginalBeforeOutputs()
    {
        using var directory = new AudioConversionTestDirectory();
        using (var warm = new MemoryStream(SdatRetainedFixture.Create([[1]]).Bytes, false))
        {
            SdatArchive.ExtractFiles(warm, Path.Combine(directory.Path, "warm"), token: TestContext.Current.CancellationToken);
        }
        const int payloadLength = 40 * 1024 * 1024;
        var (prefix, length) = SdatRetainedFixture.Opaque(payloadLength);
        using var input = new SdatObservedStream(new SdatSparseStream(prefix, length));
        input.Position = 13;
        await using var preparation = new ArchiveSnapshotPreparation(input, "SDAT");
        var output = Path.Combine(directory.Path, "output");
        var callbacks = new List<(int, int)>();
        var before = GC.GetAllocatedBytesForCurrentThread();

        SdatArchive.ExtractFiles(preparation, output, (current, total) =>
        {
            Assert.True(input.Closed);
            Assert.Equal(1, input.DisposeAttempts);
            callbacks.Add((current, total));
        }, TestContext.Current.CancellationToken);

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 4 * 1024 * 1024, $"Sparse SDAT capture/extraction allocated {allocated} managed bytes.");
        Assert.Equal(new[] { (1, 1) }, callbacks);
        Assert.Equal(length, input.FurthestRead);
        Assert.Equal(length, input.BytesRead);
        Assert.InRange(input.MaximumRequestedBytes, 1, 64 * 1024);
        using var result = File.OpenRead(Path.Combine(output, "file", "file_0000.bin"));
        Assert.Equal(payloadLength, result.Length);
        var buffer = new byte[64 * 1024];
        long inspected = 0;
        int count;
        while ((count = await result.ReadAsync(buffer, TestContext.Current.CancellationToken)) > 0)
        {
            Assert.Equal(-1, buffer.AsSpan(0, count).IndexOfAnyExcept((byte)0x5A));
            inspected += count;
        }
        Assert.Equal(payloadLength, inspected);
    }

    /// <summary>Initial cancellation precedes source reads, physical path admission and root creation.</summary>
    [Fact]
    public void InitialCancellationReadsNothingAndKeepsExactToken()
    {
        using var directory = new AudioConversionTestDirectory();
        using var input = new SdatObservedStream(new MemoryStream(new byte[64], false));
        input.Position = 5;
        var output = Path.Combine(directory.Path, "output");
        var token = new CancellationToken(true);

        var borrowed = Assert.Throws<OperationCanceledException>(() => SdatArchive.ExtractFiles(input, output, token: token));
        var physical = Assert.Throws<OperationCanceledException>(() => SdatArchive.ExtractFiles((string)null!, output, token: token));

        Assert.Equal(token, borrowed.CancellationToken);
        Assert.Equal(token, physical.CancellationToken);
        Assert.Equal(0, input.BytesRead);
        Assert.Equal(5, input.Position);
        Assert.False(input.Closed);
        Assert.False(Directory.Exists(output));
    }

    /// <summary>Cancellation during full admission preserves parser-first errors and the legacy valid-input empty root.</summary>
    /// <param name="malformed">Whether the completely read input has a bad header.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancellationDuringAdmissionKeepsGrammarAndRootOrdering(bool malformed)
    {
        using var directory = new AudioConversionTestDirectory();
        var fixture = SdatRetainedFixture.Create(["STRM"u8.ToArray()]);
        if (malformed)
        {
            fixture.Bytes[0] = (byte)'X';
        }
        using var cancellation = new CancellationTokenSource();
        using var input = new SdatObservedStream(new MemoryStream(fixture.Bytes, false)) { AfterRead = cancellation.Cancel };
        input.Position = 3;
        var output = Path.Combine(directory.Path, "output");
        var callbacks = 0;

        if (malformed)
        {
            var actual = Assert.Throws<InvalidDataException>(() => SdatArchive.ExtractFiles(input, output,
                (_, _) => callbacks++, cancellation.Token));
            Assert.Equal("Not a Nitro SDAT sound archive.", actual.Message);
        }
        else
        {
            var actual = Assert.Throws<OperationCanceledException>(() => SdatArchive.ExtractFiles(input, output,
                (_, _) => callbacks++, cancellation.Token));
            Assert.Equal(cancellation.Token, actual.CancellationToken);
            Assert.Empty(Directory.GetFileSystemEntries(output));
        }
        Assert.Equal(!malformed, Directory.Exists(output));
        Assert.Equal(fixture.Bytes.Length, input.FurthestRead);
        Assert.Equal(3, input.Position);
        Assert.Equal(0, callbacks);
        Assert.False(input.Closed);
    }

    /// <summary>Completed writes and observer counts survive cancellation or callback failure; final cancellation has no postcheck.</summary>
    /// <param name="boundary">The selected original observer boundary.</param>
    [Theory]
    [InlineData("cancel")]
    [InlineData("callback")]
    [InlineData("final")]
    public void ObserverBoundariesPreserveCompletedAndPriorLaterOutputs(string boundary)
    {
        using var directory = new AudioConversionTestDirectory();
        var output = Path.Combine(directory.Path, "output");
        var root = Directory.CreateDirectory(Path.Combine(output, "strm")).FullName;
        byte[] first = "STRM-first"u8.ToArray();
        byte[] second = "STRM-second"u8.ToArray();
        byte[] previous = [90, 91, 92];
        File.WriteAllBytes(Path.Combine(root, "first.strm"), [99]);
        File.WriteAllBytes(Path.Combine(root, "second.strm"), previous);
        var fixture = SdatRetainedFixture.Create([first, second], [(7, 0, "first"), (7, 1, "second")]);
        using var input = new SdatObservedStream(new MemoryStream(fixture.Bytes, false));
        input.Position = 7;
        using var cancellation = new CancellationTokenSource();
        var failure = new IOException("SDAT completed-member callback failed.");
        var progress = new List<(int, int)>();
        void Observe(int current, int total)
        {
            progress.Add((current, total));
            Assert.Equal(current == 1 ? first : second,
                File.ReadAllBytes(Path.Combine(root, current == 1 ? "first.strm" : "second.strm")));
            if (boundary == "callback")
            {
                throw failure;
            }
            if (boundary == "cancel" || current == 2)
            {
                cancellation.Cancel();
            }
        }

        if (boundary == "callback")
        {
            Assert.Same(failure, Assert.Throws<IOException>(() => SdatArchive.ExtractFiles(input, output, Observe, cancellation.Token)));
        }
        else if (boundary == "cancel")
        {
            var actual = Assert.Throws<OperationCanceledException>(() => SdatArchive.ExtractFiles(input, output, Observe, cancellation.Token));
            Assert.Equal(cancellation.Token, actual.CancellationToken);
        }
        else
        {
            SdatArchive.ExtractFiles(input, output, Observe, cancellation.Token);
        }
        Assert.Equal(boundary == "final" ? new[] { (1, 2), (2, 2) } : new[] { (1, 2) }, progress);
        Assert.Equal(first, File.ReadAllBytes(Path.Combine(root, "first.strm")));
        Assert.Equal(boundary == "final" ? second : previous, File.ReadAllBytes(Path.Combine(root, "second.strm")));
        Assert.Equal(7, input.Position);
        Assert.False(input.Closed);
    }

    /// <summary>A later escaping name is rejected only after the root and earlier member have been published.</summary>
    [Fact]
    public void LaterUnsafeNamePreservesEarlierMemberAndDirectories()
    {
        using var directory = new AudioConversionTestDirectory();
        var first = "STRM-first"u8.ToArray();
        var fixture = SdatRetainedFixture.Create([first, "STRM-second"u8.ToArray()],
            [(7, 0, "first"), (7, 1, "../../escape")]);
        using var input = new SdatObservedStream(new MemoryStream(fixture.Bytes, false));
        var output = Path.Combine(directory.Path, "output");
        var progress = new List<(int, int)>();

        Assert.Throws<InvalidDataException>(() => SdatArchive.ExtractFiles(input, output,
            (current, total) => progress.Add((current, total)), TestContext.Current.CancellationToken));

        Assert.Equal(new[] { (1, 2) }, progress);
        Assert.Equal(first, File.ReadAllBytes(Path.Combine(output, "strm", "first.strm")));
        Assert.Single(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
        Assert.False(File.Exists(Path.Combine(directory.Path, "escape.strm")));
        Assert.False(input.Closed);
    }

    /// <summary>Physical alias overwrites and callback path replacement both retain the complete original for later members.</summary>
    /// <param name="alias">Whether the first destination is the original archive path.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PhysicalCaptureKeepsOriginalBytesAcrossAliasOrPathReplacement(bool alias)
    {
        using var directory = new AudioConversionTestDirectory();
        var output = Path.Combine(directory.Path, "output");
        var root = Directory.CreateDirectory(Path.Combine(output, "strm")).FullName;
        var path = alias ? Path.Combine(root, "source.strm") : Path.Combine(directory.Path, "source.sdat");
        byte[] first = "STRM-original"u8.ToArray();
        byte[] second = "SWAV-original"u8.ToArray();
        var fixture = SdatRetainedFixture.Create([first, second], [(7, 0, "source"), (3, 1, "later")]);
        var replacement = SdatRetainedFixture.Create(["STRM-replacement"u8.ToArray()], [(7, 0, "changed")]).Bytes;
        File.WriteAllBytes(path, fixture.Bytes);
        var progress = new List<(int, int)>();

        SdatArchive.ExtractFiles(path, output, (current, total) =>
        {
            progress.Add((current, total));
            if (current == 1 && !alias)
            {
                File.Move(path, Path.Combine(directory.Path, "original.sdat"));
                File.WriteAllBytes(path, replacement);
            }
        }, TestContext.Current.CancellationToken);

        Assert.Equal(new[] { (1, 2), (2, 2) }, progress);
        Assert.Equal(first, File.ReadAllBytes(Path.Combine(root, "source.strm")));
        Assert.Equal(second, File.ReadAllBytes(Path.Combine(output, "wave", "later.swav")));
        Assert.Equal(alias ? first : replacement, File.ReadAllBytes(path));
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    /// <summary>Owning preparation preserves original I/O precedence, retires its source and creates no malformed output root.</summary>
    /// <param name="failTail">Whether the original admission fails before the malformed header is inspected.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OwningPreparationFailsBeforeOutputsAndRetiresSource(bool failTail)
    {
        using var directory = new AudioConversionTestDirectory();
        var (prefix, length) = SdatRetainedFixture.Opaque(1000);
        prefix[0] = (byte)'X';
        var failure = new IOException("Original owned SDAT tail failed.");
        using var input = new SdatObservedStream(new SdatSparseStream(prefix, length))
        {
            ReadFailure = failTail ? failure : null,
            FailureOffset = 900
        };
        var preparation = new ArchiveSnapshotPreparation(input, "SDAT");
        var output = Path.Combine(directory.Path, "output");
        var callbacks = 0;

        var actual = Record.Exception(() => ArchiveSnapshotPreparation.RunOwned(preparation, () =>
        {
            SdatArchive.ExtractFiles(preparation, output, (_, _) => callbacks++, TestContext.Current.CancellationToken);
            return true;
        }, "SdatTest.SourceCleanupFailure"));

        Assert.NotNull(actual);
        if (failTail)
        {
            Assert.Same(failure, actual);
        }
        else
        {
            Assert.IsType<InvalidDataException>(actual);
            Assert.Equal("Not a Nitro SDAT sound archive.", actual.Message);
        }
        Assert.True(input.Closed);
        Assert.Equal(1, input.DisposeAttempts);
        Assert.Equal(0, callbacks);
        Assert.False(Directory.Exists(output));
    }
}
