using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Checks borrowed JAR parsing and bounded extraction against the unchanged physical route.</summary>
public sealed class JarBorrowedSourceTests
{
    private static readonly byte[] Payload = [12, 24, 36, 48];
    private static readonly byte[] Sentinel = [91, 92, 93];

    /// <summary>Borrowed streams start at archive zero, retain central ordinals and produce exact public-route output.</summary>
    [Fact]
    public async Task BorrowedListingAndExtractionMatchPhysicalRoute()
    {
        using var fixture = new RetainedJarFixture();
        var token = TestContext.Current.CancellationToken;
        var payload = new byte[200_003];
        for (var index = 0; index < payload.Length; index++)
        {
            payload[index] = (byte)(index % 251);
        }
        var bytes = JarArchiveTests.Package(("folder/", []), ("folder/data.bin", payload), ("empty.bin", []));
        var path = Path.Combine(fixture.Root, "original.jar");
        await File.WriteAllBytesAsync(path, bytes, token);
        using var source = new CutStreamingTestInput(bytes, bytes.Length, maximumRead: 17);
        source.Position = 13;

        var listed = JarArchive.GetFileList(source, token);

        Assert.Equal(JarArchive.GetFileList(path).Select(Identity), listed.Select(Identity));
        Assert.Collection(listed,
            entry => Assert.Equal(("META-INF/MANIFEST.MF", 0L), (entry.FullName, entry.Offset)),
            entry => Assert.Equal(("folder/data.bin", 2L), (entry.FullName, entry.Offset)),
            entry => Assert.Equal(("empty.bin", 3L), (entry.FullName, entry.Offset)));
        source.Position = source.Length;
        var borrowedOutput = Path.Combine(fixture.Root, "borrowed");
        var physicalOutput = Path.Combine(fixture.Root, "physical");
        List<(int Current, int Total)> borrowedProgress = [];
        List<(int Current, int Total)> physicalProgress = [];
        JarArchive.ExtractFiles(source, path, borrowedOutput,
            (current, total) => borrowedProgress.Add((current, total)), token);
        JarArchive.ExtractFiles(path, physicalOutput,
            (current, total) => physicalProgress.Add((current, total)), token);

        Assert.Equal(physicalProgress, borrowedProgress);
        Assert.Equal(3, borrowedProgress.Count);
        Assert.Equal((3, 3), borrowedProgress[^1]);
        foreach (var entry in listed)
        {
            var relative = Path.Combine("original", entry.FullName);
            Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(physicalOutput, relative), token),
                await File.ReadAllBytesAsync(Path.Combine(borrowedOutput, relative), token));
        }
        Assert.Equal(payload, await File.ReadAllBytesAsync(
            Path.Combine(borrowedOutput, "original", "folder", "data.bin"), token));
        Assert.InRange(source.MaximumRequestedBytes, 1, 64 * 1024);
        Assert.Equal(0, source.DisposeAttempts);
        Assert.True(source.CanRead);
        source.Position = 0;
        Assert.Equal(bytes[0], source.ReadByte());
    }

    /// <summary>Malformed metadata preserves the public rejection and never closes the borrowed source.</summary>
    /// <param name="truncated">Whether to truncate the ZIP directory instead of declaring an unsafe member path.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InvalidMetadataRejectsBeforeOutput(bool truncated)
    {
        using var fixture = new RetainedJarFixture();
        var bytes = JarArchiveTests.Package(("../escape.bin", Payload));
        if (truncated)
        {
            bytes = bytes[..8];
        }
        using var source = new MemoryStream(bytes, writable: false);
        var output = Path.Combine(fixture.Root, "output");
        var token = TestContext.Current.CancellationToken;

        Assert.Throws<InvalidDataException>(() => JarArchive.GetFileList(source, token));
        Assert.Throws<InvalidDataException>(() => JarArchive.ExtractFiles(source, "invalid.jar", output, token: token));

        Assert.False(Directory.Exists(output));
        Assert.True(source.CanRead);
    }

    /// <summary>A bad later CRC fails preflight before any file is published or an existing destination is replaced.</summary>
    [Fact]
    public async Task LaterCrcFailurePreservesPriorOutputs()
    {
        using var fixture = new RetainedJarFixture();
        var bytes = JarArchiveTests.Package(("first.bin", Payload), ("later.bin", Payload));
        var nameOffset = bytes.AsSpan().LastIndexOf("later.bin"u8);
        Assert.True(nameOffset >= 46);
        Assert.Equal(0x02014B50u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(nameOffset - 46)));
        bytes[nameOffset - 30] ^= 1;
        using var source = new MemoryStream(bytes, writable: false);
        var output = Path.Combine(fixture.Root, "output");
        var root = Path.Combine(output, "fixture");
        Directory.CreateDirectory(root);
        var prior = Path.Combine(root, "first.bin");
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllBytesAsync(prior, Sentinel, token);

        Assert.Throws<InvalidDataException>(() => JarArchive.ExtractFiles(source, "fixture.jar", output, token: token));

        Assert.Equal(Sentinel, await File.ReadAllBytesAsync(prior, token));
        Assert.Equal(prior, Assert.Single(Directory.GetFiles(root, "*", SearchOption.AllDirectories)));
        Assert.True(source.CanRead);
    }

    /// <summary>Pre-cancellation reads nothing, leaves the original position untouched and creates no output.</summary>
    [Fact]
    public async Task PreCancellationDoesNotTouchBorrowedCursor()
    {
        using var fixture = new RetainedJarFixture();
        var bytes = JarArchiveTests.Package(("data.bin", Payload));
        using var source = new CutStreamingTestInput(bytes, bytes.Length);
        source.Position = 13;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();
        var output = Path.Combine(fixture.Root, "output");

        var listingFailure = Assert.Throws<OperationCanceledException>(() => JarArchive.GetFileList(source, cancellation.Token));
        var extractionFailure = Assert.Throws<OperationCanceledException>(() =>
            JarArchive.ExtractFiles(source, "fixture.jar", output, token: cancellation.Token));

        Assert.Equal(cancellation.Token, listingFailure.CancellationToken);
        Assert.Equal(cancellation.Token, extractionFailure.CancellationToken);
        Assert.Equal(13, source.Position);
        Assert.Equal(0, source.BytesRead);
        Assert.Equal(0, source.DisposeAttempts);
        Assert.False(Directory.Exists(output));
    }

    /// <summary>ZIP metadata failures retain their original source cause while the caller keeps stream ownership.</summary>
    [Fact]
    public void ReadFailurePreservesIdentityAndBorrowedOwnership()
    {
        using var fixture = new RetainedJarFixture();
        var original = new IOException("Original JAR cursor failed.");
        using var source = new NestedJarCapturedInputTests.ObservedInput(JarArchiveTests.Package(("data.bin", Payload)))
        {
            ReadFailure = original
        };
        var output = Path.Combine(fixture.Root, "output");
        var token = TestContext.Current.CancellationToken;

        var listingFailure = Assert.Throws<InvalidDataException>(() => JarArchive.GetFileList(source, token));
        Assert.Same(original, listingFailure.InnerException);
        var extractionFailure = Assert.Throws<InvalidDataException>(() =>
            JarArchive.ExtractFiles(source, "fixture.jar", output, token: token));
        Assert.Same(original, extractionFailure.InnerException);

        Assert.Equal(0, source.ReleaseAttempts);
        Assert.True(source.CanRead);
        Assert.False(Directory.Exists(output));
    }

    /// <summary>Cancellation observed during metadata reads prevents listing publication and leaves the cursor borrowed.</summary>
    [Fact]
    public void CancellationDuringListingDoesNotPublish()
    {
        var bytes = JarArchiveTests.Package(("data.bin", Payload));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var source = new CutStreamingTestInput(bytes, bytes.Length, maximumRead: 17)
        {
            AfterRead = cancellation.Cancel
        };

        var failure = Assert.Throws<OperationCanceledException>(() => JarArchive.GetFileList(source, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.True(source.BytesRead > 0);
        Assert.InRange(source.MaximumRequestedBytes, 1, 64 * 1024);
        Assert.Equal(0, source.DisposeAttempts);
        Assert.True(source.CanRead);
    }

    /// <summary>Projects all observable central-directory identity fields without comparing descriptor references.</summary>
    /// <param name="entry">One original ordered archive entry.</param>
    /// <returns>The path, ordinal, decoded/stored lengths and CRC declaration.</returns>
    private static (string Path, long Ordinal, long Length, long StoredLength, uint Crc) Identity(ArchiveEntry entry)
        => (entry.FullName, entry.Offset, entry.Size, entry.CompressedSize, entry.Crc);
}
