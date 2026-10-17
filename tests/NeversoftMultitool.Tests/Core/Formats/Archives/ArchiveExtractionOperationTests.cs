using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Checks shared dispatch against actual archive output, cancellation and companion behavior.</summary>
public sealed class ArchiveExtractionOperationTests : IDisposable
{
    private readonly string _outputRoot;
    private readonly string _directory;

    /// <summary>Creates a unique synthetic fixture directory under this checkout's TestOutput folder.</summary>
    public ArchiveExtractionOperationTests()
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
        _directory = Path.Combine(_outputRoot, "archive-operation-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    /// <summary>A registered ZIP handler extracts the exact retained cursor after browser admission closes, without disposing its borrowed lease.</summary>
    [Fact]
    public async Task RegisteredZipPreservesRetainedLeasePayloadsAndProgress()
    {
        var preparedPath = Path.Combine(_directory, "prepared.zip");
        var namingPath = Path.Combine(_directory, "borrowed.zip");
        var output = Path.Combine(_directory, "registered");
        byte[] first = [0x10, 0x20, 0x30];
        byte[] second = [0x40, 0x50];
        WriteZip(preparedPath, ("textures/same.bin", first), ("audio/same.bin", second));
        var original = await File.ReadAllBytesAsync(preparedPath, TestContext.Current.CancellationToken);
        using var cursor = new MemoryStream(original, writable: false);
        await using var input = new RetainedArchiveInput(cursor, namingPath, ArchiveExtractionFormat.Zip);
        Assert.True(input.TryLoadListing(TestContext.Current.CancellationToken));
        await using var lease = input.AcquireExtractionLease();
        await input.DisposeAsync();
        var registry = new CapabilityRegistry();
        ArchiveExtractionOperations.Register(registry);
        var descriptor = registry.Find("archive.extract.zip");
        Assert.NotNull(descriptor);
        Assert.Empty(descriptor.RequiredDependencies);
        var progress = new List<(int Current, int Total)>();
        var request = new ArchiveExtractionRequest(namingPath, output, ArchiveExtractionFormat.Zip, 2,
            (current, total) => progress.Add((current, total)), lease);

        var result = await registry.ExecuteAsync<ArchiveExtractionRequest, ArchiveExtractionResult>(
            descriptor.Id, request, TestContext.Current.CancellationToken);

        Assert.Equal(2, result.ProcessedEntryCount);
        Assert.Equal([(1, 2), (2, 2)], progress);
        Assert.Equal(first, await File.ReadAllBytesAsync(Path.Combine(output, "borrowed", "textures", "same.bin"),
            TestContext.Current.CancellationToken));
        Assert.Equal(second, await File.ReadAllBytesAsync(Path.Combine(output, "borrowed", "audio", "same.bin"),
            TestContext.Current.CancellationToken));
        Assert.True(cursor.CanRead);
        Assert.False(File.Exists(namingPath));
        Assert.Equal(original, await File.ReadAllBytesAsync(preparedPath, TestContext.Current.CancellationToken));
        await lease.DisposeAsync();
        Assert.False(cursor.CanRead);
    }

    /// <summary>Archive registrations reject another format before probing its missing input; pre-cancellation retains priority.</summary>
    /// <param name="operationId">The actual ZIP, conditional PAK or disc registration to execute.</param>
    /// <param name="canceled">Whether the original caller token is already canceled when admission runs.</param>
    [Theory]
    [InlineData("archive.extract.zip", false)]
    [InlineData("archive.extract.zip", true)]
    [InlineData("archive.extract.pak", false)]
    [InlineData("archive.extract.pak", true)]
    [InlineData("archive.extract.disc", false)]
    [InlineData("archive.extract.disc", true)]
    public async Task RegisteredArchiveRejectsForeignFormatBeforeAccess(string operationId, bool canceled)
    {
        var input = Path.Combine(_directory, "missing.wad");
        var output = Path.Combine(_directory, "registered");
        var registry = new CapabilityRegistry();
        ArchiveExtractionOperations.Register(registry);
        var callbacks = 0;
        var request = new ArchiveExtractionRequest(input, output, ArchiveExtractionFormat.Wad, 1,
            (_, _) => callbacks++);
        var token = canceled ? new CancellationToken(true) : TestContext.Current.CancellationToken;

        if (canceled)
        {
            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                registry.ExecuteAsync<ArchiveExtractionRequest, ArchiveExtractionResult>(operationId, request, token));
            Assert.Equal(token, error.CancellationToken);
        }
        else
        {
            var error = await Assert.ThrowsAsync<ArgumentException>(() =>
                registry.ExecuteAsync<ArchiveExtractionRequest, ArchiveExtractionResult>(operationId, request, token));
            Assert.Equal("request", error.ParamName);
        }

        Assert.Equal(0, callbacks);
        Assert.False(File.Exists(input));
        Assert.False(Directory.Exists(output));
    }

    /// <summary>The WAD executable declares its HED prerequisite and preserves the actual missing-companion failure without output.</summary>
    [Fact]
    public async Task RegisteredWadDeclaresAndRequiresItsHedCompanion()
    {
        var input = Path.Combine(_directory, "registered.wad");
        var output = Path.Combine(_directory, "registered");
        byte[] original = [0x10, 0x20];
        await File.WriteAllBytesAsync(input, original, TestContext.Current.CancellationToken);
        var registry = new CapabilityRegistry();
        ArchiveExtractionOperations.Register(registry);
        var descriptor = registry.Find("archive.extract.wad");
        Assert.NotNull(descriptor);
        Assert.Contains("hed-companion", descriptor.RequiredDependencies);
        var request = new ArchiveExtractionRequest(input, output, ArchiveExtractionFormat.Wad, 1);

        await Assert.ThrowsAsync<FileNotFoundException>(() =>
            registry.ExecuteAsync<ArchiveExtractionRequest, ArchiveExtractionResult>(descriptor.Id, request,
                TestContext.Current.CancellationToken));

        Assert.False(Directory.Exists(output));
        Assert.Equal(original, await File.ReadAllBytesAsync(input, TestContext.Current.CancellationToken));
    }

    /// <summary>Registered PAK dispatch retains the legacy path-based missing-input failure.</summary>
    [Fact]
    public void ConditionalPakRetainsLegacyMissingInputFailure()
    {
        var input = Path.Combine(_directory, "missing.pak");
        var output = Path.Combine(_directory, "registered");
        var request = new ArchiveExtractionRequest(input, output, ArchiveExtractionFormat.Pak, 1);
        var original = Assert.Throws<FileNotFoundException>(() =>
            ArchiveExtractionOperation.Execute(request, TestContext.Current.CancellationToken));

        var actual = Assert.Throws<FileNotFoundException>(() =>
            ArchiveExtractionOperations.Execute(request, TestContext.Current.CancellationToken));

        Assert.Equal(original.FileName, actual.FileName);
        Assert.Equal(original.Message, actual.Message);
        Assert.False(Directory.Exists(output));
    }

    /// <summary>The registered PAK handler borrows exact retained GameCube primary and MPK cursors after browser admission closes.</summary>
    /// <returns>Completion after source-order payloads, progress and final caller-owned release are checked.</returns>
    [Fact]
    public async Task RegisteredPakPreservesRetainedCompanionsPayloadsAndProgress()
    {
        var token = TestContext.Current.CancellationToken;
        byte[] first = [11, 12, 13];
        byte[] second = [21, 22, 23, 24];
        var fixture = PakRetainedArchiveFixture.Pair(2, first, second);
        using var primary = new RetainedZipRetirementStream(fixture.Primary);
        using var companion = new RetainedZipRetirementStream(fixture.Companion!);
        var namingPath = Path.Combine(_directory, fixture.Name);
        var companionPath = PakArchive.GetPabPath(namingPath);
        await using var input = new RetainedArchiveInput(primary, namingPath, ArchiveExtractionFormat.Pak,
            companions: [new RetainedArchiveCompanion(companionPath, companion)]);
        Assert.True(input.TryLoadListing(token));
        await using var lease = input.AcquireExtractionLease();
        await input.DisposeAsync();
        var registry = new CapabilityRegistry();
        ArchiveExtractionOperations.Register(registry);
        var descriptor = registry.Find("archive.extract.pak");
        Assert.NotNull(descriptor);
        Assert.Empty(descriptor.RequiredDependencies);
        var progress = new List<(int Current, int Total)>();
        var output = Path.Combine(_directory, "registered");

        var result = await registry.ExecuteAsync<ArchiveExtractionRequest, ArchiveExtractionResult>(descriptor.Id,
            new ArchiveExtractionRequest(namingPath, output, ArchiveExtractionFormat.Pak, 2,
                (current, total) => progress.Add((current, total)), lease), token);

        var stem = Path.GetFileNameWithoutExtension(fixture.Name);
        Assert.Equal(first, await File.ReadAllBytesAsync(Path.Combine(output, stem, "assets", "first.bin"), token));
        Assert.Equal(second, await File.ReadAllBytesAsync(Path.Combine(output, stem, "assets", "second.bin"), token));
        Assert.Equal(2, result.ProcessedEntryCount);
        Assert.Equal([(1, 2), (2, 2)], progress);
        Assert.Equal(0, primary.ReleaseAttempts);
        Assert.Equal(0, companion.ReleaseAttempts);
        Assert.False(File.Exists(namingPath));
        Assert.False(File.Exists(companionPath));
        Assert.Equal(fixture.Primary, primary.ToArray());
        Assert.Equal(fixture.Companion, companion.ToArray());
        await lease.DisposeAsync();
        Assert.Equal(1, primary.ReleaseAttempts);
        Assert.Equal(1, companion.ReleaseAttempts);
    }

    /// <summary>PAK registration keeps conditional MPK admission in the reader and prevents partial output without a usable companion.</summary>
    /// <returns>Completion after complete preflight rejects the second entry without publishing the resident first entry.</returns>
    [Fact]
    public async Task RegisteredPakRequiresOnlyItsActuallyReferencedCompanion()
    {
        var token = TestContext.Current.CancellationToken;
        var fixture = PakRetainedArchiveFixture.Pair(2, [1, 2, 3], [4, 5, 6]);
        var input = Path.Combine(_directory, fixture.Name);
        var output = Path.Combine(_directory, "registered");
        await File.WriteAllBytesAsync(input, fixture.Primary, token);
        var companion = PakArchive.GetPabPath(input);
        var registry = new CapabilityRegistry();
        ArchiveExtractionOperations.Register(registry);
        var callbacks = 0;

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            registry.ExecuteAsync<ArchiveExtractionRequest, ArchiveExtractionResult>("archive.extract.pak",
                new ArchiveExtractionRequest(input, output, ArchiveExtractionFormat.Pak, 2,
                    (_, _) => callbacks++), token));

        Assert.Equal(0, callbacks);
        Assert.False(Directory.Exists(output));
        Assert.Equal(fixture.Primary, await File.ReadAllBytesAsync(input, token));
        Assert.False(File.Exists(companion));
    }

    /// <summary>The registered disc handler extracts real ISO9660 entries with their existing root paths and progress semantics.</summary>
    /// <returns>Completion after both independently authored payloads and unchanged disc bytes are checked.</returns>
    [Fact]
    public async Task RegisteredDiscPreservesIsoPayloadsPathsAndProgress()
    {
        var token = TestContext.Current.CancellationToken;
        var original = CreateIso9660();
        var input = Path.Combine(_directory, "source.iso");
        var output = Path.Combine(_directory, "registered");
        await File.WriteAllBytesAsync(input, original, token);
        var registry = new CapabilityRegistry();
        ArchiveExtractionOperations.Register(registry);
        var descriptor = registry.Find("archive.extract.disc");
        Assert.NotNull(descriptor);
        Assert.Empty(descriptor.RequiredDependencies);
        var progress = new List<(int Current, int Total)>();

        var result = await registry.ExecuteAsync<ArchiveExtractionRequest, ArchiveExtractionResult>(descriptor.Id,
            new ArchiveExtractionRequest(input, output, ArchiveExtractionFormat.Disc, 2,
                (current, total) => progress.Add((current, total))), token);

        Assert.Equal("Hello, disc!\n", await File.ReadAllTextAsync(Path.Combine(output, "HELLO.TXT"), token));
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5 },
            await File.ReadAllBytesAsync(Path.Combine(output, "DATA", "NESTED.BIN"), token));
        Assert.Equal(2, result.ProcessedEntryCount);
        Assert.Equal([(1, 2), (2, 2)], progress);
        Assert.Equal(2, Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length);
        Assert.Equal(original, await File.ReadAllBytesAsync(input, token));
    }

    /// <summary>Disc registration retains complete path preflight and the original malformed-entry failure.</summary>
    /// <returns>Completion after traversal rejection leaves the prior destination and original image unchanged.</returns>
    [Fact]
    public async Task RegisteredDiscRejectsTraversalBeforeOutputOrProgress()
    {
        var token = TestContext.Current.CancellationToken;
        var original = CreateIso9660("../ESCAPED.BIN;1");
        var input = Path.Combine(_directory, "source.iso");
        var output = Path.Combine(_directory, "registered");
        var escaped = Path.Combine(_directory, "ESCAPED.BIN");
        await File.WriteAllBytesAsync(input, original, token);
        await File.WriteAllBytesAsync(escaped, new byte[] { 0xCC }, token);
        var registry = new CapabilityRegistry();
        ArchiveExtractionOperations.Register(registry);
        var callbacks = 0;

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            registry.ExecuteAsync<ArchiveExtractionRequest, ArchiveExtractionResult>("archive.extract.disc",
                new ArchiveExtractionRequest(input, output, ArchiveExtractionFormat.Disc, 2,
                    (_, _) => callbacks++), token));

        Assert.Equal(0, callbacks);
        Assert.False(Directory.Exists(output));
        Assert.Equal(new byte[] { 0xCC }, await File.ReadAllBytesAsync(escaped, token));
        Assert.Equal(original, await File.ReadAllBytesAsync(input, token));
    }

    /// <summary>Stored and deflated entries preserve distinct folders, compound archive names and source bytes.</summary>
    [Fact]
    public async Task ZipPreservesPathsPayloadsAndSource()
    {
        var input = Path.Combine(_directory, "texture.tex.zip.wpc");
        var output = Path.Combine(_directory, "output");
        byte[] first = [0x10, 0x20, 0x30, 0x40];
        var second = Encoding.ASCII.GetBytes(new string('a', 1024));
        WriteZip(input, ("Textures/same.bin", first), ("Audio/same.bin", second));
        var original = await File.ReadAllBytesAsync(input, TestContext.Current.CancellationToken);
        var progress = new List<(int Current, int Total)>();

        var result = await new ArchiveExtractionOperation().ExecuteAsync(
            new ArchiveExtractionRequest(input, output, ArchiveExtractionFormat.Zip, 2,
                (current, total) => progress.Add((current, total))), TestContext.Current.CancellationToken);

        Assert.Equal(2, result.ProcessedEntryCount);
        Assert.Equal([(1, 2), (2, 2)], progress);
        Assert.Equal(first, await File.ReadAllBytesAsync(Path.Combine(output, "texture.tex.zip", "Textures", "same.bin"), TestContext.Current.CancellationToken));
        Assert.Equal(second, await File.ReadAllBytesAsync(Path.Combine(output, "texture.tex.zip", "Audio", "same.bin"), TestContext.Current.CancellationToken));
        Assert.Equal(2, Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length);
        Assert.Equal(original, await File.ReadAllBytesAsync(input, TestContext.Current.CancellationToken));
    }

    /// <summary>Cancellation before dispatch neither creates output nor invokes progress or modifies the archive.</summary>
    [Fact]
    public void PreCanceledZipDoesNotCreateOutput()
    {
        var input = Path.Combine(_directory, "fixture.zip");
        var output = Path.Combine(_directory, "output");
        WriteZip(input, ("payload.bin", [0x10]));
        var original = File.ReadAllBytes(input);
        var callbacks = 0;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => ArchiveExtractionOperation.Execute(
            new ArchiveExtractionRequest(input, output, ArchiveExtractionFormat.Zip, 1,
                (_, _) => callbacks++), cancellation.Token));

        Assert.Equal(0, callbacks);
        Assert.False(Directory.Exists(output));
        Assert.Equal(original, File.ReadAllBytes(input));
    }

    /// <summary>Canceling after a completed write retains that output and prevents the next entry from being written.</summary>
    [Fact]
    public void CancellationAfterFirstZipEntryPreservesPartialOutput()
    {
        var input = Path.Combine(_directory, "fixture.zip");
        var output = Path.Combine(_directory, "output");
        byte[] first = [0x10, 0x20];
        WriteZip(input, ("first.bin", first), ("next/second.bin", [0x30, 0x40]));
        var original = File.ReadAllBytes(input);
        var progress = new List<(int Current, int Total)>();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        Assert.ThrowsAny<OperationCanceledException>(() => ArchiveExtractionOperation.Execute(
            new ArchiveExtractionRequest(input, output, ArchiveExtractionFormat.Zip, 2,
                (current, total) =>
                {
                    progress.Add((current, total));
                    cancellation.Cancel();
                }), cancellation.Token));

        Assert.Equal([(1, 2)], progress);
        Assert.Equal(first, File.ReadAllBytes(Path.Combine(output, "fixture", "first.bin")));
        Assert.False(File.Exists(Path.Combine(output, "fixture", "next", "second.bin")));
        Assert.Single(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
        Assert.Equal(original, File.ReadAllBytes(input));
    }

    /// <summary>WAD dispatch reads its HED companion and keeps processed counts distinct from successfully written files.</summary>
    [Fact]
    public void WadCompanionPreservesExternalAndOutOfRangeSkipCounts()
    {
        var input = Path.Combine(_directory, "fixture.wad");
        var output = Path.Combine(_directory, "output");
        byte[] payload = [0x10, 0x20, 0x30, 0x40];
        File.WriteAllBytes(input, payload);
        var companion = WadArchive.GetHedPath(input);
        using (var writer = new BinaryWriter(File.Create(companion), Encoding.ASCII))
        {
            WriteThugEntry(writer, "textures/real.bin", 0, 4);
            WriteThugEntry(writer, "external/skip.bin", 0, 0x80000004);
            WriteThugEntry(writer, "missing.bin", 32, 4);
            writer.Write(uint.MaxValue);
        }

        var originalCompanion = File.ReadAllBytes(companion);
        var progress = new List<(int Current, int Total)>();
        var result = ArchiveExtractionOperation.Execute(
            new ArchiveExtractionRequest(input, output, ArchiveExtractionFormat.Wad, 3,
                (current, total) => progress.Add((current, total))), TestContext.Current.CancellationToken);

        Assert.Equal(3, result.ProcessedEntryCount);
        Assert.Equal([(1, 3), (2, 3), (3, 3)], progress);
        Assert.Equal(payload, File.ReadAllBytes(Path.Combine(output, "fixture", "textures", "real.bin")));
        Assert.Single(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
        Assert.Equal(payload, File.ReadAllBytes(input));
        Assert.Equal(originalCompanion, File.ReadAllBytes(companion));
    }

    /// <summary>Missing WAD companions remain an extraction error rather than a successful empty conversion.</summary>
    [Fact]
    public void WadMissingCompanionFailsWithoutOutput()
    {
        var input = Path.Combine(_directory, "fixture.wad");
        var output = Path.Combine(_directory, "output");
        File.WriteAllBytes(input, [0x10]);

        Assert.Throws<FileNotFoundException>(() => ArchiveExtractionOperation.Execute(
            new ArchiveExtractionRequest(input, output, ArchiveExtractionFormat.Wad, 1),
            TestContext.Current.CancellationToken));

        Assert.False(Directory.Exists(output));
        Assert.Equal(new byte[] { 0x10 }, File.ReadAllBytes(input));
    }

    /// <summary>Creates the existing disc tests' small two-file ISO9660 layout without using a production writer.</summary>
    /// <param name="rootFileName">The root entry, including its ISO version suffix or an explicit malformed path.</param>
    /// <returns>A 48 KiB image containing the root, DATA directory and two literal payloads.</returns>
    private static byte[] CreateIso9660(string rootFileName = "HELLO.TXT;1")
    {
        var image = new byte[24 * 2048];
        var primary = image.AsSpan(16 * 2048);
        primary[0] = 1;
        "CD001"u8.CopyTo(primary[1..]);
        primary[6] = 1;
        WriteIsoDirectoryRecord(primary[156..], 20, 2048, true, "\0");
        var terminator = image.AsSpan(17 * 2048);
        terminator[0] = 255;
        "CD001"u8.CopyTo(terminator[1..]);
        var root = image.AsSpan(20 * 2048);
        var offset = WriteIsoDirectoryRecord(root, 20, 2048, true, "\0");
        offset += WriteIsoDirectoryRecord(root[offset..], 20, 2048, true, "\u0001");
        offset += WriteIsoDirectoryRecord(root[offset..], 21, 2048, true, "DATA");
        WriteIsoDirectoryRecord(root[offset..], 22, 13, false, rootFileName);
        var nested = image.AsSpan(21 * 2048);
        offset = WriteIsoDirectoryRecord(nested, 21, 2048, true, "\0");
        offset += WriteIsoDirectoryRecord(nested[offset..], 20, 2048, true, "\u0001");
        WriteIsoDirectoryRecord(nested[offset..], 23, 5, false, "NESTED.BIN;1");
        "Hello, disc!\n"u8.CopyTo(image.AsSpan(22 * 2048));
        new byte[] { 1, 2, 3, 4, 5 }.CopyTo(image.AsSpan(23 * 2048));
        return image;
    }

    /// <summary>Writes one ISO9660 directory record with identical little-endian and big-endian extent fields.</summary>
    /// <param name="target">The borrowed directory span receiving the record.</param>
    /// <param name="extent">The authored extent sector.</param><param name="size">The literal extent length.</param>
    /// <param name="directory">Whether this record names a directory.</param><param name="name">The exact ASCII identifier.</param>
    /// <returns>The even record length for the next directory position.</returns>
    private static int WriteIsoDirectoryRecord(Span<byte> target, uint extent, uint size, bool directory, string name)
    {
        var bytes = Encoding.ASCII.GetBytes(name);
        var length = (33 + bytes.Length + 1) & ~1;
        target[0] = checked((byte)length);
        BinaryPrimitives.WriteUInt32LittleEndian(target[2..], extent);
        BinaryPrimitives.WriteUInt32BigEndian(target[6..], extent);
        BinaryPrimitives.WriteUInt32LittleEndian(target[10..], size);
        BinaryPrimitives.WriteUInt32BigEndian(target[14..], size);
        target[25] = directory ? (byte)2 : (byte)0;
        BinaryPrimitives.WriteUInt16LittleEndian(target[28..], 1);
        BinaryPrimitives.WriteUInt16BigEndian(target[30..], 1);
        target[32] = checked((byte)bytes.Length);
        bytes.CopyTo(target[33..]);
        return length;
    }

    /// <summary>Writes seekable ZIP local headers with alternating stored and deflated payloads.</summary>
    /// <param name="path">The synthetic archive path owned by this test.</param>
    /// <param name="entries">Entry names and bytes in their extraction order.</param>
    private static void WriteZip(string path, params (string Name, byte[] Payload)[] entries)
    {
        using var stream = File.Create(path);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
        for (var index = 0; index < entries.Length; index++)
        {
            var entry = archive.CreateEntry(entries[index].Name,
                index % 2 == 0 ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
            using var payload = entry.Open();
            payload.Write(entries[index].Payload);
        }
    }

    /// <summary>Writes one THUG HED row, preserving the external-file flag in its raw size.</summary>
    /// <param name="writer">The open companion writer.</param>
    /// <param name="name">The archive-relative name.</param>
    /// <param name="offset">The byte offset in the WAD.</param>
    /// <param name="rawSize">The size with any NO_WAD flag.</param>
    private static void WriteThugEntry(BinaryWriter writer, string name, uint offset, uint rawSize)
    {
        writer.Write(offset);
        writer.Write(rawSize);
        writer.Write(Encoding.ASCII.GetBytes(name));
        writer.Write((byte)0);
        while (writer.BaseStream.Position % 4 != 0)
        {
            writer.Write((byte)0);
        }
    }

    /// <summary>Removes only this test's verified synthetic fixture directory, rejecting unexpected paths or links.</summary>
    public void Dispose()
    {
        TestDirectoryCleanup.Delete(_directory, _outputRoot, "archive-operation-");
    }
}
