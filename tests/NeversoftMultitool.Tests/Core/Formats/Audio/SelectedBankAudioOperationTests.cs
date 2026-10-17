using System.Buffers.Binary;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks registered raw-bank selection while retaining sparse identities, original source ownership and whole-bank defaults.</summary>
public sealed class SelectedBankAudioOperationTests
{
    /// <summary>A selected sparse VAB sample retains its flat name, exact silent PCM and Auto or explicit rate without whole-bank fallback.</summary>
    /// <param name="prepared">Whether the retained bank payload must prevent all original source access.</param>
    /// <param name="rate">The original nonpositive Auto value or explicit positive override.</param>
    /// <param name="expectedRate">The independently authored rate required in the selected WAV header.</param>
    /// <returns>Completion after exact output, bounded source capture and borrowed ownership are checked.</returns>
    [Theory]
    [InlineData(false, 0, 22050)]
    [InlineData(true, -1, 22050)]
    [InlineData(true, 32000, 32000)]
    public async Task RegisteredVabSelectionPreservesSparseIndexRateAndPayloadPrecedence(bool prepared, int rate, int expectedRate)
    {
        var token = TestContext.Current.CancellationToken;
        var bank = CreateBank("VAB");
        var original = bank.ToArray();
        var streamed = bank.Concat(new byte[65_573]).ToArray();
        using var directory = new AudioConversionTestDirectory();
        var output = Path.Combine(directory.Path, "selected");
        using var cursor = new LatePlatformAudioTestStream(streamed, seekable: false)
        {
            BeforeClose = prepared ? null : () => Assert.False(Directory.Exists(output))
        };
        using var source = new WavePassThroughTestSource("original.vab", () => prepared
            ? throw new InvalidOperationException("Prepared selection must not open its source.")
            : cursor);
        var request = new AudioConversionRequest(source, source.EntryName, "VAB", output, "planned", rate)
        {
            BankSampleIndex = 3,
            Payload = prepared ? bank : null
        };

        var result = await ApplicationOperations.Create().ExecuteAsync<AudioConversionRequest, AudioConvertResult>(
            "audio.convert.vab", request, token);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, result.SamplesWritten);
        var destination = Assert.Single(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
        Assert.Equal(Path.Combine(output, "planned_003.wav"), destination);
        AssertWave(await File.ReadAllBytesAsync(destination, token), expectedRate, new byte[112]);
        Assert.Equal(original, bank);
        Assert.Equal(prepared ? 0 : 1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Equal(!prepared, cursor.Closed);
        Assert.Equal(prepared ? 0 : streamed.Length, cursor.BytesRead);
        Assert.Equal(prepared ? 0 : 1, cursor.DisposeAttempts);
        Assert.Equal(0, cursor.MetadataReads);
        if (!prepared)
        {
            Assert.InRange(cursor.MaximumRequestedBytes, 1, 64 * 1024);
        }
    }

    /// <summary>KAT index zero selects only the first authored sample while a null selector preserves the existing whole-bank directory layout.</summary>
    /// <param name="prepared">Whether selected-sample execution borrows prepared bytes instead of opening its source.</param>
    /// <returns>Completion after literal PCM, names, counts and original source ownership are checked on both routes.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RegisteredKatZeroSelectionRemainsDistinctFromWholeBank(bool prepared)
    {
        var token = TestContext.Current.CancellationToken;
        var bank = CreateBank("KAT");
        var original = bank.ToArray();
        using var directory = new AudioConversionTestDirectory();
        var output = Path.Combine(directory.Path, "selected");
        using var cursor = new LatePlatformAudioTestStream(bank, seekable: false)
        {
            BeforeClose = prepared ? null : () => Assert.False(Directory.Exists(output))
        };
        using var source = new WavePassThroughTestSource("original.kat", () => prepared
            ? throw new InvalidOperationException("Prepared selection must not open its source.")
            : cursor);
        var request = new AudioConversionRequest(source, source.EntryName, "KAT", output, "planned", 32000)
        {
            BankSampleIndex = 0,
            Payload = prepared ? bank : null
        };
        var registry = ApplicationOperations.Create();

        var selected = await registry.ExecuteAsync<AudioConversionRequest, AudioConvertResult>(
            "audio.convert.kat", request, token);

        Assert.True(selected.Success, selected.ErrorMessage);
        Assert.Equal(1, selected.SamplesWritten);
        var destination = Assert.Single(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
        Assert.Equal(Path.Combine(output, "planned_000.wav"), destination);
        AssertWave(await File.ReadAllBytesAsync(destination, token), 16000, [0x34, 0x12, 0xCC, 0xED]);
        Assert.Equal(prepared ? 0 : 1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Equal(!prepared, cursor.Closed);
        Assert.Equal(prepared ? 0 : bank.Length, cursor.BytesRead);
        Assert.Equal(prepared ? 0 : 1, cursor.DisposeAttempts);
        Assert.Equal(0, cursor.MetadataReads);
        using var wholeSource = new WavePassThroughTestSource("original.kat", () => new MemoryStream(bank, writable: false));
        var wholeOutput = Path.Combine(directory.Path, "whole");
        var whole = await registry.ExecuteAsync<AudioConversionRequest, AudioConvertResult>(
            "audio.convert.kat", request with
            {
                Source = wholeSource,
                OutputDirectory = wholeOutput,
                BankSampleIndex = null,
                Payload = null
            }, token);

        Assert.True(whole.Success, whole.ErrorMessage);
        Assert.Equal(2, whole.SamplesWritten);
        var files = Directory.GetFiles(wholeOutput, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { Path.Combine(wholeOutput, "planned", "000.wav"), Path.Combine(wholeOutput, "planned", "001.wav") }, files);
        AssertWave(await File.ReadAllBytesAsync(files[0], token), 16000, [0x34, 0x12, 0xCC, 0xED]);
        AssertWave(await File.ReadAllBytesAsync(files[1], token), 16000, [0x45, 0x23, 0xBB, 0xDC]);
        Assert.Equal(1, wholeSource.Opens);
        Assert.Equal(0, wholeSource.Reads);
        Assert.False(wholeSource.Disposed);
        Assert.Equal(original, bank);
    }

    /// <summary>Invalid identities and empty selected entries retain the legacy null outcome instead of falling back to an otherwise playable whole bank.</summary>
    /// <param name="format">The original raw-bank interpretation.</param>
    /// <param name="index">An invalid or empty native sample index.</param>
    /// <returns>Completion after no output or whole-bank fallback is admitted.</returns>
    [Theory]
    [InlineData("VAB", 0)]
    [InlineData("VAB", 2)]
    [InlineData("KAT", -1)]
    [InlineData("KAT", 1)]
    public async Task RegisteredMissingSelectionNeverFallsBackToWholeBank(string format, int index)
    {
        var bank = CreateBank(format);
        if (format == "KAT")
        {
            bank.AsSpan(bank.Length - 4).Clear();
        }
        using var directory = new AudioConversionTestDirectory();
        var output = Path.Combine(directory.Path, "not-created");
        using var cursor = new LatePlatformAudioTestStream(bank, seekable: false);
        using var source = new WavePassThroughTestSource("original." + format.ToLowerInvariant(), () => cursor);
        var request = new AudioConversionRequest(source, source.EntryName, format, output, "planned") { BankSampleIndex = index };

        var result = await ApplicationOperations.Create().ExecuteAsync<AudioConversionRequest, AudioConvertResult>(
            "audio.convert." + format.ToLowerInvariant(), request, TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal(0, result.SamplesWritten);
        Assert.Null(result.ErrorMessage);
        Assert.False(Directory.Exists(output));
        Assert.Empty(Directory.GetFiles(directory.Path));
        Assert.True(cursor.Closed);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Pre-canceled raw selection retains its token without opening, materializing or taking ownership of the source.</summary>
    /// <param name="format">The registered raw-bank route.</param>
    /// <returns>Completion after source and output admission remain untouched.</returns>
    [Theory]
    [InlineData("VAB")]
    [InlineData("KAT")]
    public async Task RegisteredPreCancellationPreventsSelectedSourceAccess(string format)
    {
        using var directory = new AudioConversionTestDirectory();
        using var source = new WavePassThroughTestSource("unopened." + format.ToLowerInvariant(), () =>
            throw new InvalidOperationException("Canceled selection must not open its source."));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();
        var output = Path.Combine(directory.Path, "not-created");
        var request = new AudioConversionRequest(source, source.EntryName, format, output, "planned")
        {
            BankSampleIndex = format == "VAB" ? 3 : 0
        };

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ApplicationOperations.Create().ExecuteAsync<AudioConversionRequest, AudioConvertResult>(
                "audio.convert." + format.ToLowerInvariant(), request, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.False(Directory.Exists(output));
        Assert.Empty(Directory.GetFiles(directory.Path));
    }

    /// <summary>A failed original cursor close blocks selected output and exposes the same retryable retirement owner through the registered operation.</summary>
    /// <param name="format">The existing VAB or KAT source-capture route.</param>
    /// <returns>Completion after an explicit retry closes the retained cursor without transferring its source ownership.</returns>
    [Theory]
    [InlineData("VAB")]
    [InlineData("KAT")]
    public async Task RegisteredCloseFailureRetainsOriginalOwnerBeforeSelectedOutput(string format)
    {
        using var directory = new AudioConversionTestDirectory();
        var output = Path.Combine(directory.Path, "not-created");
        var failure = new IOException("Original selected-bank cursor remains open.");
        using var cursor = new LatePlatformAudioTestStream(CreateBank(format), seekable: false)
        {
            CloseFailure = failure,
            CloseFailuresRemaining = 1
        };
        using var source = new WavePassThroughTestSource("original." + format.ToLowerInvariant(), () => cursor);
        var request = new AudioConversionRequest(source, source.EntryName, format, output, "planned")
        {
            BankSampleIndex = format == "VAB" ? 3 : 0
        };

        var actual = await Assert.ThrowsAsync<IOException>(() =>
            ApplicationOperations.Create().ExecuteAsync<AudioConversionRequest, AudioConvertResult>(
                "audio.convert." + format.ToLowerInvariant(), request, TestContext.Current.CancellationToken));

        Assert.Same(failure, actual);
        Assert.Same(cursor, actual.Data["AudioSourceInput.InputRetirement"]);
        Assert.False(cursor.Closed);
        Assert.Equal(1, cursor.DisposeAttempts);
        Assert.False(Directory.Exists(output));
        Assert.Empty(Directory.GetFiles(directory.Path));
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        var retirement = AudioSourceInput.GetRetirement(actual);
        Assert.NotNull(retirement);
        await retirement.DisposeAsync();
        Assert.True(cursor.Closed);
        Assert.Equal(2, cursor.DisposeAttempts);
    }

    /// <summary>Uses the existing tiny bank builders with sparse VAB rates or two distinct literal PCM16 KAT samples.</summary>
    /// <param name="format">The one original bank layout requested by the test.</param>
    /// <returns>The small authored bank; no game corpus or parser-generated expectation is used.</returns>
    private static byte[] CreateBank(string format)
    {
        if (format == "KAT")
        {
            return SfxTestBuilder.CreateKat([0x1234, 0x2345], [4, 4], 16000);
        }
        var bank = SfxTestBuilder.CreateVab([16, 0, 32]);
        const int toneTableOffset = 0x20 + 128 * 16;
        bank[toneTableOffset + 2 * 32 + 4] = 72;
        return bank;
    }

    /// <summary>Checks the complete selected PCM and the literal mono PCM16 WAV framing independently from either decoder entry point.</summary>
    /// <param name="wave">The actual published file bytes.</param>
    /// <param name="rate">The authored or explicitly requested rate.</param>
    /// <param name="pcm">The independently expected little-endian signed sample bytes.</param>
    private static void AssertWave(byte[] wave, int rate, byte[] pcm)
    {
        Assert.Equal(44 + pcm.Length, wave.Length);
        Assert.Equal("RIFF"u8.ToArray(), wave[..4]);
        Assert.Equal("WAVEfmt "u8.ToArray(), wave[8..16]);
        Assert.Equal("data"u8.ToArray(), wave[36..40]);
        Assert.Equal((uint)(36 + pcm.Length), BinaryPrimitives.ReadUInt32LittleEndian(wave.AsSpan(4)));
        Assert.Equal(16u, BinaryPrimitives.ReadUInt32LittleEndian(wave.AsSpan(16)));
        Assert.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(wave.AsSpan(20)));
        Assert.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(wave.AsSpan(22)));
        Assert.Equal((uint)rate, BinaryPrimitives.ReadUInt32LittleEndian(wave.AsSpan(24)));
        Assert.Equal((uint)(rate * 2), BinaryPrimitives.ReadUInt32LittleEndian(wave.AsSpan(28)));
        Assert.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(wave.AsSpan(32)));
        Assert.Equal((ushort)16, BinaryPrimitives.ReadUInt16LittleEndian(wave.AsSpan(34)));
        Assert.Equal((uint)pcm.Length, BinaryPrimitives.ReadUInt32LittleEndian(wave.AsSpan(40)));
        Assert.Equal(pcm, wave[44..]);
    }
}
