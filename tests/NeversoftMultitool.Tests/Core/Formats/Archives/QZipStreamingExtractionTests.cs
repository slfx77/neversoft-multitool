using System.IO.Compression;
using System.Text;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Checks bounded ZIP extraction against the original declared-length, publication and ownership behavior.</summary>
public sealed class QZipStreamingExtractionTests : IDisposable
{
    private readonly string _outputRoot;
    private readonly string _directory;

    /// <summary>Creates only this test's bounded synthetic directory under the repository's TestOutput root.</summary>
    public QZipStreamingExtractionTests()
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
        _directory = Path.Combine(_outputRoot, "qzip-streaming-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    /// <summary>Large STORE and DEFLATE entries use short bounded reads and cannot consume an adjacent entry.</summary>
    /// <param name="compressed">Whether the first payload passes through the DEFLATE decoder.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BoundedShortReadsRetainExactPayloadAndBorrowedInput(bool compressed)
    {
        var payload = new byte[200_003];
        new Random(17).NextBytes(payload);
        byte[] neighbor = [0x41, 0x42, 0x43];
        var encoded = compressed ? Deflate(payload) : payload;
        var archive = Archive(("payload.bin", encoded, payload.Length, compressed),
            ("neighbor.bin", neighbor, neighbor.Length, false));
        var payloadStart = 30 + Encoding.UTF8.GetByteCount("payload.bin");
        using var source = new QZipExtractionReadProbe(archive)
        {
            ProtectedRange = (payloadStart, payloadStart + encoded.Length)
        };
        var progress = new List<(int Current, int Total)>();
        QZipArchive.ExtractFiles(source, "fixture.zip", _directory,
            (current, total) => progress.Add((current, total)), TestContext.Current.CancellationToken);
        Assert.Equal(payload, File.ReadAllBytes(Output("payload.bin")));
        Assert.Equal(neighbor, File.ReadAllBytes(Output("neighbor.bin")));
        Assert.Collection(progress,
            first => Assert.Equal((1, 2), first),
            second => Assert.Equal((2, 2), second));
        Assert.InRange(source.MaximumRead, 1, 64 * 1024);
        Assert.False(source.WasDisposed);
        Assert.Equal(archive, source.ToArray());
    }

    /// <summary>STORE ignores decoded size while DEFLATE retains prefix truncation and zero-size invalid-payload acceptance.</summary>
    [Fact]
    public void DeclaredLengthPoliciesMatchLegacyExtraction()
    {
        byte[] payload = [10, 20, 30, 40, 50];
        using var source = new QZipExtractionReadProbe(Archive(
            ("stored.bin", payload, 1, false),
            ("prefix.bin", Deflate(payload), 2, true),
            ("empty.bin", [255, 255, 255], 0, true)));
        QZipArchive.ExtractFiles(source, "fixture.zip", _directory, token: TestContext.Current.CancellationToken);
        Assert.Equal(payload, File.ReadAllBytes(Output("stored.bin")));
        Assert.Equal(payload[..2], File.ReadAllBytes(Output("prefix.bin")));
        Assert.Empty(File.ReadAllBytes(Output("empty.bin")));
        Assert.False(source.WasDisposed);
    }

    /// <summary>A failed decoded length retains earlier outputs, a previous destination and the original completed count.</summary>
    [Fact]
    public void ShortDecodedEntryKeepsPriorOutputAndExistingDestination()
    {
        byte[] first = [1, 2, 3];
        byte[] sentinel = [9, 8, 7, 6];
        Directory.CreateDirectory(Path.GetDirectoryName(Output("second.bin"))!);
        File.WriteAllBytes(Output("second.bin"), sentinel);
        using var source = new QZipExtractionReadProbe(Archive(
            ("first.bin", first, first.Length, false), ("second.bin", Deflate(first), first.Length + 1, true)));
        var callbacks = 0;
        Assert.Throws<EndOfStreamException>(() => QZipArchive.ExtractFiles(source, "fixture.zip", _directory,
            (_, _) => callbacks++, TestContext.Current.CancellationToken));
        Assert.Equal(1, callbacks);
        Assert.Equal(first, File.ReadAllBytes(Output("first.bin")));
        Assert.Equal(sentinel, File.ReadAllBytes(Output("second.bin")));
        Assert.Equal(2, Directory.GetFiles(_directory, "*", SearchOption.AllDirectories).Length);
        Assert.False(source.WasDisposed);
    }

    /// <summary>Unused encoded tail bytes remain required even after the requested decoded prefix is complete.</summary>
    /// <param name="decodedLength">The declared decoded prefix, including the legacy zero-length case.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void CompressedTailReadFailurePreventsPrefixPublication(int decodedLength)
    {
        byte[] payload = [10, 20, 30, 40, 50];
        byte[] sentinel = [9, 8, 7];
        var compressed = Deflate(payload);
        var encoded = new byte[compressed.Length + 100_000];
        compressed.CopyTo(encoded, 0);
        const string name = "prefix.bin";
        var payloadStart = 30 + Encoding.UTF8.GetByteCount(name);
        Directory.CreateDirectory(Path.GetDirectoryName(Output(name))!);
        File.WriteAllBytes(Output(name), sentinel);
        using var source = new QZipExtractionReadProbe(Archive((name, encoded, decodedLength, true)))
        {
            FailureOffset = payloadStart + 50_000
        };
        var callbacks = 0;

        var error = Assert.Throws<IOException>(() => QZipArchive.ExtractFiles(source, "fixture.zip", _directory,
            (_, _) => callbacks++, TestContext.Current.CancellationToken));

        Assert.Same(source.Failure, error);
        Assert.Equal(0, callbacks);
        Assert.Equal(sentinel, File.ReadAllBytes(Output(name)));
        Assert.Single(Directory.GetFiles(_directory, "*", SearchOption.AllDirectories));
        Assert.False(source.WasDisposed);
    }

    /// <summary>Each repeated name is published before its callback and the last local-header occurrence wins.</summary>
    [Fact]
    public void DuplicateNamesKeepPublicationOrder()
    {
        byte[] first = [1, 2];
        byte[] second = [3, 4, 5];
        using var source = new QZipExtractionReadProbe(Archive(
            ("same.bin", first, first.Length, false), ("same.bin", Deflate(second), second.Length, true)));
        var observed = new List<byte[]>();
        QZipArchive.ExtractFiles(source, "fixture.zip", _directory,
            (_, _) => observed.Add(File.ReadAllBytes(Output("same.bin"))), TestContext.Current.CancellationToken);
        Assert.Equal(2, observed.Count);
        Assert.Equal(first, observed[0]);
        Assert.Equal(second, observed[1]);
        Assert.Equal(second, File.ReadAllBytes(Output("same.bin")));
        Assert.Single(Directory.GetFiles(_directory, "*", SearchOption.AllDirectories));
    }

    /// <summary>Cancellation during payload I/O or progress stops only the next entry, retaining final-entry success.</summary>
    /// <param name="hasNextEntry">Whether another local-header occurrence follows the admitted entry.</param>
    /// <param name="duringRead">Whether cancellation arrives during payload I/O instead of its completed callback.</param>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void CancellationRetainsEntryBoundary(bool hasNextEntry, bool duringRead)
    {
        byte[] first = [1, 2, 3];
        var records = new List<(string, byte[], int, bool)> { ("first.bin", first, first.Length, false) };
        if (hasNextEntry)
        {
            records.Add(("second.bin", first, first.Length, false));
        }
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var payloadStart = 30 + Encoding.UTF8.GetByteCount("first.bin");
        using var source = new QZipExtractionReadProbe(Archive([.. records]))
        {
            AfterRead = (position, _) =>
            {
                if (duringRead && position >= payloadStart && position < payloadStart + first.Length)
                {
                    cancellation.Cancel();
                }
            }
        };
        var callbacks = 0;
        void Extract() => QZipArchive.ExtractFiles(source, "fixture.zip", _directory, (_, _) =>
        {
            callbacks++;
            if (!duringRead)
            {
                cancellation.Cancel();
            }
        }, cancellation.Token);
        if (hasNextEntry)
        {
            var failure = Assert.Throws<OperationCanceledException>(Extract);
            Assert.Equal(cancellation.Token, failure.CancellationToken);
        }
        else
        {
            Extract();
        }
        Assert.Equal(1, callbacks);
        Assert.Equal(first, File.ReadAllBytes(Output("first.bin")));
        Assert.False(File.Exists(Output("second.bin")));
        Assert.False(source.WasDisposed);
    }

    /// <summary>A source read failure is reported unchanged after partial staging, without publishing or disposing borrowed input.</summary>
    [Fact]
    public void SourceReadFailureKeepsOriginalExceptionAndCleansStage()
    {
        var payload = new byte[200_003];
        using var source = new QZipExtractionReadProbe(Archive(("payload.bin", payload, payload.Length, false)))
        {
            FailureOffset = 100_000
        };
        var error = Assert.Throws<IOException>(() => QZipArchive.ExtractFiles(source, "fixture.zip", _directory,
            token: TestContext.Current.CancellationToken));
        Assert.Same(source.Failure, error);
        Assert.False(source.WasDisposed);
        Assert.Empty(Directory.GetFiles(_directory, "*", SearchOption.AllDirectories));
    }

    /// <summary>The public route retains its original file through progress and retires it even when the observer throws.</summary>
    [Fact]
    public void OriginalFileIsRetainedThroughObserverAndClosedAfterFailure()
    {
        byte[] payload = [5, 6, 7];
        var input = Path.Combine(_directory, "fixture.zip");
        File.WriteAllBytes(input, Archive(("payload.bin", payload, payload.Length, false)));
        var failure = new InvalidOperationException("observer failure");
        var actual = Assert.Throws<InvalidOperationException>(() => QZipArchive.ExtractFiles(input, _directory,
            (_, _) =>
            {
                Assert.Throws<IOException>(() =>
                {
                    using var exclusive = File.Open(input, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                });
                throw failure;
            }, TestContext.Current.CancellationToken));
        Assert.Same(failure, actual);
        Assert.Equal(payload, File.ReadAllBytes(Output("payload.bin")));
        using var reopened = File.Open(input, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.True(reopened.Length > payload.Length);
    }

    /// <summary>Returns the established output location for the synthetic fixture's entry.</summary>
    /// <param name="name">The already controlled synthetic entry name.</param>
    /// <returns>The exact expected extraction path.</returns>
    private string Output(string name) => Path.Combine(_directory, "fixture", name);

    /// <summary>Builds independent local headers without a central directory, as required by the QTex source format.</summary>
    /// <param name="entries">The encoded payloads and independently chosen declared decoded sizes.</param>
    /// <returns>A complete small synthetic archive.</returns>
    private static byte[] Archive(params (string Name, byte[] Encoded, int Size, bool Deflate)[] entries)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            foreach (var entry in entries)
            {
                var name = Encoding.UTF8.GetBytes(entry.Name);
                writer.Write(0x04034B50u);
                writer.Write((ushort)20);
                writer.Write((ushort)0);
                writer.Write((ushort)(entry.Deflate ? 8 : 0));
                writer.Write((ushort)0);
                writer.Write((ushort)0);
                writer.Write(0u);
                writer.Write((uint)entry.Encoded.Length);
                writer.Write((uint)entry.Size);
                writer.Write((ushort)name.Length);
                writer.Write((ushort)0);
                writer.Write(name);
                writer.Write(entry.Encoded);
            }
        }
        return stream.ToArray();
    }

    /// <summary>Produces a raw DEFLATE block independently from the production archive parser.</summary>
    /// <param name="payload">The known decoded bytes.</param>
    /// <returns>The corresponding compressed bytes.</returns>
    private static byte[] Deflate(byte[] payload)
    {
        using var stream = new MemoryStream();
        using (var compressor = new DeflateStream(stream, CompressionLevel.Fastest, leaveOpen: true))
        {
            compressor.Write(payload);
        }
        return stream.ToArray();
    }

    /// <summary>Retires only the synthetic directory created by this test.</summary>
    public void Dispose() => TestDirectoryCleanup.Delete(_directory, _outputRoot, "qzip-streaming-");
}
