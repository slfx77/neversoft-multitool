// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks source-backed single-cue previews against existing array mapping and literal PCM expectations.</summary>
public sealed class SfxSourcePreviewTests
{
    /// <summary>Fragmented forward inputs preserve the original tone-selected VAG, tuned rate and complete WAV.</summary>
    /// <param name="note">The original cue MIDI note.</param>
    /// <param name="shift">The original tone-table fractional pitch shift.</param>
    /// <param name="expectedRate">The independently calculated, rounded playback rate.</param>
    [Theory]
    [InlineData(60, 0, 44100)]
    [InlineData(72, 0, 88200)]
    [InlineData(60, 64, 42845)]
    public async Task VabToneSelectionPreservesRateNameAndWholeWave(int note, int shift, int expectedRate)
    {
        using var output = new AudioConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var bank = CreateVab();
        bank[0x820 + 32 + 5] = (byte)shift;
        var cues = SfxTestBuilder.CreateSfx([0], [1], note: (byte)note);
        var expected = SfxExtractor.ExtractSingleToWav(cues, "planned", 0,
            new SfxExtractor.SfxBankBytes(bank, "VAB"), Path.Combine(output.Path, "array"));
        Assert.NotNull(expected);
        var actualDirectory = Path.Combine(output.Path, "source");
        using var bankCursor = new BinkProbeTestStream(bank, bank.Length, maximumRead: 3, seekable: false);
        using var cueCursor = new BinkProbeTestStream(cues, cues.Length, maximumRead: 1, seekable: false);
        using var bankSource = new WavePassThroughTestSource("original.vab", () => bankCursor);
        using var cueSource = new WavePassThroughTestSource("original.sfx", () =>
        {
            Assert.True(bankCursor.Closed);
            Assert.False(Directory.Exists(actualDirectory));
            return cueCursor;
        });

        var actual = SfxExtractor.ExtractSingleSourceToWav(cueSource, "planned", 0, bankSource,
            "VAB", actualDirectory, token);

        Assert.Equal(Path.Combine(actualDirectory, "planned_002.wav"), actual);
        Assert.NotNull(actual);
        var wave = await File.ReadAllBytesAsync(actual, token);
        Assert.Equal(await File.ReadAllBytesAsync(expected, token), wave);
        Assert.Equal(expectedRate, BinaryPrimitives.ReadInt32LittleEndian(wave.AsSpan(24, 4)));
        Assert.Equal(56 * sizeof(short), BinaryPrimitives.ReadInt32LittleEndian(wave.AsSpan(40, 4)));
        for (var frame = 0; frame < 56; frame++)
        {
            Assert.Equal(4096, BinaryPrimitives.ReadInt16LittleEndian(wave.AsSpan(44 + frame * 2, 2)));
        }
        Assert.Equal(bank.Length, bankCursor.BytesRead);
        Assert.Equal(cues.Length, cueCursor.BytesRead);
        Assert.True(cueCursor.Closed);
        Assert.Equal(1, bankCursor.DisposeCount);
        Assert.Equal(1, cueCursor.DisposeCount);
        Assert.Equal(1, bankSource.Opens);
        Assert.Equal(1, cueSource.Opens);
        Assert.Equal(0, bankSource.Reads);
        Assert.Equal(0, cueSource.Reads);
        Assert.False(bankSource.Disposed);
        Assert.False(cueSource.Disposed);
    }

    /// <summary>KAT direct and conservative fallback rules retain zero-based identities and authored literal PCM.</summary>
    /// <param name="fallback">Whether an unmappable category requests the existing full-bank fallback.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KatDirectAndFallbackKeepOriginalCueIdentityAndPcm(bool fallback)
    {
        using var output = new AudioConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var bank = CreateKat();
        var cues = fallback ? SfxTestBuilder.CreateSfx([127], [1]) : SfxTestBuilder.CreateSfx([1, 1]);
        var cueIndex = 1;
        var expected = SfxExtractor.ExtractSingleToWav(cues, "planned", cueIndex,
            new SfxExtractor.SfxBankBytes(bank, "KAT"), Path.Combine(output.Path, "array"));
        Assert.NotNull(expected);
        using var bankCursor = new BinkProbeTestStream(bank, bank.Length, maximumRead: 7, seekable: false);
        using var cueCursor = new BinkProbeTestStream(cues, cues.Length, maximumRead: 3, seekable: false);
        using var bankSource = new WavePassThroughTestSource("original.kat", () => bankCursor);
        using var cueSource = new WavePassThroughTestSource("original.sfx", () => cueCursor);
        var actualDirectory = Path.Combine(output.Path, "source");

        var actual = SfxExtractor.ExtractSingleSourceToWav(cueSource, "planned", cueIndex,
            bankSource, "KAT", actualDirectory, token);

        Assert.Equal(Path.Combine(actualDirectory, "planned_001.wav"), actual);
        Assert.NotNull(actual);
        var wave = await File.ReadAllBytesAsync(actual, token);
        Assert.Equal(await File.ReadAllBytesAsync(expected, token), wave);
        Assert.Equal(16000, BinaryPrimitives.ReadInt32LittleEndian(wave.AsSpan(24, 4)));
        Assert.Equal(new byte[] { 222, 0, 34, 255 }, wave[44..]);
        Assert.Equal(bank.Length, bankCursor.BytesRead);
        Assert.Equal(cues.Length, cueCursor.BytesRead);
        Assert.True(bankCursor.Closed);
        Assert.True(cueCursor.Closed);
        Assert.Equal(1, bankSource.Opens);
        Assert.Equal(1, cueSource.Opens);
        Assert.Equal(0, bankSource.Reads);
        Assert.Equal(0, cueSource.Reads);
    }

    /// <summary>Unresolved VAB cues retain one-based full-bank fallback rather than treating the cue ordinal as a sample.</summary>
    [Fact]
    public async Task VabFallbackPreservesOneBasedBankIndex()
    {
        using var output = new AudioConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var bank = CreateVab();
        var cues = SfxTestBuilder.CreateSfx([127]);
        var expected = SfxExtractor.ExtractSingleToWav(cues, "fallback", 2,
            new SfxExtractor.SfxBankBytes(bank, "VAB"), Path.Combine(output.Path, "array"));
        Assert.NotNull(expected);
        using var bankSource = new WavePassThroughTestSource("original.vab", () => new MemoryStream(bank, false));
        using var cueSource = new WavePassThroughTestSource("original.sfx", () => new MemoryStream(cues, false));

        var actual = SfxExtractor.ExtractSingleSourceToWav(cueSource, "fallback", 2, bankSource,
            "VAB", Path.Combine(output.Path, "source"), token);

        Assert.NotNull(actual);
        Assert.Equal("fallback_002.wav", Path.GetFileName(actual));
        Assert.Equal(await File.ReadAllBytesAsync(expected, token), await File.ReadAllBytesAsync(actual, token));
        Assert.Equal(1, bankSource.Opens);
        Assert.Equal(0, bankSource.Reads);
        Assert.Equal(0, cueSource.Reads);
    }

    /// <summary>The bank captured before sheet opening remains the only metadata and PCM source after the original changes.</summary>
    [Fact]
    public async Task CapturedBankRemainsStableThroughFreshCueResolution()
    {
        using var output = new AudioConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var bank = CreateVab();
        var cues = SfxTestBuilder.CreateSfx([0], [1]);
        var expected = SfxExtractor.ExtractSingleToWav(cues, "stable", 0,
            new SfxExtractor.SfxBankBytes(bank, "VAB"), Path.Combine(output.Path, "array"));
        Assert.NotNull(expected);
        using var bankCursor = new LatePlatformAudioTestStream(bank, seekable: false);
        using var bankSource = new WavePassThroughTestSource("original.vab", () => bankCursor);
        using var cueSource = new WavePassThroughTestSource("original.sfx", () =>
        {
            Assert.True(bankCursor.Closed);
            BinaryPrimitives.WriteInt16LittleEndian(bank.AsSpan(0x820 + 32 + 22), 1);
            bank.AsSpan(bank.Length - 48).Clear();
            return new MemoryStream(cues, false);
        });

        var actual = SfxExtractor.ExtractSingleSourceToWav(cueSource, "stable", 0, bankSource,
            "VAB", Path.Combine(output.Path, "source"), token);

        Assert.NotNull(actual);
        Assert.Equal("stable_002.wav", Path.GetFileName(actual));
        Assert.Equal(await File.ReadAllBytesAsync(expected, token), await File.ReadAllBytesAsync(actual, token));
        Assert.Equal(1, bankSource.Opens);
        Assert.Equal(0, bankSource.Reads);
    }

    /// <summary>Malformed sheets and absent original cue indices retain null without publishing a substitute sample.</summary>
    /// <param name="kind">The explicit malformed grammar or missing-selection case.</param>
    [Theory]
    [InlineData("padding")]
    [InlineData("missing-terminator")]
    [InlineData("nonzero-tail")]
    [InlineData("missing-cue")]
    public void InvalidSheetOrMissingCueKeepsNullAndConsumesInput(string kind)
    {
        using var output = new AudioConversionTestDirectory();
        var cues = SfxTestBuilder.CreateSfx([1]);
        var cueIndex = 0;
        switch (kind)
        {
            case "padding":
                cues[15] = 1;
                break;
            case "missing-terminator":
                cues = cues[..^4];
                break;
            case "nonzero-tail":
                cues = [.. cues, 1];
                break;
            case "missing-cue":
                cueIndex = 99;
                break;
        }
        var bank = CreateKat();
        using var bankCursor = new BinkProbeTestStream(bank, bank.Length, seekable: false);
        using var cueCursor = new BinkProbeTestStream(cues, cues.Length, maximumRead: 3, seekable: false);
        using var bankSource = new WavePassThroughTestSource("original.kat", () => bankCursor);
        using var cueSource = new WavePassThroughTestSource("original.sfx", () => cueCursor);

        var actual = SfxExtractor.ExtractSingleSourceToWav(cueSource, "invalid", cueIndex, bankSource,
            "KAT", output.Path, TestContext.Current.CancellationToken);

        Assert.Null(actual);
        Assert.Empty(Directory.GetFiles(output.Path));
        Assert.Equal(bank.Length, bankCursor.BytesRead);
        Assert.Equal(cues.Length, cueCursor.BytesRead);
        Assert.True(bankCursor.Closed);
        Assert.True(cueCursor.Closed);
        Assert.Equal(0, bankSource.Reads);
        Assert.Equal(0, cueSource.Reads);
    }

    /// <summary>Original bank read and close failures precede sheet opening and escape ordinary cue normalization.</summary>
    /// <param name="closeFails">Whether closing the failed original cursor also fails and requires retry.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BankCaptureFailurePreservesOriginalIdentityAndClosePriority(bool closeFails)
    {
        using var output = new AudioConversionTestDirectory();
        var readFailure = new IOException("Original bank read failed.");
        var closeFailure = new IOException("Original bank close failed.");
        using var bankCursor = new LatePlatformAudioTestStream(CreateKat(), seekable: false)
        {
            ReadFailure = readFailure,
            CloseFailure = closeFailure,
            CloseFailuresRemaining = closeFails ? 1 : 0
        };
        using var bankSource = new WavePassThroughTestSource("original.kat", () => bankCursor);
        using var cueSource = new WavePassThroughTestSource("unopened.sfx", () =>
            throw new InvalidOperationException("The sheet cannot open before the bank retires."));

        var actual = Assert.Throws<IOException>(() => SfxExtractor.ExtractSingleSourceToWav(cueSource,
            "failed", 0, bankSource, "KAT", output.Path, TestContext.Current.CancellationToken));

        Assert.Same(closeFails ? closeFailure : readFailure, actual);
        Assert.Equal(0, cueSource.Opens);
        Assert.Equal(1, bankSource.Opens);
        Assert.Equal(0, bankSource.Reads);
        Assert.Empty(Directory.GetFiles(output.Path));
        if (closeFails)
        {
            Assert.Same(readFailure, actual.Data["AudioSourceInput.InputPreparationFailure"]);
            Assert.Same(bankCursor, actual.Data["AudioSourceInput.InputRetirement"]);
            Assert.False(bankCursor.Closed);
            var retirement = AudioSourceInput.GetRetirement(actual);
            Assert.NotNull(retirement);
            await retirement.DisposeAsync();
            Assert.Equal(2, bankCursor.DisposeAttempts);
        }
        Assert.True(bankCursor.Closed);
        Assert.False(bankSource.Disposed);
        Assert.False(cueSource.Disposed);
    }

    /// <summary>An ordinary late sheet read error retains the previous null policy after both original cursors retire.</summary>
    [Fact]
    public void OrdinarySheetReadFailureRemainsNull()
    {
        using var output = new AudioConversionTestDirectory();
        var bank = CreateKat();
        var cues = SfxTestBuilder.CreateSfx([1]);
        using var bankCursor = new BinkProbeTestStream(bank, bank.Length, seekable: false);
        using var cueCursor = new BinkProbeTestStream(cues, cues.Length, maximumRead: 4, seekable: false)
        {
            FailAfterBytes = 16,
            ReadFailure = new IOException("The sheet tail cannot be read.")
        };
        using var bankSource = new WavePassThroughTestSource("original.kat", () => bankCursor);
        using var cueSource = new WavePassThroughTestSource("unreadable.sfx", () => cueCursor);

        Assert.Null(SfxExtractor.ExtractSingleSourceToWav(cueSource, "failed", 0,
            bankSource, "KAT", output.Path, TestContext.Current.CancellationToken));

        Assert.True(cueCursor.ReadFailureRaised);
        Assert.True(cueCursor.Closed);
        Assert.True(bankCursor.Closed);
        Assert.Empty(Directory.GetFiles(output.Path));
        Assert.Equal(0, bankSource.Reads);
        Assert.Equal(0, cueSource.Reads);
    }

    /// <summary>An ordinary selected-output failure still returns null and preserves an unrelated existing destination.</summary>
    [Fact]
    public async Task SelectedWriterFailureRetainsNullPolicy()
    {
        using var output = new AudioConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var blockingFile = Path.Combine(output.Path, "not-a-directory");
        byte[] preserved = [11, 22, 33];
        await File.WriteAllBytesAsync(blockingFile, preserved, token);
        using var bankSource = new WavePassThroughTestSource("original.kat", () => new MemoryStream(CreateKat(), false));
        using var cueSource = new WavePassThroughTestSource("original.sfx", () =>
            new MemoryStream(SfxTestBuilder.CreateSfx([1]), false));

        var actual = SfxExtractor.ExtractSingleSourceToWav(cueSource, "failed", 0, bankSource,
            "KAT", blockingFile, token);

        Assert.Null(actual);
        Assert.Equal(preserved, await File.ReadAllBytesAsync(blockingFile, token));
        Assert.Equal(blockingFile, Assert.Single(Directory.GetFiles(output.Path)));
    }

    /// <summary>Pre-cancellation rejects both original inputs and retains the exact caller token.</summary>
    [Fact]
    public async Task PreCancellationDoesNotOpenEitherSource()
    {
        using var output = new AudioConversionTestDirectory();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();
        using var bankSource = new WavePassThroughTestSource("unopened.kat", () =>
            throw new InvalidOperationException("Canceled bank must not open."));
        using var cueSource = new WavePassThroughTestSource("unopened.sfx", () =>
            throw new InvalidOperationException("Canceled sheet must not open."));

        var actual = Assert.ThrowsAny<OperationCanceledException>(() => SfxExtractor.ExtractSingleSourceToWav(
            cueSource, "cancel", 0, bankSource, "KAT", output.Path, cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.Equal(0, bankSource.Opens);
        Assert.Equal(0, cueSource.Opens);
        Assert.Equal(0, bankSource.Reads);
        Assert.Equal(0, cueSource.Reads);
        Assert.Empty(Directory.GetFiles(output.Path));
    }

    /// <summary>Cancellation from either actual original input remains a cancellation rather than a missing preview.</summary>
    /// <param name="duringSheet">Whether the bank has already retired when the original cancellation occurs.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SourceCancellationIsNeverNormalized(bool duringSheet)
    {
        using var output = new AudioConversionTestDirectory();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var expected = new OperationCanceledException("Original source canceled.", cancellation.Token);
        var bank = CreateKat();
        var cues = SfxTestBuilder.CreateSfx([1]);
        using var bankCursor = new BinkProbeTestStream(bank, bank.Length, maximumRead: 4, seekable: false)
        {
            FailAfterBytes = duringSheet ? long.MaxValue : 4,
            ReadFailure = expected
        };
        using var cueCursor = new BinkProbeTestStream(cues, cues.Length, maximumRead: 4, seekable: false)
        {
            FailAfterBytes = 4,
            ReadFailure = expected
        };
        using var bankSource = new WavePassThroughTestSource("original.kat", () => bankCursor);
        using var cueSource = new WavePassThroughTestSource("original.sfx", () => cueCursor);

        var actual = Assert.ThrowsAny<OperationCanceledException>(() => SfxExtractor.ExtractSingleSourceToWav(
            cueSource, "cancel", 0, bankSource, "KAT", output.Path, cancellation.Token));

        Assert.Same(expected, actual);
        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.True(bankCursor.Closed);
        Assert.Equal(duringSheet ? 1 : 0, cueSource.Opens);
        Assert.Equal(duringSheet, cueCursor.ReadFailureRaised);
        Assert.Empty(Directory.GetFiles(output.Path));
    }

    /// <summary>A failed sheet close is retained ahead of both borrowed source leases and supports an actual failed retry.</summary>
    [Fact]
    public async Task SheetRetirementFailureRetainsSourceLastOrderAndRetry()
    {
        using var output = new AudioConversionTestDirectory();
        var closeFailure = new IOException("Sheet cursor is still busy.");
        using var bankCursor = new AudioRetirementTestStream(CreateKat());
        using var cueCursor = new AudioRetirementTestStream(SfxTestBuilder.CreateSfx([1]))
        {
            CloseFailure = closeFailure,
            CloseFailuresRemaining = 2
        };
        using var bankSource = new WavePassThroughTestSource("original.kat", () => bankCursor);
        using var cueSource = new WavePassThroughTestSource("original.sfx", () => cueCursor);

        var actual = Assert.Throws<IOException>(() => SfxExtractor.ExtractSingleSourceToWav(cueSource,
            "retained", 0, bankSource, "KAT", output.Path, TestContext.Current.CancellationToken));

        Assert.Same(closeFailure, actual);
        Assert.True(bankCursor.Closed);
        Assert.False(cueCursor.Closed);
        Assert.Equal(1, cueCursor.DisposeAttempts);
        Assert.Empty(Directory.GetFiles(output.Path));
        var retirement = AudioSourceInput.GetRetirement(actual);
        Assert.NotNull(retirement);
        await using var owner = new MediaInputOwner(retirement,
            new ExploreArchiveOwner(cueSource), new ExploreArchiveOwner(bankSource));
        Assert.Same(closeFailure, await Assert.ThrowsAsync<IOException>(async () => await owner.DisposeAsync()));
        Assert.False(cueSource.Disposed);
        Assert.False(bankSource.Disposed);
        Assert.False(cueCursor.Closed);
        await owner.DisposeAsync();
        Assert.True(cueCursor.Closed);
        Assert.Equal(3, cueCursor.DisposeAttempts);
        Assert.True(cueSource.Disposed);
        Assert.True(bankSource.Disposed);
        Assert.Same(retirement, AudioSourceInput.GetRetirement(actual));
    }

    /// <summary>The capped snapshot overload admits exact extents through both original cursor capabilities.</summary>
    /// <param name="seekable">Whether the source exposes position and length.</param>
    /// <param name="length">The exact admitted byte count.</param>
    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(false, 8)]
    [InlineData(true, 8)]
    public void CappedSnapshotAdmitsExactExtentAndClosesOriginal(bool seekable, int length)
    {
        byte[] bytes = [10, 20, 30, 40, 50, 60, 70, 80];
        using var cursor = new BinkProbeTestStream(bytes[..length], length, maximumRead: 3, seekable: seekable);
        using var source = new WavePassThroughTestSource("exact", () => cursor);

        using var snapshot = AudioSourceInput.PrepareSnapshot(source, length, TestContext.Current.CancellationToken);

        Assert.True(cursor.Closed);
        Assert.Equal(length, snapshot.Length);
        Assert.Equal(0, snapshot.Stream.Position);
        var actual = new byte[length];
        snapshot.Stream.ReadExactly(actual);
        Assert.Equal(bytes[..length], actual);
        Assert.Equal(length, cursor.BytesRead);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>The cap observes only one overflow byte even when seekable metadata understates the actual input.</summary>
    /// <param name="seekable">Whether the original cursor exposes independently inaccurate length metadata.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CappedSnapshotRejectsActualOverflowWithoutDrainingTheSource(bool seekable)
    {
        using var cursor = new BinkProbeTestStream([], 4, actualLength: 100, maximumRead: 3, seekable: seekable);
        using var source = new WavePassThroughTestSource("overflow", () => cursor);

        Assert.Throws<NotSupportedException>(() =>
            AudioSourceInput.PrepareSnapshot(source, 8, TestContext.Current.CancellationToken));

        Assert.Equal(9, cursor.BytesRead);
        Assert.Equal(9, cursor.MaximumRequested);
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>A negative cap is rejected without opening or materializing an original source.</summary>
    [Fact]
    public void CappedSnapshotRejectsNegativeLimitBeforeOpening()
    {
        using var source = new WavePassThroughTestSource("unopened", () =>
            throw new InvalidOperationException("Invalid limits must not open the original source."));

        var actual = Assert.Throws<ArgumentOutOfRangeException>(() =>
            AudioSourceInput.PrepareSnapshot(source, -1, TestContext.Current.CancellationToken));

        Assert.Equal("maximumInputBytes", actual.ParamName);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
    }

    /// <summary>Creates two distinct SPU waveforms and an authored tone selecting the second, longer waveform.</summary>
    /// <returns>A complete tiny bank whose second waveform decodes to 56 literal samples of 4096.</returns>
    private static byte[] CreateVab()
    {
        var bank = SfxTestBuilder.CreateVab([16, 32]);
        var waveforms = bank.AsSpan(bank.Length - 48);
        waveforms[1] = SpuAdpcm.FlagEnd;
        waveforms.Slice(2, 14).Fill(0x22);
        waveforms.Slice(18, 14).Fill(0x11);
        waveforms[33] = SpuAdpcm.FlagEnd;
        waveforms.Slice(34, 14).Fill(0x11);
        return bank;
    }

    /// <summary>Creates two authored PCM16 samples with distinct literal signs and magnitudes.</summary>
    /// <returns>A complete zero-based KAT bank whose second sample is [222, -222] at 16000 Hz.</returns>
    private static byte[] CreateKat() => SfxTestBuilder.CreateKat([111, 222], [4, 4], 16000);
}
