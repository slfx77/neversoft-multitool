using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.Audio.Gba;

namespace NeversoftMultitool.Tests.Core.Formats.Audio.Gba;

/// <summary>Checks registered GAX WAV publication against the independent title PCM reference and original borrowed-source boundaries.</summary>
/// <param name="paths">The existing assembly fixture locating the single unchanged THPS2 cartridge.</param>
public sealed class GaxConversionOperationTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Pro Skater 2 (2001-6-11, GBA - Final)";
    private const string RomName = "Tony Hawk's Pro Skater 2 (USA, Europe).gba";
    private static readonly byte[] _literalPcm = [0x00, 0x00, 0x00, 0x7F, 0x00, 0x80, 0x00, 0xFF];
    private static readonly int[] _firstTwoOrdinals = [0, 1];
    private static readonly string[] _sampleNames =
    [
        "bank_00_sample_001.wav", "bank_00_sample_002.wav", "bank_00_sample_003.wav", "bank_00_sample_004.wav",
        "bank_00_sample_005.wav", "bank_00_sample_006.wav", "bank_00_sample_007.wav", "bank_00_sample_008.wav"
    ];

    /// <summary>The actual registered operation publishes exact title PCM while prepared bytes retain precedence over source reads.</summary>
    /// <param name="prepared">Whether the ROM is already retained in the request rather than borrowed through its source.</param>
    /// <returns>Completion after literal WAV fields, the independent PCM hash, source ownership and public result shape are checked.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RegisteredTitlePreservesIndependentWaveReferenceAndBorrowedSource(bool prepared)
    {
        var token = TestContext.Current.CancellationToken;
        var rom = await LoadThps2Async();
        var originalHash = SHA256.HashData(rom);
        using var directory = new AudioConversionTestDirectory();
        using var source = new AudioConversionTestSource("original.gba", prepared ? [] : rom);
        var request = new AudioConversionRequest(source, source.EntryName, "GAX", directory.Path, "planned")
        {
            Payload = prepared ? rom : null,
            GaxEntry = TitleEntry()
        };

        var result = await ApplicationOperations.Create().ExecuteAsync<AudioConversionRequest, AudioConvertResult>(
            "audio.convert.gax", request, token);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.False(result.Skipped);
        Assert.Equal(1, result.SamplesWritten);
        Assert.Equal(563312L, result.PcmFrameCount);
        Assert.Equal(18157, result.OutputSampleRate);
        var destination = Assert.Single(Directory.GetFiles(directory.Path));
        Assert.Equal(Path.Combine(directory.Path, "planned.wav"), destination);
        await using var wave = File.OpenRead(destination);
        var header = new byte[44];
        await wave.ReadExactlyAsync(header.AsMemory(), token);
        Assert.Equal("RIFF"u8.ToArray(), header[..4]);
        Assert.Equal("WAVEfmt "u8.ToArray(), header[8..16]);
        Assert.Equal("data"u8.ToArray(), header[36..40]);
        Assert.Equal(1126660u, BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4)));
        Assert.Equal(16u, BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(16)));
        Assert.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(20)));
        Assert.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(22)));
        Assert.Equal(18157u, BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(24)));
        Assert.Equal(36314u, BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(28)));
        Assert.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(32)));
        Assert.Equal((ushort)16, BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(34)));
        Assert.Equal(1126624u, BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(40)));
        Assert.Equal(1126668, wave.Length);
        Assert.Equal("1e524cab4e0580db6ab3f3ca97193dccc2268b635a104e1c9472c2fc580f28e5",
            Convert.ToHexStringLower(await SHA256.HashDataAsync(wave, token)));
        Assert.Equal(prepared ? 0 : 1, source.Reads);
        Assert.Empty(source.CompanionNames);
        Assert.False(source.Disposed);
        Assert.Equal(originalHash, SHA256.HashData(rom));
        using var serialized = JsonDocument.Parse(JsonSerializer.Serialize(result));
        Assert.Equal(["ErrorMessage", "Notice", "SamplesWritten", "Skipped", "Success"],
            serialized.RootElement.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
    }

    /// <summary>Prepared sample metadata resolves its retained literal bytes without rediscovery and preserves default or explicit inspection rates.</summary>
    /// <param name="requestedRate">Zero for the existing catalog rate, or an explicit stored-sample playback rate.</param>
    /// <param name="expectedRate">The exact rate and byte rate required in the published WAV header.</param>
    /// <returns>Completion after literal signed PCM, output planning and borrowed input ownership are checked.</returns>
    [Theory]
    [InlineData(0, 11025)]
    [InlineData(22050, 22050)]
    public async Task RegisteredPreparedSamplePreservesLiteralPcmAndSelectedRate(int requestedRate, int expectedRate)
    {
        var token = TestContext.Current.CancellationToken;
        var (rom, entry, waveSets) = PreparedSample();
        var original = rom.ToArray();
        using var directory = new AudioConversionTestDirectory();
        using var source = new AudioConversionTestSource("original.gba", []);
        var request = new AudioConversionRequest(source, source.EntryName, "GAX", directory.Path, "planned",
            SampleRate: requestedRate)
        {
            Payload = rom,
            GaxEntry = entry,
            GaxWaveSets = waveSets
        };

        var result = await ApplicationOperations.Create().ExecuteAsync<AudioConversionRequest, AudioConvertResult>(
            "audio.convert.gax", request, token);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.False(result.Skipped);
        Assert.Equal(1, result.SamplesWritten);
        Assert.Equal(4L, result.PcmFrameCount);
        Assert.Equal(expectedRate, result.OutputSampleRate);
        var destination = Assert.Single(Directory.GetFiles(directory.Path, "*", SearchOption.AllDirectories));
        Assert.Equal(Path.Combine(directory.Path, "planned.wav"), destination);
        var wave = await File.ReadAllBytesAsync(destination, token);
        Assert.Equal(52, wave.Length);
        Assert.Equal("RIFF"u8.ToArray(), wave[..4]);
        Assert.Equal("WAVEfmt "u8.ToArray(), wave[8..16]);
        Assert.Equal("data"u8.ToArray(), wave[36..40]);
        Assert.Equal(44u, BinaryPrimitives.ReadUInt32LittleEndian(wave.AsSpan(4)));
        Assert.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(wave.AsSpan(20)));
        Assert.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(wave.AsSpan(22)));
        Assert.Equal((uint)expectedRate, BinaryPrimitives.ReadUInt32LittleEndian(wave.AsSpan(24)));
        Assert.Equal((uint)(expectedRate * 2), BinaryPrimitives.ReadUInt32LittleEndian(wave.AsSpan(28)));
        Assert.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(wave.AsSpan(32)));
        Assert.Equal((ushort)16, BinaryPrimitives.ReadUInt16LittleEndian(wave.AsSpan(34)));
        Assert.Equal(8u, BinaryPrimitives.ReadUInt32LittleEndian(wave.AsSpan(40)));
        Assert.Equal(new byte[] { 0x00, 0x00, 0x00, 0x7F, 0x00, 0x80, 0x00, 0xFF }, wave[44..]);
        Assert.Equal(original, rom);
        Assert.Equal(0, source.Reads);
        Assert.Empty(source.CompanionNames);
        Assert.False(source.Disposed);
    }

    /// <summary>An invalid explicit stored-sample rate preserves the existing output when the shared WAV writer rejects it.</summary>
    /// <returns>Completion after the original validation parameter, staged-file cleanup and borrowed source are checked.</returns>
    [Fact]
    public async Task RegisteredPreparedSampleInvalidRatePreservesPriorOutput()
    {
        var token = TestContext.Current.CancellationToken;
        var (rom, entry, waveSets) = PreparedSample();
        var originalRom = rom.ToArray();
        using var directory = new AudioConversionTestDirectory();
        using var source = new AudioConversionTestSource("original.gba", []);
        var destination = Path.Combine(directory.Path, "planned.wav");
        byte[] originalOutput = [0xA1, 0xB2, 0xC3];
        await File.WriteAllBytesAsync(destination, originalOutput, token);
        var request = new AudioConversionRequest(source, source.EntryName, "GAX", directory.Path, "planned",
            SampleRate: -1)
        {
            Payload = rom,
            GaxEntry = entry,
            GaxWaveSets = waveSets
        };

        var failure = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            ApplicationOperations.Create().ExecuteAsync<AudioConversionRequest, AudioConvertResult>(
                "audio.convert.gax", request, token));

        Assert.Equal("sampleRate", failure.ParamName);
        Assert.Equal(originalOutput, await File.ReadAllBytesAsync(destination, token));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path, "*", SearchOption.AllDirectories)));
        Assert.Equal(originalRom, rom);
        Assert.Equal(0, source.Reads);
        Assert.Empty(source.CompanionNames);
        Assert.False(source.Disposed);
    }

    /// <summary>The actual sample CLI retains original names and literal PCM at an explicit rate, rejecting nonpositive rates before replacement.</summary>
    /// <param name="rate">The explicit CLI rate, including its two invalid boundary values.</param>
    /// <returns>Completion after original input bytes, published headers or preserved earlier output are checked.</returns>
    [Theory]
    [InlineData(22050)]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task SampleCliPreservesNamesPcmExplicitRateAndInvalidRateBoundary(int rate)
    {
        var token = TestContext.Current.CancellationToken;
        var (rom, _, _) = PreparedSample();
        using var directory = new AudioConversionTestDirectory();
        var input = Path.Combine(directory.Path, "literal.gba");
        var output = Path.Combine(directory.Path, "samples");
        await File.WriteAllBytesAsync(input, rom, token);
        if (rate <= 0)
        {
            Directory.CreateDirectory(output);
            var destination = Path.Combine(output, "bank_00_sample_001.wav");
            byte[] original = [0xA1, 0xB2, 0xC3];
            await File.WriteAllBytesAsync(destination, original, token);

            var failure = Assert.Throws<ArgumentOutOfRangeException>(() =>
                GbaGaxCommand.Execute(input, output, rate, false, token));

            Assert.Equal("sampleRate", failure.ParamName);
            Assert.Equal(original, await File.ReadAllBytesAsync(destination, token));
            Assert.Equal(destination, Assert.Single(Directory.GetFiles(output, "*", SearchOption.AllDirectories)));
        }
        else
        {
            Assert.Equal(0, GbaGaxCommand.Execute(input, output, rate, false, token));
            var outputs = Directory.GetFiles(output, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();
            Assert.Equal(
                ["bank_00_sample_001.wav", "bank_00_sample_002.wav", "bank_00_sample_003.wav", "bank_00_sample_004.wav",
                 "bank_00_sample_005.wav", "bank_00_sample_006.wav", "bank_00_sample_007.wav", "bank_00_sample_008.wav"],
                outputs.Select(Path.GetFileName));
            foreach (var destination in outputs)
            {
                var wave = await File.ReadAllBytesAsync(destination, token);
                Assert.Equal(52, wave.Length);
                Assert.Equal(22050u, BinaryPrimitives.ReadUInt32LittleEndian(wave.AsSpan(24)));
                Assert.Equal(44100u, BinaryPrimitives.ReadUInt32LittleEndian(wave.AsSpan(28)));
                Assert.Equal(8u, BinaryPrimitives.ReadUInt32LittleEndian(wave.AsSpan(40)));
                Assert.Equal(new byte[] { 0x00, 0x00, 0x00, 0x7F, 0x00, 0x80, 0x00, 0xFF }, wave[44..]);
            }
        }
        Assert.Equal(rom, await File.ReadAllBytesAsync(input, token));
    }

    /// <summary>Unsupported images and stale selected rows retain no-content results without replacing an earlier output.</summary>
    /// <param name="unsupported">Whether the request exports a non-GAX catalog rather than a missing row from the real ROM.</param>
    /// <returns>Completion after result distinctions and absence of new or replaced output are checked.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RegisteredNoContentPreservesPriorOutputAndOriginalResult(bool unsupported)
    {
        var token = TestContext.Current.CancellationToken;
        var rom = unsupported ? new byte[192] : await LoadThps2Async();
        using var directory = new AudioConversionTestDirectory();
        using var source = new AudioConversionTestSource("original.gba", rom);
        var destination = Path.Combine(directory.Path, "planned.wav");
        byte[] original = [0xA1, 0xB2, 0xC3];
        await File.WriteAllBytesAsync(destination, original, token);
        var request = new AudioConversionRequest(source, source.EntryName, "GAX", directory.Path, "planned")
        {
            GaxEntry = unsupported ? null : TitleEntry(999)
        };

        var result = await ApplicationOperations.Create().ExecuteAsync<AudioConversionRequest, AudioConvertResult>(
            "audio.convert.gax", request, token);

        Assert.False(result.Success);
        Assert.Equal(unsupported, result.Skipped);
        Assert.Equal(unsupported ? "Not a GAX Sound Engine ROM" : "No GAX content rendered", result.ErrorMessage);
        Assert.Equal(0, result.SamplesWritten);
        Assert.Null(result.PcmFrameCount);
        Assert.Null(result.OutputSampleRate);
        Assert.Equal(original, await File.ReadAllBytesAsync(destination, token));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path, "*", SearchOption.AllDirectories)));
        Assert.False(Directory.Exists(Path.Combine(directory.Path, "planned")));
        Assert.Equal(1, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Pre-cancellation prevents the registered GAX handler from reading its original source or creating output.</summary>
    /// <returns>Completion after the original token and borrowed-source ownership are checked.</returns>
    [Fact]
    public async Task RegisteredPreCancellationPreventsSourceAccessAndOutput()
    {
        using var directory = new AudioConversionTestDirectory();
        using var source = new AudioConversionTestSource("unopened.gba", []);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();
        var output = Path.Combine(directory.Path, "not-created");
        var request = new AudioConversionRequest(source, source.EntryName, "GAX", output, "planned")
        {
            GaxEntry = TitleEntry()
        };

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ApplicationOperations.Create().ExecuteAsync<AudioConversionRequest, AudioConvertResult>(
                "audio.convert.gax", request, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.False(Directory.Exists(output));
        Assert.Empty(Directory.GetFiles(directory.Path));
    }

    /// <summary>Prepared ROM bytes never remove protection from the original source identity when output aliases that path.</summary>
    /// <returns>Completion after alias admission preserves a tiny protected file without copying or linking the cartridge.</returns>
    [Fact]
    public async Task RegisteredPreparedTitleRejectsProtectedSourceAliasBeforeReplacement()
    {
        var token = TestContext.Current.CancellationToken;
        var rom = await LoadThps2Async();
        using var directory = new AudioConversionTestDirectory();
        var destination = Path.Combine(directory.Path, "planned.wav");
        byte[] original = [0xA1, 0xB2, 0xC3];
        await File.WriteAllBytesAsync(destination, original, token);
        using var source = new AudioConversionTestSource("original.gba", [], destination);
        var request = new AudioConversionRequest(source, source.EntryName, "GAX", directory.Path, "planned")
        {
            Payload = rom,
            GaxEntry = TitleEntry()
        };

        var failure = await Assert.ThrowsAsync<InvalidDataException>(() =>
            ApplicationOperations.Create().ExecuteAsync<AudioConversionRequest, AudioConvertResult>(
                "audio.convert.gax", request, token));

        Assert.Equal("output path aliases, or is byte-identical to, a protected source file", failure.Message);
        Assert.Equal(original, await File.ReadAllBytesAsync(destination, token));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>The whole-catalog route discovers literal stored samples and preserves its default-rate output plan.</summary>
    /// <returns>Completion after every independently expected filename, PCM byte and borrowed input is checked.</returns>
    [Fact]
    public async Task WholeCatalogPreservesLiteralSamplesDefaultRateAndOriginalInput()
    {
        var token = TestContext.Current.CancellationToken;
        var (smallRom, _, _) = PreparedSample();
        var rom = new byte[192];
        smallRom.CopyTo(rom, 0);
        var original = rom.ToArray();
        using var directory = new AudioConversionTestDirectory();
        using var source = new AudioConversionTestSource("original.gba", rom);
        var request = new AudioConversionRequest(source, source.EntryName, "GAX", directory.Path, "planned",
            SampleRate: 22050);

        var result = await ApplicationOperations.Create().ExecuteAsync<AudioConversionRequest, AudioConvertResult>(
            "audio.convert.gax", request, token);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(8, result.SamplesWritten);
        var outputs = Directory.GetFiles(directory.Path, "*", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(_sampleNames, outputs.Select(Path.GetFileName));
        foreach (var destination in outputs)
        {
            Assert.Equal(Path.Combine(directory.Path, "planned"), Path.GetDirectoryName(destination));
            var wave = await File.ReadAllBytesAsync(destination, token);
            Assert.Equal(52, wave.Length);
            Assert.Equal(11025u, BinaryPrimitives.ReadUInt32LittleEndian(wave.AsSpan(24)));
            Assert.Equal(8u, BinaryPrimitives.ReadUInt32LittleEndian(wave.AsSpan(40)));
            Assert.Equal(_literalPcm, wave[44..]);
        }
        Assert.Equal(1, source.Reads);
        Assert.False(source.Disposed);
        Assert.Empty(source.CompanionNames);
        Assert.Equal(original, rom);
    }

    /// <summary>A normally returned no-content cue retains its position and permits the next actual WAV conversion.</summary>
    /// <returns>Completion after ordered result identity, successful counts and exact partial output are checked.</returns>
    [Fact]
    public async Task BatchReturnedFailureRetainsOrderAndAllowsNextPublication()
    {
        var token = TestContext.Current.CancellationToken;
        var (rom, entry, waveSets) = PreparedSample();
        using var directory = new AudioConversionTestDirectory();
        using var source = new AudioConversionTestSource("original.gba", []);
        var completed = new List<(int Index, AudioConvertResult Result)>();
        var results = GbaGaxBatchOperation.Execute(3, (index, jobToken) => AudioConversionOperations.Execute(
            new AudioConversionRequest(source, source.EntryName, "GAX", directory.Path, $"cue_{index}")
            {
                Payload = rom,
                GaxEntry = index == 1 ? entry with { SampleIndex = 999 } : entry,
                GaxWaveSets = waveSets
            }, jobToken), (index, result) => completed.Add((index, result)), token);

        Assert.Equal(3, results.Count);
        Assert.Equal(3, completed.Count);
        for (var index = 0; index < results.Count; index++)
        {
            Assert.Equal(index, results[index].Input);
            Assert.Equal(index, completed[index].Index);
            Assert.Same(completed[index].Result, results[index].Result);
            Assert.Equal(index != 1, results[index].Result.Success);
        }
        Assert.Equal("No GAX content rendered", results[1].Result.ErrorMessage);
        Assert.Equal(0, results[1].Result.SamplesWritten);
        Assert.False(File.Exists(Path.Combine(directory.Path, "cue_1.wav")));
        var outputs = Directory.GetFiles(directory.Path, "*", SearchOption.AllDirectories);
        Assert.Equal(2, outputs.Length);
        foreach (var destination in outputs)
        {
            Assert.Equal(_literalPcm, (await File.ReadAllBytesAsync(destination, token))[44..]);
        }
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>A later original conversion fault leaves earlier confirmed WAV output and accounting intact.</summary>
    /// <returns>Completion after exact error identity, original ordering and preservation of the later destination are checked.</returns>
    [Fact]
    public async Task BatchLaterFailurePreservesEarlierPublicationAndOriginalError()
    {
        var token = TestContext.Current.CancellationToken;
        var (rom, entry, waveSets) = PreparedSample();
        using var directory = new AudioConversionTestDirectory();
        using var source = new AudioConversionTestSource("original.gba", []);
        var request = new AudioConversionRequest(source, source.EntryName, "GAX", directory.Path, "first")
        {
            Payload = rom, GaxEntry = entry, GaxWaveSets = waveSets
        };
        var later = Path.Combine(directory.Path, "later.wav");
        byte[] previous = [0xA1, 0xB2, 0xC3];
        await File.WriteAllBytesAsync(later, previous, token);
        var failure = new IOException("second cue failed");
        var started = new List<int>();
        var completed = new List<(int Index, AudioConvertResult Result)>();

        var observed = Assert.Throws<IOException>(() => GbaGaxBatchOperation.Execute(3, (index, jobToken) =>
        {
            Assert.Equal(token, jobToken);
            started.Add(index);
            if (index == 1)
            {
                throw failure;
            }
            return AudioConversionOperations.Execute(request, jobToken);
        }, (index, result) => completed.Add((index, result)), token));

        Assert.Same(failure, observed);
        Assert.Equal(_firstTwoOrdinals, started);
        var confirmed = Assert.Single(completed);
        Assert.Equal(0, confirmed.Index);
        Assert.True(confirmed.Result.Success, confirmed.Result.ErrorMessage);
        Assert.Equal(1, confirmed.Result.SamplesWritten);
        var wave = await File.ReadAllBytesAsync(Path.Combine(directory.Path, "first.wav"), token);
        Assert.Equal(_literalPcm, wave[44..]);
        Assert.Equal(previous, await File.ReadAllBytesAsync(later, token));
        Assert.Equal(2, Directory.GetFiles(directory.Path, "*", SearchOption.AllDirectories).Length);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Cancellation after a normal WAV publication retains its result and stops only a subsequent cue.</summary>
    /// <param name="finalCue">Whether the canceled publication is the final cue or precedes another planned cue.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BatchCancellationAfterPublicationPreservesFinalCueAccounting(bool finalCue)
    {
        var (rom, entry, waveSets) = PreparedSample();
        using var directory = new AudioConversionTestDirectory();
        using var source = new AudioConversionTestSource("original.gba", []);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var request = new AudioConversionRequest(source, source.EntryName, "GAX", directory.Path, "first")
        {
            Payload = rom, GaxEntry = entry, GaxWaveSets = waveSets
        };
        var started = 0;
        var completed = new List<AudioConvertResult>();
        var returnedCount = 0;
        var failure = Record.Exception(() => returnedCount = GbaGaxBatchOperation.Execute(finalCue ? 1 : 2,
            (index, token) =>
            {
                Assert.Equal(0, index);
                Assert.Equal(cancellation.Token, token);
                started++;
                var result = AudioConversionOperations.Execute(request, token);
                cancellation.Cancel();
                return result;
            }, (_, result) => completed.Add(result), cancellation.Token).Count);

        if (finalCue)
        {
            Assert.Null(failure);
            Assert.Equal(1, returnedCount);
        }
        else
        {
            Assert.Equal(cancellation.Token, Assert.IsAssignableFrom<OperationCanceledException>(failure).CancellationToken);
        }
        Assert.Equal(1, started);
        var confirmed = Assert.Single(completed);
        Assert.True(confirmed.Success, confirmed.ErrorMessage);
        Assert.Equal(1, confirmed.SamplesWritten);
        var destination = Assert.Single(Directory.GetFiles(directory.Path, "*", SearchOption.AllDirectories));
        Assert.Equal(Path.Combine(directory.Path, "first.wav"), destination);
        Assert.Equal(_literalPcm, File.ReadAllBytes(destination)[44..]);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>An empty selection remains inert while pre-cancellation prevents any nonempty cue from accessing its source.</summary>
    /// <param name="count">The number of selected cues, including the original empty CLI selection boundary.</param>
    /// <returns>Completion after source access, callbacks and output admission are excluded for both cases.</returns>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task BatchPreCancellationPreservesEmptySelectionAndPreventsSourceAccess(int count)
    {
        using var directory = new AudioConversionTestDirectory();
        using var source = new AudioConversionTestSource("unopened.gba", []);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();
        var request = new AudioConversionRequest(source, source.EntryName, "GAX", directory.Path, "planned");
        var callbacks = 0;
        var returnedCount = -1;
        var failure = Record.Exception(() => returnedCount = GbaGaxBatchOperation.Execute(count,
            (_, token) => AudioConversionOperations.Execute(request, token), (_, _) => callbacks++, cancellation.Token).Count);

        if (count == 0)
        {
            Assert.Null(failure);
            Assert.Equal(0, returnedCount);
        }
        else
        {
            Assert.Equal(cancellation.Token, Assert.IsAssignableFrom<OperationCanceledException>(failure).CancellationToken);
        }
        Assert.Equal(0, callbacks);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Empty(Directory.GetFiles(directory.Path));
    }

    /// <summary>Provides one literal GAX v1 table with eight four-byte stored samples and matching borrowed metadata.</summary>
    /// <returns>The 160-byte input, selected first sample and original table metadata; no song or engine fixture is synthesized.</returns>
    private static (byte[] Rom, GbaGaxEntry Entry, IReadOnlyList<GbaGaxAudio.GaxWaveSet> WaveSets) PreparedSample()
    {
        var rom = new byte[160];
        "GAX Sound Engine v1.99d"u8.CopyTo(rom);
        var samples = new GbaGaxAudio.GaxSample[8];
        for (var index = 0; index < samples.Length; index++)
        {
            var offset = 128 + index * 4;
            var address = 0x08000000u + (uint)offset;
            BinaryPrimitives.WriteUInt32LittleEndian(rom.AsSpan(40 + index * 8), address);
            BinaryPrimitives.WriteUInt32LittleEndian(rom.AsSpan(44 + index * 8), 4);
            new byte[] { 0x00, 0x7F, 0x80, 0xFF }.CopyTo(rom, offset);
            samples[index] = new GbaGaxAudio.GaxSample(index + 1, address, 4);
        }
        rom[104] = 0xFF; // A non-ROM next record terminates the eight populated slots.
        var entry = new GbaGaxEntry(GbaGaxEntryKind.Sample, 0, -1, 0, 1, "bank_00_sample_001", "PCM8", 11025, 4, null);
        GbaGaxAudio.GaxWaveSet[] waveSets =
        [
            new(0, 32, 8, GbaGaxAudio.GaxPcmEncoding.Signed8, samples)
        ];
        return (rom, entry, waveSets);
    }

    /// <summary>Loads the existing single THPS2 fixture without writing or copying any cartridge file.</summary>
    /// <returns>The private borrowed-ROM test buffer, or an explicit fixture-unavailable skip.</returns>
    private async Task<byte[]> LoadThps2Async()
    {
        var path = paths.FindSampleFile(Build, RomName);
        Assert.SkipWhen(path == null, "THPS2 GBA ROM sample not available");
        return await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);
    }

    /// <summary>Identifies the original title row or an explicit stale song index without synthesizing a test ROM format.</summary>
    /// <param name="index">The existing song index to resolve; zero is the independently referenced title.</param>
    /// <returns>A selected song identity whose actual data and hardware rate remain ROM-owned.</returns>
    private static GbaGaxEntry TitleEntry(int index = 0) =>
        new(GbaGaxEntryKind.Song, index, index, -1, -1, "song_00", "?", 0, 0, null);
}
