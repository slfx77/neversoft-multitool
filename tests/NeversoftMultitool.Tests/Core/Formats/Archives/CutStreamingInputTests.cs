using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.Audio;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Checks borrowed CUT admission, bounded original reads and unchanged metadata and extraction behavior.</summary>
public sealed class CutStreamingInputTests
{
    private const uint ExtCif = 0x5AC14717;
    private const uint ExtCifStruct = 0x508AE2F2;
    private const uint ExtCam = 0x05CA1497;
    private const uint ExtOba = 0x2E4BF21B;
    private const uint ExtSka = 0xEAB51346;
    private const uint ExtQb = 0x2BBEA5C3;
    private const uint ExtText = 0x2208E9E8;
    private const uint ExtTex = 0x1512808D;
    private const uint ExtGeom = 0xE7308C1F;

    /// <summary>Listing validates an opaque virtual body with bounded reads and restores the caller's borrowed cursor.</summary>
    [Fact]
    public void OpaqueLargeListingHasBoundedAllocationsAndPreservesBorrowedCursor()
    {
        WarmListing();
        const int payloadLength = 8 * 1024 * 1024;
        var header = SingleOpaqueHeader(payloadLength);
        using var input = new CutStreamingTestInput(header, header.Length + payloadLength, maximumRead: 4093);
        input.Position = 13;
        var before = GC.GetAllocatedBytesForCurrentThread();

        var entries = CutArchive.GetFileList(input, "missing/opaque.cut.ps2");

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        var entry = Assert.Single(entries);
        Assert.Equal("camera.cam", entry.Name);
        Assert.Equal(24, entry.Offset);
        Assert.Equal(payloadLength, entry.Size);
        Assert.True(allocated < 4 * 1024 * 1024, $"Opaque CUT listing allocated {allocated} managed bytes.");
        Assert.InRange(input.MaximumRequestedBytes, 1, 64 * 1024);
        Assert.Equal(input.Length, input.FurthestRead);
        Assert.Equal(13, input.Position);
        Assert.False(input.Closed);
        Assert.Equal(0, input.DisposeAttempts);
    }

    /// <summary>Extraction publishes exact opaque bytes without allocating its whole original or member body.</summary>
    [Fact]
    public void OpaqueLargeExtractionUsesBoundedMemoryAndOneBorrowedSource()
    {
        WarmListing();
        using var directory = new AudioConversionTestDirectory();
        const int payloadLength = 8 * 1024 * 1024;
        var header = SingleOpaqueHeader(payloadLength);
        using var input = new CutStreamingTestInput(header, header.Length + payloadLength, maximumRead: 4093);
        input.Position = 7;
        var output = Path.Combine(directory.Path, "output");
        var callbacks = new List<(int, int)>();
        var before = GC.GetAllocatedBytesForCurrentThread();

        CutArchive.ExtractFiles(input, Path.Combine(directory.Path, "missing", "opaque.cut.ps2"), output,
            (current, total) => callbacks.Add((current, total)), TestContext.Current.CancellationToken);

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 4 * 1024 * 1024, $"Opaque CUT extraction allocated {allocated} managed bytes.");
        (int, int)[] expectedProgress = [(1, 1)];
        Assert.Equal(expectedProgress, callbacks);
        Assert.Equal(7, input.Position);
        Assert.False(input.Closed);
        Assert.Equal(0, input.DisposeAttempts);
        Assert.InRange(input.MaximumRequestedBytes, 1, 64 * 1024);
        Assert.Equal(input.Length, input.FurthestRead);
        using var result = File.OpenRead(Path.Combine(output, "opaque.cut", "camera.cam"));
        Assert.Equal(payloadLength, result.Length);
        var buffer = new byte[64 * 1024];
        long inspected = 0;
        int count;
        while ((count = result.Read(buffer)) > 0)
        {
            Assert.Equal(-1, buffer.AsSpan(0, count).IndexOfAnyExcept((byte)0x5A));
            inspected += count;
        }
        Assert.Equal(payloadLength, inspected);
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "opaque.cut.cif.json")));
        Assert.Equal("opaque.cut.ps2", manifest.RootElement.GetProperty("source").GetString());
        Assert.Equal(payloadLength, Assert.Single(manifest.RootElement.GetProperty("files").EnumerateArray())
            .GetProperty("size").GetInt32());
    }

    /// <summary>An original opaque-tail read failure precedes malformed TOC reporting and all output admission.</summary>
    [Fact]
    public void OriginalTailReadFailureWinsBeforeMalformedTocAndOutputs()
    {
        using var directory = new AudioConversionTestDirectory();
        var header = SingleOpaqueHeader(100);
        BinaryPrimitives.WriteInt32LittleEndian(header, 7);
        var failure = new IOException("Original CUT tail read failed.");
        using var input = new CutStreamingTestInput(header, header.Length + 100)
        {
            ReadFailure = failure,
            FailureOffset = 80
        };
        input.Position = 9;
        var output = Path.Combine(directory.Path, "output");
        var callbacks = 0;

        var actual = Assert.Throws<IOException>(() => CutArchive.ExtractFiles(input, "missing/scene.cut.ps2", output,
            (_, _) => callbacks++, TestContext.Current.CancellationToken));

        Assert.Same(failure, actual);
        Assert.Equal(0, callbacks);
        Assert.False(Directory.Exists(output));
        Assert.Equal(9, input.Position);
        Assert.False(input.Closed);
    }

    /// <summary>A seekable source whose actual bytes stop early cannot publish a partial member or create outputs.</summary>
    [Fact]
    public void PrematureOpaqueEofFailsBeforeOutputAndLeavesSourceBorrowed()
    {
        using var directory = new AudioConversionTestDirectory();
        var header = SingleOpaqueHeader(100);
        using var input = new CutStreamingTestInput(header, header.Length + 100, readableLength: 123);
        input.Position = 5;
        var output = Path.Combine(directory.Path, "output");
        var callbacks = 0;

        Assert.Throws<EndOfStreamException>(() => CutArchive.ExtractFiles(input, "missing/scene.cut.ps2", output,
            (_, _) => callbacks++, TestContext.Current.CancellationToken));

        Assert.Equal(0, callbacks);
        Assert.False(Directory.Exists(output));
        Assert.Equal(5, input.Position);
        Assert.False(input.Closed);
    }

    /// <summary>The uncaptured source honors initial cancellation before reading even an invalid directory.</summary>
    [Fact]
    public void InitialCancellationReadsNothingAndPreservesExactToken()
    {
        using var directory = new AudioConversionTestDirectory();
        var header = SingleOpaqueHeader(1);
        BinaryPrimitives.WriteInt32LittleEndian(header, 7);
        using var input = new CutStreamingTestInput(header, header.Length + 1);
        input.Position = 3;
        var token = new CancellationToken(true);
        var output = Path.Combine(directory.Path, "output");

        var actual = Assert.Throws<OperationCanceledException>(() => CutArchive.ExtractFiles(input,
            "missing/scene.cut", output, token: token));

        Assert.Equal(token, actual.CancellationToken);
        Assert.Equal(0, input.BytesRead);
        Assert.Equal(3, input.Position);
        Assert.False(Directory.Exists(output));
        Assert.False(input.Closed);
    }

    /// <summary>Once complete admission starts, malformed TOC reporting keeps precedence over cancellation during a read.</summary>
    [Fact]
    public void CancellationDuringAdmissionDoesNotMaskMalformedToc()
    {
        using var directory = new AudioConversionTestDirectory();
        var header = SingleOpaqueHeader(1);
        BinaryPrimitives.WriteInt32LittleEndian(header, 7);
        using var cancellation = new CancellationTokenSource();
        using var input = new CutStreamingTestInput(header, header.Length + 1) { AfterRead = cancellation.Cancel };
        var output = Path.Combine(directory.Path, "output");

        var actual = Assert.Throws<InvalidDataException>(() => CutArchive.ExtractFiles(input,
            "missing/scene.cut", output, token: cancellation.Token));

        Assert.Equal("Not a CUT container: version 7 (expected 1)", actual.Message);
        Assert.Equal(input.Length, input.FurthestRead);
        Assert.False(Directory.Exists(output));
        Assert.False(input.Closed);
    }

    /// <summary>A valid admitted source canceled during reading stops at the original pre-output boundary.</summary>
    [Fact]
    public void CancellationDuringAdmissionOfValidSourceStopsBeforeOutputs()
    {
        using var directory = new AudioConversionTestDirectory();
        var header = SingleOpaqueHeader(1);
        using var cancellation = new CancellationTokenSource();
        using var input = new CutStreamingTestInput(header, header.Length + 1) { AfterRead = cancellation.Cancel };
        var output = Path.Combine(directory.Path, "output");

        var actual = Assert.Throws<OperationCanceledException>(() => CutArchive.ExtractFiles(input,
            "missing/scene.cut", output, token: cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.Equal(input.Length, input.FurthestRead);
        Assert.False(Directory.Exists(output));
        Assert.False(input.Closed);
    }

    /// <summary>Plaintext harvesting preserves regex greediness across its chunk boundary and overlong identifier runs.</summary>
    [Fact]
    public void ChunkBoundaryNamesKeepGreedySixtyFourCharacterSegments()
    {
        var first = "cut_stream_" + new string('a', 53);
        var second = "tail_stream_name";
        var afterDigit = "end_stream_name";
        var text = new string(' ', 65531) + first + second + " " + first + "7" + afterDigit + " ";
        var data = Build(
            (0, ExtText, Encoding.ASCII.GetBytes(text)),
            (QbChecksum.HashLower(first), ExtTex, [1]),
            (QbChecksum.HashLower(second), ExtGeom, [2]),
            (QbChecksum.HashLower(afterDigit), ExtTex, [3]));
        using var input = new CutStreamingTestInput(data, data.Length, maximumRead: 7);
        input.Position = 11;

        var entries = CutArchive.GetFileList(input, "missing/scene.cut.xbx");

        Assert.Equal(4, entries.Count);
        Assert.Equal("placement.q", entries[0].Name);
        Assert.Equal(first + ".tex.xbx", entries[1].Name);
        Assert.Equal(second + ".geom.xbx", entries[2].Name);
        Assert.Equal(afterDigit + ".tex.xbx", entries[3].Name);
        Assert.Equal(11, input.Position);
        Assert.False(input.Closed);
        Assert.InRange(input.MaximumRequestedBytes, 1, 64 * 1024);
    }

    /// <summary>The version-one CIF record preserves flags, checksums and model/animation cross-links through streaming.</summary>
    [Fact]
    public void CifVersionOneManifestKeepsObjectFlagsAndCrossLinks()
    {
        using var directory = new AudioConversionTestDirectory();
        const uint objectKey = 0xD0F0A001;
        const uint modelKey = 0xD0F0A002;
        const uint skeletonKey = 0xD0F0A003;
        const uint animationKey = 0xD0F0A004;
        using var body = new MemoryStream();
        using (var writer = new BinaryWriter(body, Encoding.ASCII, leaveOpen: true))
        {
            writer.Write(1u);
            writer.Write(1);
            writer.Write(objectKey);
            writer.Write(modelKey);
            writer.Write(skeletonKey);
            writer.Write(animationKey);
            writer.Write(0xC0000001u);
        }
        var data = Build((0, ExtCif, body.ToArray()), (modelKey, ExtGeom, [10]), (animationKey, ExtSka, [11]));
        using var input = new CutStreamingTestInput(data, data.Length, maximumRead: 3);
        var output = Path.Combine(directory.Path, "output");

        CutArchive.ExtractFiles(input, "missing/scene.cut.ps2", output, token: TestContext.Current.CancellationToken);

        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "scene.cut.cif.json")));
        var item = Assert.Single(manifest.RootElement.GetProperty("objects").EnumerateArray());
        Assert.Equal("0xD0F0A001", item.GetProperty("name").GetString());
        Assert.Equal("0xD0F0A002", item.GetProperty("model").GetString());
        Assert.Equal("0xD0F0A003", item.GetProperty("skeleton").GetString());
        Assert.Equal("0xD0F0A004", item.GetProperty("anim").GetString());
        Assert.Equal("0xC0000001", item.GetProperty("flags").GetString());
        Assert.True(item.GetProperty("isSkater").GetBoolean());
        Assert.True(item.GetProperty("isHead").GetBoolean());
        Assert.Equal("d0f0a002.geom.ps2", item.GetProperty("modelFile").GetString());
        Assert.Equal("d0f0a004.ska", item.GetProperty("animFile").GetString());
        Assert.False(manifest.RootElement.TryGetProperty("camAnimDuration", out _));
        Assert.False(input.Closed);
    }

    /// <summary>The THUG2 CStruct/CArray variant preserves duration, strings and typed reference links.</summary>
    [Fact]
    public void CifStructManifestKeepsDurationStringsAndReferences()
    {
        using var directory = new AudioConversionTestDirectory();
        const uint objectKey = 0xD0F0B001;
        using var body = new MemoryStream();
        using (var writer = new BinaryWriter(body, Encoding.ASCII, leaveOpen: true))
        {
            WriteComponent(writer, 2, "camanimduration");
            writer.Write(2.5f);
            WriteComponent(writer, 12, "Objects");
            writer.Write((byte)10);
            writer.Write((ushort)1);
            WriteComponent(writer, 13, "ObjectName");
            writer.Write(objectKey);
            WriteComponent(writer, 13, "Type");
            writer.Write(0xD0F0B002u);
            WriteComponent(writer, 13, "SkeletonName");
            writer.Write(0xD0F0B003u);
            WriteComponent(writer, 3, "ExternalModelFile");
            writer.Write(Encoding.ASCII.GetBytes("models/actor.mdl\0"));
            WriteComponent(writer, 13, "RefObjectName");
            writer.Write(0xD0F0B004u);
            writer.Write((byte)0);
            writer.Write((byte)0);
        }
        var data = Build((0, ExtCifStruct, body.ToArray()), (objectKey, ExtGeom, [10]), (objectKey, ExtSka, [11]));
        using var input = new CutStreamingTestInput(data, data.Length, maximumRead: 2);
        var output = Path.Combine(directory.Path, "output");

        CutArchive.ExtractFiles(input, "missing/scene.cut.xbx", output, token: TestContext.Current.CancellationToken);

        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "scene.cut.cif.json")));
        Assert.Equal(2.5f, manifest.RootElement.GetProperty("camAnimDuration").GetSingle());
        var item = Assert.Single(manifest.RootElement.GetProperty("objects").EnumerateArray());
        Assert.Equal("0xD0F0B001", item.GetProperty("name").GetString());
        Assert.Equal("0xD0F0B002", item.GetProperty("type").GetString());
        Assert.Equal("0xD0F0B003", item.GetProperty("skeleton").GetString());
        Assert.Equal("0xD0F0B004", item.GetProperty("refObject").GetString());
        Assert.Equal("models/actor.mdl", item.GetProperty("externalModelFile").GetString());
        Assert.Equal("d0f0b001.geom.xbx", item.GetProperty("modelFile").GetString());
        Assert.Equal("d0f0b001.ska", item.GetProperty("animFile").GetString());
        Assert.False(item.TryGetProperty("flags", out _));
        Assert.False(input.Closed);
    }

    /// <summary>Cancellation from streamed extraction callbacks retains the same between-member and final-manifest policy.</summary>
    /// <param name="cancelAfterFinal">Whether cancellation comes after both members rather than the first.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StreamCallbackCancellationKeepsOriginalPublicationBoundaries(bool cancelAfterFinal)
    {
        using var directory = new AudioConversionTestDirectory();
        var data = Build((0, ExtCam, [1, 2, 3]), (0, ExtOba, [4, 5]));
        using var input = new CutStreamingTestInput(data, data.Length, maximumRead: 3);
        using var cancellation = new CancellationTokenSource();
        var output = Path.Combine(directory.Path, "output");
        var progress = new List<(int, int)>();
        Action<int, int> observe = (current, total) =>
        {
            progress.Add((current, total));
            if (current == (cancelAfterFinal ? total : 1))
            {
                cancellation.Cancel();
            }
        };
        Action extract = () => CutArchive.ExtractFiles(input, "missing/scene.cut.ps2", output, observe, cancellation.Token);
        if (cancelAfterFinal)
        {
            extract();
            Assert.Equal(2, progress.Count);
            Assert.True(File.Exists(Path.Combine(output, "scene.cut.cif.json")));
            byte[] expectedObject = [4, 5];
            Assert.Equal(expectedObject, File.ReadAllBytes(Path.Combine(output, "scene.cut", "object.oba")));
        }
        else
        {
            var actual = Assert.Throws<OperationCanceledException>(extract);
            Assert.Equal(cancellation.Token, actual.CancellationToken);
            Assert.Single(progress);
            Assert.False(File.Exists(Path.Combine(output, "scene.cut.cif.json")));
            Assert.False(File.Exists(Path.Combine(output, "scene.cut", "object.oba")));
        }
        byte[] expectedCamera = [1, 2, 3];
        Assert.Equal(expectedCamera, File.ReadAllBytes(Path.Combine(output, "scene.cut", "camera.cam")));
        Assert.False(input.Closed);
    }

    /// <summary>Owned capture validates the full declared extent before malformed metadata or listing publication.</summary>
    [Fact]
    public async Task RetainedOwnedAdmissionRejectsPrematureDeclaredExtentBeforeListing()
    {
        var header = SingleOpaqueHeader(100);
        BinaryPrimitives.WriteInt32LittleEndian(header, 7);
        var source = new CutStreamingTestInput(header, header.Length + 100, readableLength: 123);
        await using var input = new RetainedArchiveInput(source, "missing/scene.cut.ps2", ArchiveExtractionFormat.Cut);

        Assert.Throws<EndOfStreamException>(() => input.TryLoadListing(TestContext.Current.CancellationToken));

        Assert.Throws<InvalidOperationException>(() => _ = input.Entries);
        Assert.Equal(123, source.FurthestRead);
        Assert.InRange(source.MaximumRequestedBytes, 1, 64 * 1024);
        await input.DisposeAsync();
        Assert.True(source.Closed);
        Assert.Equal(1, source.DisposeAttempts);
    }

    /// <summary>A failed original close prevents publication and stays reachable until explicit root retirement retries it.</summary>
    [Fact]
    public async Task RetainedOwnedCloseFailurePreventsListingAndRetiresOnExplicitRetry()
    {
        var data = Build((0, ExtCam, [11, 12, 13]));
        var failure = new IOException("Original CUT admission close failed.");
        var source = new CutStreamingTestInput(data, data.Length) { DisposeFailure = failure };
        await using var input = new RetainedArchiveInput(source, "missing/scene.cut.ps2", ArchiveExtractionFormat.Cut);
        var token = TestContext.Current.CancellationToken;

        var actual = Assert.Throws<IOException>(() => input.TryLoadListing(token));

        Assert.Same(failure, actual);
        Assert.IsAssignableFrom<IAsyncDisposable>(actual.Data[StreamingMediaProcess.RetirementDataKey]);
        Assert.Throws<InvalidOperationException>(() => _ = input.Entries);
        Assert.Equal(source.Length, source.FurthestRead);
        var capturedBytes = source.BytesRead;
        Assert.False(source.Closed);
        Assert.Equal(1, source.DisposeAttempts);
        Assert.Same(failure, Assert.Throws<IOException>(() => input.TryLoadListing(token)));
        Assert.Equal(capturedBytes, source.BytesRead);
        Assert.Equal(1, source.DisposeAttempts);

        await input.DisposeAsync();

        Assert.True(source.Closed);
        Assert.Equal(2, source.DisposeAttempts);
        Assert.Equal(capturedBytes, source.BytesRead);
        Assert.Throws<ObjectDisposedException>(() => input.AcquireExtractionLease());
    }

    /// <summary>An admitted executable job retains original physical bytes after its path and browser root retire.</summary>
    /// <param name="deletePath">Whether the original naming entry is deleted rather than atomically replaced.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RetainedExecutableJobKeepsOriginalAfterPhysicalPathChanges(bool deletePath)
    {
        using var directory = new AudioConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        byte[] first = [11, 12, 13];
        byte[] second = [21, 22];
        var original = Build((0, ExtCam, first), (0, ExtOba, second));
        var path = Path.Combine(directory.Path, "scene.cut.ps2");
        await File.WriteAllBytesAsync(path, original, token);
        await using var input = RetainedArchiveInput.Open(path, ArchiveExtractionFormat.Cut, token);
        Assert.True(input.TryLoadListing(token));
        Assert.Equal(2, input.Entries.Count);
        Assert.Equal("camera.cam", input.Entries[0].Name);
        Assert.Equal("object.oba", input.Entries[1].Name);
        await using var lease = input.AcquireExtractionLease();
        await input.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => input.AcquireExtractionLease());
        if (deletePath)
        {
            File.Delete(path);
        }
        else
        {
            var replacement = Path.Combine(directory.Path, "replacement.cut.ps2");
            await File.WriteAllBytesAsync(replacement, Build((0, ExtCam, [91, 92, 93, 94])), token);
            File.Move(replacement, path, overwrite: true);
        }
        var output = Path.Combine(directory.Path, "output");
        var progress = new List<(int, int)>();

        var result = ArchiveExtractionOperations.Execute(new ArchiveExtractionRequest(path, output,
            ArchiveExtractionFormat.Cut, 2, (current, total) => progress.Add((current, total)),
            RetainedInput: lease), token);

        Assert.Equal(2, result.ProcessedEntryCount);
        Assert.Collection(progress, current => Assert.Equal((1, 2), current), current => Assert.Equal((2, 2), current));
        Assert.Equal(first, await File.ReadAllBytesAsync(Path.Combine(output, "scene.cut", "camera.cam"), token));
        Assert.Equal(second, await File.ReadAllBytesAsync(Path.Combine(output, "scene.cut", "object.oba"), token));
        using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output, "scene.cut.cif.json"), token));
        Assert.Equal("scene.cut.ps2", manifest.RootElement.GetProperty("source").GetString());
        var files = manifest.RootElement.GetProperty("files");
        Assert.Equal(2, files.GetArrayLength());
        Assert.Equal(first.Length, files[0].GetProperty("size").GetInt32());
        Assert.Equal(second.Length, files[1].GetProperty("size").GetInt32());
        Assert.Equal(!deletePath, File.Exists(path));
        await lease.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => input.AcquireExtractionLease());
    }

    /// <summary>The owning physical route permits its historical alias overwrite without changing later leased bytes.</summary>
    [Fact]
    public async Task RetainedPhysicalAliasReplacementKeepsLaterMembersAndManifest()
    {
        using var directory = new AudioConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var sourceRoot = Directory.CreateDirectory(Path.Combine(directory.Path, "camera")).FullName;
        var path = Path.Combine(sourceRoot, "camera.cam");
        byte[] first = [31, 32, 33];
        byte[] second = [41, 42, 43, 44];
        await File.WriteAllBytesAsync(path, Build((0, ExtCam, first), (0, ExtOba, second)), token);
        await using var input = RetainedArchiveInput.Open(path, ArchiveExtractionFormat.Cut, token);
        Assert.True(input.TryLoadListing(token));
        await using var lease = input.AcquireExtractionLease();
        await input.DisposeAsync();

        var result = ArchiveExtractionOperations.Execute(new ArchiveExtractionRequest(path, directory.Path,
            ArchiveExtractionFormat.Cut, 2, RetainedInput: lease), token);

        Assert.Equal(2, result.ProcessedEntryCount);
        Assert.Equal(first, await File.ReadAllBytesAsync(path, token));
        Assert.Equal(second, await File.ReadAllBytesAsync(Path.Combine(sourceRoot, "object.oba"), token));
        using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(directory.Path, "camera.cif.json"), token));
        Assert.Equal("camera.cam", manifest.RootElement.GetProperty("source").GetString());
        Assert.Equal(2, manifest.RootElement.GetProperty("files").GetArrayLength());
        await lease.DisposeAsync();
    }

    /// <summary>A marked source failure during the admitted CIFstruct reread remains primary instead of becoming absent metadata.</summary>
    [Fact]
    public async Task MarkedCifStructReadFailureIsNotTreatedAsMalformedMetadata()
    {
        using var directory = new AudioConversionTestDirectory();
        await using var pending = new MediaInputOwner(new MemoryStream([55]));
        var failure = new InvalidDataException("Original admitted CIFstruct source read failed.");
        failure.Data[StreamingMediaProcess.RetirementDataKey] = pending;
        var data = Build((0, ExtCifStruct, [0]));
        var failMetadata = false;
        using var input = new CutStreamingTestInput(data, data.Length)
        {
            AfterRead = () =>
            {
                if (failMetadata)
                {
                    throw failure;
                }
            }
        };
        var output = Path.Combine(directory.Path, "output");
        var callbacks = 0;

        var actual = Assert.Throws<InvalidDataException>(() => CutArchive.ExtractFiles(input,
            "missing/scene.cut.ps2", output, (current, total) =>
            {
                Assert.Equal(1, current);
                Assert.Equal(1, total);
                callbacks++;
                failMetadata = true;
            }, TestContext.Current.CancellationToken));

        Assert.Same(failure, actual);
        Assert.Same(pending, actual.Data[StreamingMediaProcess.RetirementDataKey]);
        Assert.Equal(input.Length, input.FurthestRead);
        Assert.Equal(1, callbacks);
        Assert.True(File.Exists(Path.Combine(output, "scene.cut", "objects.cif2")));
        Assert.False(File.Exists(Path.Combine(output, "scene.cut.cif.json")));
        Assert.False(input.Closed);
        Assert.Equal(0, input.DisposeAttempts);
    }

    /// <summary>An unmarked original QB source failure is not reclassified as an ignorable malformed script.</summary>
    [Fact]
    public void UnmarkedQbMetadataSourceFailurePropagatesAfterCompleteAdmission()
    {
        using var directory = new AudioConversionTestDirectory();
        var data = Build((0, ExtQb, [0]), (0xD0F0C001, ExtTex, [21]));
        const int qbStart = 8 + 2 * 16;
        var failure = new InvalidDataException("Original admitted QB source read failed.");
        var admitted = false;
        CutStreamingTestInput? input = null;
        input = new CutStreamingTestInput(data, data.Length, maximumRead: 7)
        {
            AfterRead = () =>
            {
                var source = input!;
                if (!admitted && source.Position == source.Length)
                {
                    admitted = true;
                }
                else if (admitted && source.Position == qbStart + 1)
                {
                    throw failure;
                }
            }
        };
        using var ownedInput = input;
        var output = Path.Combine(directory.Path, "output");
        var callbacks = 0;

        var actual = Assert.Throws<InvalidDataException>(() => CutArchive.ExtractFiles(ownedInput,
            "missing/scene.cut.ps2", output, (_, _) => callbacks++, TestContext.Current.CancellationToken));

        Assert.True(admitted);
        Assert.Same(failure, actual);
        Assert.Equal(ownedInput.Length, ownedInput.FurthestRead);
        Assert.Equal(0, callbacks);
        Assert.False(Directory.Exists(output));
        Assert.False(ownedInput.Closed);
        Assert.False(actual.Data.Contains(StreamingMediaProcess.RetirementDataKey));
    }

    /// <summary>A real QB read-and-restoration aggregate remains visible instead of falling through malformed-name recovery.</summary>
    [Fact]
    public void QbMetadataReadAndRestoreFailuresRemainAnAggregate()
    {
        using var directory = new AudioConversionTestDirectory();
        var data = Build((0, ExtQb, [0]), (0xD0F0C002, ExtTex, [22]));
        const int qbStart = 8 + 2 * 16;
        var readFailure = new IOException("Original admitted QB source read failed.");
        var restoreFailure = new IOException("Original QB source position restore failed.");
        var admitted = false;
        CutStreamingTestInput? input = null;
        input = new CutStreamingTestInput(data, data.Length, maximumRead: 7)
        {
            AfterRead = () =>
            {
                var source = input!;
                if (!admitted && source.Position == source.Length)
                {
                    admitted = true;
                }
                else if (admitted && source.Position == qbStart + 1)
                {
                    source.NextPositionSetFailure = restoreFailure;
                    throw readFailure;
                }
            }
        };
        using var ownedInput = input;
        var output = Path.Combine(directory.Path, "output");
        var callbacks = 0;

        var actual = Assert.Throws<AggregateException>(() => CutArchive.ExtractFiles(ownedInput,
            "missing/scene.cut.ps2", output, (_, _) => callbacks++, TestContext.Current.CancellationToken));

        Assert.True(admitted);
        var failures = actual.Flatten().InnerExceptions;
        Assert.Contains(failures, error => ReferenceEquals(error, readFailure));
        Assert.Contains(failures, error => ReferenceEquals(error, restoreFailure));
        Assert.Equal(0, callbacks);
        Assert.False(Directory.Exists(output));
        Assert.False(ownedInput.Closed);
    }

    /// <summary>Warms fixed parser and pooled-buffer setup outside each measured operation.</summary>
    private static void WarmListing()
    {
        var data = Build((0, ExtCam, [1]));
        using var input = new CutStreamingTestInput(data, data.Length);
        Assert.Single(CutArchive.GetFileList(input, "warm.cut"));
    }

    /// <summary>Builds one fixed directory header for an opaque virtual body.</summary>
    /// <param name="payloadLength">The generated member length.</param>
    /// <returns>The complete twenty-four-byte header, without member allocation.</returns>
    private static byte[] SingleOpaqueHeader(int payloadLength)
    {
        var header = new byte[24];
        BinaryPrimitives.WriteInt32LittleEndian(header, 1);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), 1);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), 24);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12), payloadLength);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(20), ExtCam);
        return header;
    }

    /// <summary>Writes one independently encoded full-name CStruct component header.</summary>
    /// <param name="writer">The fixture writer.</param>
    /// <param name="type">The engine symbol-type byte.</param>
    /// <param name="name">The engine field spelling hashed using its stable checksum utility.</param>
    private static void WriteComponent(BinaryWriter writer, byte type, string name)
    {
        writer.Write(type);
        writer.Write(QbChecksum.HashLower(name));
    }

    /// <summary>Builds a small version-one directory from explicit checksums and independently encoded bodies.</summary>
    /// <param name="members">Ordered member identities and exact bytes.</param>
    /// <returns>The complete small fixture, without calling production listing or parsing.</returns>
    internal static byte[] Build(params (uint Name, uint Extension, byte[] Body)[] members)
    {
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output, Encoding.ASCII, leaveOpen: true);
        writer.Write(1);
        writer.Write(members.Length);
        var offset = checked(8 + members.Length * 16);
        foreach (var member in members)
        {
            writer.Write(checked((uint)offset));
            writer.Write(member.Body.Length);
            writer.Write(member.Name);
            writer.Write(member.Extension);
            offset = checked(offset + member.Body.Length);
        }
        foreach (var member in members)
        {
            writer.Write(member.Body);
        }
        return output.ToArray();
    }
}
