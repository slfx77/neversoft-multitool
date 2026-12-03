using System.Buffers.Binary;
using System.CommandLine;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Gob;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.Nds;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Texture.Nds;

/// <summary>Checks shared DS output against actual CLI and GUI-operation callers without game-corpus dependencies.</summary>
public sealed class NdsTextureOutputTests : IDisposable
{
    private const uint FirstPixelId = 0x00025398;
    private const uint SecondPixelId = 0x0021fcbb;
    private const string BankName = "00b00447.textureinfo.bin";
    private const string FirstOutput = "00b00447.textureinfo_000_00025398.png";
    private const string SecondOutput = "00b00447.textureinfo_001_0021fcbb.png";
    private readonly string _outputRoot;
    private readonly string _directory;

    /// <summary>Creates a bounded synthetic fixture directory under the current checkout's TestOutput folder.</summary>
    public NdsTextureOutputTests()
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
        _directory = Path.Combine(_outputRoot, "nmt-nds-output-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    /// <summary>Both real callers preserve ordered names and pixels, and overwrite the same existing output names.</summary>
    [Fact]
    public void CommandAndOperationWriteIdenticalNamedPixelsAndRetainOverwritePolicy()
    {
        var input = CreateContainer();
        var cliOutput = Path.Combine(_directory, "cli");
        var guiOutput = Path.Combine(_directory, "gui");
        Assert.Equal(0, NdsTextureCommand.Execute(input, cliOutput, true, TestContext.Current.CancellationToken));
        var backend = ArchiveAssetBackend.TryOpen(input);
        Assert.NotNull(backend);
        using var owner = backend.FileSystem;
        var source = new ArchiveAssetSource(backend, owner.Entries[0]);
        var request = new TextureExtractionRequest(source, BankName, BankName, TextureFileFormat.NdsTextureBank,
            guiOutput, false, false, false);

        var result = TextureExtractionOperation.Execute(request, TestContext.Current.CancellationToken);

        Assert.Equal(new TextureExtractionResult(2, 2, false, true), result);
        var expected = new[] { FirstOutput, SecondOutput };
        Assert.Equal(expected, Directory.GetFiles(cliOutput).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal(expected, Directory.GetFiles(guiOutput).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        foreach (var name in expected)
        {
            Assert.Equal(File.ReadAllBytes(Path.Combine(cliOutput, name)), File.ReadAllBytes(Path.Combine(guiOutput, name)));
        }

        using (var red = Image.Load<Rgba32>(Path.Combine(guiOutput, FirstOutput)))
        using (var green = Image.Load<Rgba32>(Path.Combine(guiOutput, SecondOutput)))
        {
            Assert.Equal((8, 8), (red.Width, red.Height));
            Assert.Equal(new Rgba32(255, 0, 0, 255), red[0, 0]);
            Assert.Equal(new Rgba32(0, 255, 0, 255), green[7, 7]);
        }

        File.WriteAllBytes(Path.Combine(cliOutput, FirstOutput), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(guiOutput, FirstOutput), [4, 5, 6]);
        Assert.Equal(0, NdsTextureCommand.Execute(input, cliOutput, false, TestContext.Current.CancellationToken));
        Assert.Equal(result, TextureExtractionOperation.Execute(request, TestContext.Current.CancellationToken));
        Assert.Equal(File.ReadAllBytes(Path.Combine(cliOutput, FirstOutput)), File.ReadAllBytes(Path.Combine(guiOutput, FirstOutput)));
        Assert.Equal(2, Directory.GetFiles(guiOutput).Length);
        Assert.Equal(BankName, source.EntryName);
        Assert.NotEmpty(source.ReadBytes());
    }

    /// <summary>Ordinary image export resolves the same bank through a GOB/GFC pair or loose companion files.</summary>
    [Fact]
    public async Task OrdinaryImageExportsTheSameBankFromArchiveAndLooseFiles()
    {
        var input = CreateContainer();
        var cliOutput = Path.Combine(_directory, "archive");
        var selectedOutput = Path.Combine(_directory, "selected");
        var looseOutput = Path.Combine(_directory, "loose");
        var looseBank = Path.Combine(_directory, BankName);
        var token = TestContext.Current.CancellationToken;

        var backend = ArchiveAssetBackend.TryOpen(input);
        Assert.NotNull(backend);
        using (var owner = backend.FileSystem)
        {
            var bankEntry = Assert.Single(backend.Entries, entry => entry.Name == BankName);
            await File.WriteAllBytesAsync(looseBank, new ArchiveAssetSource(backend, bankEntry).ReadBytes(), token);
        }

        var firstCompanion = Path.Combine(_directory, NdsTextureCompanions.TexelName(FirstPixelId));
        await File.WriteAllBytesAsync(firstCompanion, CreatePixels(0x801f), token);
        var secondCompanion = Path.Combine(_directory, NdsTextureCompanions.TexelName(SecondPixelId));
        Assert.Equal(1, ImageCommand.Execute(looseBank, looseOutput, false, token));
        Assert.False(Directory.Exists(looseOutput));
        await File.WriteAllBytesAsync(secondCompanion, CreatePixels(0x83e0), token);

        Assert.Equal(0, ImageCommand.Execute(input, cliOutput, false, token));
        Assert.Equal(0, ImageCommand.Execute(looseBank, looseOutput, false, token));
        var selected = ImageCommand.Create().Parse([input, "--entry", BankName.ToUpperInvariant(), "-o", selectedOutput]);
        Assert.Empty(selected.Errors);
        Assert.Equal(0, await selected.InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false }, token));

        var bankDirectory = BankName + "_images";
        var expectedNames = new[] { FirstOutput, SecondOutput };
        Assert.Equal(expectedNames, Directory.GetFiles(cliOutput, "*.png", SearchOption.AllDirectories)
            .Select(Path.GetFileName).Order(StringComparer.Ordinal));
        foreach (var name in expectedNames)
        {
            var png = await File.ReadAllBytesAsync(Path.Combine(cliOutput, "main.gob", bankDirectory, name), token);
            Assert.Equal(png, await File.ReadAllBytesAsync(Path.Combine(selectedOutput, "main.gob", bankDirectory, name), token));
            Assert.Equal(png, await File.ReadAllBytesAsync(Path.Combine(looseOutput, bankDirectory, name), token));
        }
    }

    /// <summary>The CLI skips unsupported records while the GUI operation still throws after retaining prior output.</summary>
    [Fact]
    public void UnsupportedRecordKeepsCliPartialSuccessAndGuiFailFast()
    {
        var input = CreateContainer(NdsTextureFormat.Compressed4X4);
        var cliOutput = Path.Combine(_directory, "cli");
        var guiOutput = Path.Combine(_directory, "gui");
        Assert.Equal(0, NdsTextureCommand.Execute(input, cliOutput, true, TestContext.Current.CancellationToken));
        var backend = ArchiveAssetBackend.TryOpen(input);
        Assert.NotNull(backend);
        using var owner = backend.FileSystem;
        var source = new ArchiveAssetSource(backend, owner.Entries[0]);

        var error = Assert.Throws<InvalidDataException>(() => TextureExtractionOperation.Execute(
            new TextureExtractionRequest(source, BankName, BankName, TextureFileFormat.NdsTextureBank,
                guiOutput, false, false, false), TestContext.Current.CancellationToken));

        Assert.Contains("second palette-index block", error.Message, StringComparison.Ordinal);
        Assert.Equal(FirstOutput, Path.GetFileName(Assert.Single(Directory.GetFiles(cliOutput))));
        Assert.Equal(FirstOutput, Path.GetFileName(Assert.Single(Directory.GetFiles(guiOutput))));
        Assert.Equal(File.ReadAllBytes(Path.Combine(cliOutput, FirstOutput)), File.ReadAllBytes(Path.Combine(guiOutput, FirstOutput)));
    }

    /// <summary>Both caller-specific validation paths reject an entire bank when a companion has the wrong size.</summary>
    [Fact]
    public void WrongCompanionLengthRejectsBankBeforeAnyRecordIsWritten()
    {
        var input = CreateContainer(wrongLength: true);
        var cliOutput = Path.Combine(_directory, "cli");
        var guiOutput = Path.Combine(_directory, "gui");
        Assert.Equal(1, NdsTextureCommand.Execute(input, cliOutput, false, TestContext.Current.CancellationToken));
        Assert.Empty(Directory.GetFiles(cliOutput));
        var backend = ArchiveAssetBackend.TryOpen(input);
        Assert.NotNull(backend);
        using var owner = backend.FileSystem;

        var result = TextureExtractionOperation.Execute(new TextureExtractionRequest(
            new ArchiveAssetSource(backend, owner.Entries[0]), BankName, BankName, TextureFileFormat.NdsTextureBank,
            guiOutput, false, false, false), TestContext.Current.CancellationToken);

        Assert.Equal(new TextureExtractionResult(0, 0, false, false), result);
        Assert.False(Directory.Exists(guiOutput));
    }

    /// <summary>The direct CLI entry still creates its destination before observing cancellation at the first bank.</summary>
    [Fact]
    public void CommandCancellationPreservesExistingBankAdmissionBoundary()
    {
        var input = CreateContainer();
        var output = Path.Combine(_directory, "cancelled");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var error = Assert.Throws<OperationCanceledException>(() =>
            NdsTextureCommand.Execute(input, output, false, cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.True(Directory.Exists(output));
        Assert.Empty(Directory.GetFiles(output));
    }

    /// <summary>Missing and truncated companions retain distinct counts, indexes and failure objects.</summary>
    [Fact]
    public void MissingAndTruncatedRecordsDoNotRenumberSuccessfulOutputs()
    {
        var output = Path.Combine(_directory, "partial");
        Directory.CreateDirectory(output);
        var error = new EndOfStreamException("truncated companion");
        var skipped = new List<(uint Id, Exception Error)>();
        var writes = new List<string>();
        NdsTextureEntry[] entries = [CreateEntry(1), CreateEntry(2), CreateEntry(3)];

        var result = NdsTextureOutput.WritePngs(entries,
            id => id switch { 1 => null, 2 => throw error, _ => CreatePixels(0x801f) },
            output, "bank", skipUnsupported: true,
            onWritten: (_, path) => writes.Add(Path.GetFileName(path)),
            onSkipped: (entry, failure) => skipped.Add((entry.PixelId, failure)));

        Assert.Equal(new NdsTextureOutputResult(1, 1, 1), result);
        Assert.Equal("bank_002_00000003.png", Assert.Single(writes));
        Assert.Equal(2u, Assert.Single(skipped).Id);
        Assert.Same(error, skipped[0].Error);
        Assert.Single(Directory.GetFiles(output));
    }

    /// <summary>Recovery does not swallow ordinary I/O or foreign cancellation, and completed files remain intact.</summary>
    /// <param name="cancellation">Whether the reader fails with cancellation instead of an I/O error.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnrecoverableReadPreservesExceptionAndEarlierOutput(bool cancellation)
    {
        var output = Path.Combine(_directory, "unrecoverable");
        Directory.CreateDirectory(output);
        Exception failure = cancellation ? new OperationCanceledException("foreign") : new IOException("unreadable");
        var observed = Record.Exception(() => NdsTextureOutput.WritePngs([CreateEntry(1), CreateEntry(2)],
            id => id == 1 ? CreatePixels(0x801f) : throw failure,
            output, "bank", skipUnsupported: true));

        Assert.Same(failure, observed);
        Assert.Equal("bank_000_00000001.png", Path.GetFileName(Assert.Single(Directory.GetFiles(output))));
    }

    /// <summary>Recoverable reporting errors retain the CLI's already-written count and its later skip notification.</summary>
    [Fact]
    public void RecoverableWrittenObserverFailureDoesNotEraseCompletedOutput()
    {
        var output = Path.Combine(_directory, "reporting");
        Directory.CreateDirectory(output);
        var failure = new InvalidDataException("reporting failure");
        Exception? skipped = null;

        var result = NdsTextureOutput.WritePngs([CreateEntry(1)], _ => CreatePixels(0x801f), output, "bank",
            skipUnsupported: true, onWritten: (_, _) => throw failure, onSkipped: (_, error) => skipped = error);

        Assert.Equal(new NdsTextureOutputResult(1, 0, 1), result);
        Assert.Same(failure, skipped);
        Assert.Single(Directory.GetFiles(output));
    }

    /// <summary>Builds a small real stored GOB/GFC pair containing one bank and its two recognized texel names.</summary>
    /// <param name="secondFormat">The second record's format, allowing an unsupported record after a valid one.</param>
    /// <param name="wrongLength">Whether the second companion violates the bank's declared texel length.</param>
    /// <returns>The GOB path; all generated files remain inside this test's bounded directory.</returns>
    private string CreateContainer(NdsTextureFormat secondFormat = NdsTextureFormat.Direct16, bool wrongLength = false)
    {
        var first = CreateEntry(FirstPixelId);
        var second = CreateEntry(SecondPixelId, secondFormat);
        var bank = new byte[8 + 2 * 28];
        BinaryPrimitives.WriteUInt16LittleEndian(bank, 2);
        NdsTextureEntry[] records = [first, second];
        for (var index = 0; index < records.Length; index++)
        {
            var record = records[index];
            var offset = 8 + index * 28;
            BinaryPrimitives.WriteUInt32LittleEndian(bank.AsSpan(offset), record.PixelId);
            BinaryPrimitives.WriteUInt32LittleEndian(bank.AsSpan(offset + 4), (uint)record.PixelBytes);
            BinaryPrimitives.WriteUInt32LittleEndian(bank.AsSpan(offset + 8), record.TexImageParam);
        }

        var secondPixels = secondFormat == NdsTextureFormat.Direct16 ? CreatePixels(0x83e0) : new byte[second.PixelBytes];
        if (wrongLength)
        {
            secondPixels = secondPixels[..^1];
        }

        (string Name, byte[] Bytes)[] files =
        [
            (BankName, bank),
            (NdsTextureCompanions.TexelName(first.PixelId), CreatePixels(0x801f)),
            (NdsTextureCompanions.TexelName(second.PixelId), secondPixels)
        ];
        var gob = files.SelectMany(static file => file.Bytes).ToArray();
        var gfc = new byte[16 + files.Length * 32];
        BinaryPrimitives.WriteUInt32BigEndian(gfc, GobIndex.Magic);
        BinaryPrimitives.WriteUInt32BigEndian(gfc.AsSpan(4), (uint)gob.Length);
        BinaryPrimitives.WriteUInt32BigEndian(gfc.AsSpan(8), (uint)files.Length);
        BinaryPrimitives.WriteUInt32BigEndian(gfc.AsSpan(12), (uint)files.Length);
        var dataOffset = 0;
        for (var index = 0; index < files.Length; index++)
        {
            var (name, bytes) = files[index];
            var chunkOffset = 16 + index * 16;
            BinaryPrimitives.WriteUInt32BigEndian(gfc.AsSpan(chunkOffset), (uint)bytes.Length);
            BinaryPrimitives.WriteUInt32BigEndian(gfc.AsSpan(chunkOffset + 4), (uint)dataOffset);
            BinaryPrimitives.WriteUInt16BigEndian(gfc.AsSpan(chunkOffset + 10), GobIndex.ChainEnd);
            gfc[chunkOffset + 12] = GobCodec.Stored;
            BinaryPrimitives.WriteUInt32BigEndian(gfc.AsSpan(16 + files.Length * 16 + index * 4), GobCodec.Adler0(bytes));
            var fileOffset = 16 + files.Length * 20 + index * 12;
            var key = GobNames.Hash(".\\" + name);
            Assert.Equal(".\\" + name, GobNames.TryResolve(key));
            BinaryPrimitives.WriteUInt32BigEndian(gfc.AsSpan(fileOffset), key);
            BinaryPrimitives.WriteUInt32BigEndian(gfc.AsSpan(fileOffset + 4), (uint)bytes.Length);
            BinaryPrimitives.WriteUInt32BigEndian(gfc.AsSpan(fileOffset + 8), (uint)index);
            dataOffset += bytes.Length;
        }

        var path = Path.Combine(_directory, "main.gob");
        File.WriteAllBytes(path, gob);
        File.WriteAllBytes(Path.Combine(_directory, "main.gfc"), gfc);
        return path;
    }

    /// <summary>Creates a smallest-size DS record without palettes for direct pixels or the rejected 4x4 format.</summary>
    /// <param name="id">The companion pixel identifier.</param>
    /// <param name="format">The desired decoder branch.</param>
    /// <returns>An eight-by-eight record whose declared byte count matches its format.</returns>
    private static NdsTextureEntry CreateEntry(uint id, NdsTextureFormat format = NdsTextureFormat.Direct16)
    {
        return new(id, 8 * 8 * NdsTextureBank.BitsPerTexel(format) / 8, (uint)format << 26,
            format, 8, 8, false, []);
    }

    /// <summary>Encodes an opaque solid DS direct-color texture.</summary>
    /// <param name="value">The BGR555 color and bit-15 alpha value for every texel.</param>
    /// <returns>The 128-byte eight-by-eight texel payload.</returns>
    private static byte[] CreatePixels(ushort value)
    {
        var pixels = new byte[128];
        for (var offset = 0; offset < pixels.Length; offset += 2)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(pixels.AsSpan(offset), value);
        }

        return pixels;
    }

    /// <summary>Deletes only this fixture's TestOutput directory after verifying its parent and name.</summary>
    public void Dispose()
    {
        TestDirectoryCleanup.Delete(_directory, _outputRoot, "nmt-nds-output-");
    }
}
