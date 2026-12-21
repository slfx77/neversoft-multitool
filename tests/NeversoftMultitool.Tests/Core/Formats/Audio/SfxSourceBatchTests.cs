// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks retained source-bank batches against the original byte exporters and explicit ownership boundaries.</summary>
public sealed class SfxSourceBatchTests
{
    [Theory]
    [InlineData(2, true)]
    [InlineData(1, false)]
    public void SelectedCueRetainsWholeBankSheetStemAndRejectsMismatchedSample(int sampleIndex, bool valid)
    {
        using var output = new AudioConversionTestDirectory();
        var bank = CreateBank("VAB");
        var sheets = CreateSheets("VAB", "multi");
        var expectedDirectory = Path.Combine(output.Path, "expected");
        var actualDirectory = Path.Combine(output.Path, "selected");
        Assert.True(ExportBytes(bank, "VAB", sheets, "planned", expectedDirectory, 22050).Success);

        var bankPath = Path.Combine(output.Path, "original.vab");
        File.WriteAllBytes(bankPath, bank);
        var inputs = new List<(string FileName, string RelativePath, AssetSource Source)>();
        foreach (var sheet in sheets)
        {
            var path = Path.Combine(output.Path, sheet.FileName);
            File.WriteAllBytes(path, sheet.Data);
            inputs.Add((sheet.FileName, sheet.RelativePath, new FileSystemAssetSource(path)));
        }

        var selection = new HashSet<VabMemberIdentity> { new(sampleIndex, "sounds/voice.sfx", 0) };
        var result = SfxSourceExtractor.ExtractBankToWav(new FileSystemAssetSource(bankPath), "VAB", inputs,
            "planned", actualDirectory, 22050, TestContext.Current.CancellationToken, selection);

        Assert.Equal(valid, result.Success);
        Assert.Equal(valid ? 1 : 0, result.SamplesWritten);
        if (valid)
        {
            var path = Assert.Single(Directory.GetFiles(actualDirectory, "*.wav", SearchOption.AllDirectories));
            Assert.Equal(Path.Combine(actualDirectory, "planned", "voice", "000.wav"), path);
            Assert.Equal(File.ReadAllBytes(Path.Combine(expectedDirectory, "planned", "voice", "000.wav")), File.ReadAllBytes(path));
        }
        else
        {
            Assert.False(Directory.Exists(actualDirectory));
        }
    }

    [Fact]
    public void SelectedCuesKeepTheCompletedOutputWhenAnotherCueHasNoCompleteAdpcmBlock()
    {
        using var output = new AudioConversionTestDirectory();
        var bank = SfxTestBuilder.CreateVab([8, 16]);
        var sheets = CreateSheets("VAB", "multi");
        var expectedDirectory = Path.Combine(output.Path, "whole");
        var actualDirectory = Path.Combine(output.Path, "selected");
        Assert.True(ExportBytes(bank, "VAB", sheets, "planned", expectedDirectory, 22050).Success);

        var bankPath = Path.Combine(output.Path, "original.vab");
        File.WriteAllBytes(bankPath, bank);
        var inputs = new List<(string FileName, string RelativePath, AssetSource Source)>();
        foreach (var sheet in sheets)
        {
            var path = Path.Combine(output.Path, sheet.FileName);
            File.WriteAllBytes(path, sheet.Data);
            inputs.Add((sheet.FileName, sheet.RelativePath, new FileSystemAssetSource(path)));
        }

        var selection = new HashSet<VabMemberIdentity>
        {
            new(1, "sounds/effects.sfx", 0), new(2, "sounds/effects.sfx", 1)
        };
        var result = SfxSourceExtractor.ExtractBankToWav(new FileSystemAssetSource(bankPath), "VAB", inputs,
            "planned", actualDirectory, 22050, TestContext.Current.CancellationToken, selection);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, result.SamplesWritten);
        var written = Assert.Single(Directory.GetFiles(actualDirectory, "*.wav", SearchOption.AllDirectories));
        Assert.Equal(Path.Combine(actualDirectory, "planned", "effects", "001.wav"), written);
        Assert.Equal(File.ReadAllBytes(Path.Combine(expectedDirectory, "planned", "effects", "001.wav")), File.ReadAllBytes(written));
    }

    /// <summary>Both formats retain byte-exact cue layouts, collision planning, tuned rates and one raw-bank fallback.</summary>
    /// <param name="format">The existing VAB or KAT interpretation.</param>
    /// <param name="mode">The original single, multiple, colliding, mixed or fallback sheet selection.</param>
    [Theory]
    [InlineData("VAB", "single")]
    [InlineData("KAT", "single")]
    [InlineData("VAB", "multi")]
    [InlineData("KAT", "multi")]
    [InlineData("VAB", "collision")]
    [InlineData("KAT", "collision")]
    [InlineData("VAB", "mixed")]
    [InlineData("KAT", "mixed")]
    [InlineData("VAB", "fallback")]
    [InlineData("KAT", "fallback")]
    [InlineData("VAB", "empty")]
    [InlineData("KAT", "empty")]
    public void SourceBatchPreservesOriginalBytesLayoutsAndCounts(string format, string mode)
    {
        using var output = new AudioConversionTestDirectory();
        var bank = CreateBank(format);
        var original = bank.ToArray();
        var sheets = CreateSheets(format, mode);
        var expectedDirectory = Path.Combine(output.Path, "bytes");
        var actualDirectory = Path.Combine(output.Path, "source");
        var expected = ExportBytes(bank, format, sheets, "planned", expectedDirectory, 22050);
        using var bankCursor = new BinkProbeTestStream(bank, bank.Length, maximumRead: 7, seekable: false);
        using var bankSource = new WavePassThroughTestSource("original.bank", () => bankCursor);
        var cursors = new List<BinkProbeTestStream>();
        var sources = new List<WavePassThroughTestSource>();
        var inputs = new List<(string FileName, string RelativePath, AssetSource Source)>();
        try
        {
            foreach (var sheet in sheets)
            {
                var cursor = new BinkProbeTestStream(sheet.Data, sheet.Data.Length, maximumRead: 3, seekable: false);
                var source = new WavePassThroughTestSource(sheet.FileName, () =>
                {
                    Assert.True(bankCursor.Closed);
                    Assert.False(Directory.Exists(actualDirectory));
                    return cursor;
                });
                cursors.Add(cursor);
                sources.Add(source);
                inputs.Add((sheet.FileName, sheet.RelativePath, source));
            }

            var actual = SfxSourceExtractor.ExtractBankToWav(bankSource, format, inputs, "planned",
                actualDirectory, 22050, TestContext.Current.CancellationToken);

            Assert.Equal(expected.Success, actual.Success);
            Assert.True(actual.Success, actual.ErrorMessage);
            Assert.Equal(expected.SamplesWritten, actual.SamplesWritten);
            Assert.Equal(expected.ErrorMessage, actual.ErrorMessage);
            AssertOutputParity(expectedDirectory, actualDirectory);
            AssertLiteralOutputs(actualDirectory, format, mode, actual);
            Assert.Equal(original, bank);
            Assert.Equal(bank.Length, bankCursor.BytesRead);
            Assert.Equal(1, bankCursor.DisposeCount);
            Assert.Equal(1, bankSource.Opens);
            Assert.Equal(0, bankSource.Reads);
            Assert.False(bankSource.Disposed);
            for (var index = 0; index < sources.Count; index++)
            {
                Assert.Equal(1, sources[index].Opens);
                Assert.Equal(0, sources[index].Reads);
                Assert.False(sources[index].Disposed);
                Assert.True(cursors[index].Closed);
                Assert.Equal(sheets[index].Data.Length, cursors[index].BytesRead);
                Assert.Equal(1, cursors[index].DisposeCount);
            }
        }
        finally
        {
            foreach (var cursor in cursors)
            {
                cursor.Dispose();
            }
            foreach (var source in sources)
            {
                source.Dispose();
            }
        }
    }

    /// <summary>Bank capture precedes lazy sheet enumeration, all sheets retire before output, and later source mutation cannot retarget PCM.</summary>
    /// <param name="format">The bank format whose metadata and PCM must come from the same capture.</param>
    [Theory]
    [InlineData("VAB")]
    [InlineData("KAT")]
    public void CapturePrecedesSheetEnumerationAndRemainsStable(string format)
    {
        using var output = new AudioConversionTestDirectory();
        var bank = CreateBank(format);
        var sheets = CreateSheets(format, "collision");
        var expectedDirectory = Path.Combine(output.Path, "bytes");
        var actualDirectory = Path.Combine(output.Path, "source");
        var expected = ExportBytes(bank, format, sheets, "stable", expectedDirectory, 0);
        using var bankCursor = new BinkProbeTestStream(bank, bank.Length, maximumRead: 5, seekable: false);
        using var firstCursor = new BinkProbeTestStream(sheets[0].Data, sheets[0].Data.Length, maximumRead: 1, seekable: false);
        using var secondCursor = new BinkProbeTestStream(sheets[1].Data, sheets[1].Data.Length, maximumRead: 2, seekable: false);
        using var bankSource = new WavePassThroughTestSource("original.bank", () => bankCursor);
        using var firstSource = new WavePassThroughTestSource("first.sfx", () => firstCursor);
        using var secondSource = new WavePassThroughTestSource("second.sfx", () => secondCursor);
        (string FileName, string RelativePath, AssetSource Source)[] inputs =
        [
            (sheets[0].FileName, sheets[0].RelativePath, firstSource),
            (sheets[1].FileName, sheets[1].RelativePath, secondSource)
        ];
        var observations = 0;
        var lazySheets = ObserveSheets(inputs, index =>
        {
            observations++;
            Assert.True(bankCursor.Closed);
            Assert.False(Directory.Exists(actualDirectory));
            if (index > 0)
            {
                Assert.True(firstCursor.Closed);
            }
            if (index > 1)
            {
                Assert.True(secondCursor.Closed);
            }
            if (index == 0)
            {
                bank.AsSpan().Clear();
            }
        });

        var actual = SfxSourceExtractor.ExtractBankToWav(bankSource, format, lazySheets, "stable",
            actualDirectory, 0, TestContext.Current.CancellationToken);

        Assert.True(actual.Success, actual.ErrorMessage);
        Assert.Equal(expected.SamplesWritten, actual.SamplesWritten);
        Assert.Equal(3, observations);
        AssertOutputParity(expectedDirectory, actualDirectory);
        Assert.Equal(1, bankSource.Opens);
        Assert.Equal(1, firstSource.Opens);
        Assert.Equal(1, secondSource.Opens);
        Assert.Equal(0, bankSource.Reads);
        Assert.Equal(0, firstSource.Reads);
        Assert.Equal(0, secondSource.Reads);
    }

    /// <summary>Original capture failures precede sheet admission and preserve close priority plus the retryable cursor.</summary>
    /// <param name="closeFails">Whether retiring the failed original bank also fails once.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BankCaptureFailurePreservesIdentityAndClosePriority(bool closeFails)
    {
        using var output = new AudioConversionTestDirectory();
        var readFailure = new IOException("Original bank capture failed.");
        var closeFailure = new IOException("Original bank remains busy.");
        using var cursor = new AudioRetirementTestStream(CreateBank("KAT"))
        {
            ReadFailure = readFailure,
            CloseFailure = closeFailure,
            CloseFailuresRemaining = closeFails ? 1 : 0
        };
        using var bankSource = new WavePassThroughTestSource("failed.kat", () => cursor);
        using var sheetSource = new WavePassThroughTestSource("unopened.sfx", () =>
            throw new InvalidOperationException("A failed bank cannot admit a sheet."));
        (string FileName, string RelativePath, AssetSource Source)[] sheets = [("cue.sfx", "cue.sfx", sheetSource)];

        var error = Assert.Throws<IOException>(() => SfxSourceExtractor.ExtractBankToWav(bankSource, "KAT",
            sheets, "failed", output.Path, 0, TestContext.Current.CancellationToken));

        Assert.Same(closeFails ? closeFailure : readFailure, error);
        Assert.Equal(1, bankSource.Opens);
        Assert.Equal(0, bankSource.Reads);
        Assert.Equal(0, sheetSource.Opens);
        Assert.Empty(Directory.GetFiles(output.Path, "*", SearchOption.AllDirectories));
        if (closeFails)
        {
            Assert.Same(readFailure, error.Data["AudioSourceInput.InputPreparationFailure"]);
            Assert.False(cursor.Closed);
            var retirement = AudioSourceInput.GetRetirement(error);
            Assert.NotNull(retirement);
            await retirement.DisposeAsync();
            Assert.Equal(2, cursor.DisposeAttempts);
        }
        Assert.True(cursor.Closed);
        Assert.False(bankSource.Disposed);
        Assert.False(sheetSource.Disposed);
    }

    /// <summary>An invalid or late-unreadable sheet cannot hide independent usable sheets or trigger duplicate raw extraction.</summary>
    /// <param name="lateRead">Whether the unusable sheet fails after a complete cue rather than containing malformed bytes.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OrdinarySheetFailuresPreserveOtherResolvedSheets(bool lateRead)
    {
        using var output = new AudioConversionTestDirectory();
        var bank = CreateBank("KAT");
        var good = CreateSheets("KAT", "collision");
        byte[] malformed = [0x12];
        var badBytes = lateRead ? good[0].Data : malformed;
        using var bankCursor = new BinkProbeTestStream(bank, bank.Length, seekable: false);
        using var firstCursor = new BinkProbeTestStream(good[0].Data, good[0].Data.Length, seekable: false);
        using var badCursor = new BinkProbeTestStream(badBytes, badBytes.Length, maximumRead: 4, seekable: false)
        {
            FailAfterBytes = lateRead ? 16 : long.MaxValue,
            ReadFailure = new IOException("The sheet tail is unreadable.")
        };
        using var lastCursor = new BinkProbeTestStream(good[1].Data, good[1].Data.Length, seekable: false);
        using var bankSource = new WavePassThroughTestSource("bank.kat", () => bankCursor);
        using var firstSource = new WavePassThroughTestSource("first.sfx", () => firstCursor);
        using var badSource = new WavePassThroughTestSource("bad.sfx", () => badCursor);
        var actualDirectory = Path.Combine(output.Path, "source");
        using var lastSource = new WavePassThroughTestSource("last.sfx", () =>
        {
            Assert.True(firstCursor.Closed);
            Assert.True(badCursor.Closed);
            Assert.False(Directory.Exists(actualDirectory));
            return lastCursor;
        });
        (string FileName, string RelativePath, AssetSource Source)[] inputs =
        [
            (good[0].FileName, good[0].RelativePath, firstSource),
            ("bad.sfx", "bad.sfx", badSource),
            (good[1].FileName, good[1].RelativePath, lastSource)
        ];
        var expectedDirectory = Path.Combine(output.Path, "bytes");
        var expected = ExportBytes(bank, "KAT", good, "bank", expectedDirectory, 0);

        var actual = SfxSourceExtractor.ExtractBankToWav(bankSource, "KAT", inputs, "bank",
            actualDirectory, 0, TestContext.Current.CancellationToken);

        Assert.True(actual.Success, actual.ErrorMessage);
        Assert.Equal(expected.SamplesWritten, actual.SamplesWritten);
        Assert.Equal(lateRead, badCursor.ReadFailureRaised);
        Assert.True(lastCursor.Closed);
        Assert.Equal(1, badSource.Opens);
        Assert.Equal(0, badSource.Reads);
        AssertOutputParity(expectedDirectory, actualDirectory);
    }

    /// <summary>Malformed bank metadata retains the byte path's ordinary raw result or required-table failure before output.</summary>
    /// <param name="format">The explicit VAB or KAT bank interpretation.</param>
    /// <param name="truncatedTable">Whether a recognized bank header lacks its required table instead of being unrecognized.</param>
    [Theory]
    [InlineData("VAB", false)]
    [InlineData("VAB", true)]
    [InlineData("KAT", false)]
    [InlineData("KAT", true)]
    public void MalformedBankMetadataKeepsOriginalFallbackAndFailure(string format, bool truncatedTable)
    {
        using var output = new AudioConversionTestDirectory();
        var complete = CreateBank(format);
        byte[] bank;
        if (truncatedTable)
        {
            var headerLength = format == "VAB" ? 32 : 4;
            bank = complete.AsSpan(0, headerLength).ToArray();
        }
        else
        {
            bank = new byte[3];
        }
        int[] firstSample = [0];
        var cues = CreateCues(format, firstSample);
        SfxCueSheetBatchInput[] byteSheets = [new("cue.sfx", "cue.sfx", cues)];
        var expectedDirectory = Path.Combine(output.Path, "bytes");
        var actualDirectory = Path.Combine(output.Path, "source");
        AudioConvertResult? expected = null;
        var expectedFailure = Record.Exception(() =>
            expected = ExportBytes(bank, format, byteSheets, "bank", expectedDirectory, 0));
        using var bankCursor = new BinkProbeTestStream(bank, bank.Length, maximumRead: 3, seekable: false);
        using var sheetCursor = new BinkProbeTestStream(cues, cues.Length, maximumRead: 3, seekable: false);
        using var bankSource = new WavePassThroughTestSource("malformed.bank", () => bankCursor);
        using var sheetSource = new WavePassThroughTestSource("cue.sfx", () =>
        {
            Assert.True(bankCursor.Closed);
            Assert.False(Directory.Exists(actualDirectory));
            return sheetCursor;
        });
        (string FileName, string RelativePath, AssetSource Source)[] inputs = [("cue.sfx", "cue.sfx", sheetSource)];
        AudioConvertResult? actual = null;

        var actualFailure = Record.Exception(() => actual = SfxSourceExtractor.ExtractBankToWav(bankSource,
            format, inputs, "bank", actualDirectory, 0, TestContext.Current.CancellationToken));

        if (format == "VAB" && truncatedTable)
        {
            Assert.IsType<EndOfStreamException>(expectedFailure);
            Assert.IsType<EndOfStreamException>(actualFailure);
            Assert.Null(expected);
            Assert.Null(actual);
        }
        else
        {
            Assert.Null(expectedFailure);
            Assert.Null(actualFailure);
            var expectedResult = Assert.IsType<AudioConvertResult>(expected);
            var actualResult = Assert.IsType<AudioConvertResult>(actual);
            Assert.False(expectedResult.Success);
            Assert.False(actualResult.Success);
            Assert.Equal(0, expectedResult.SamplesWritten);
            Assert.Equal(0, actualResult.SamplesWritten);
            Assert.NotEmpty(actualResult.ErrorMessage!);
            Assert.Equal(expectedResult.ErrorMessage, actualResult.ErrorMessage);
        }
        Assert.True(bankCursor.Closed);
        Assert.True(sheetCursor.Closed);
        Assert.Equal(bank.Length, bankCursor.BytesRead);
        Assert.Equal(cues.Length, sheetCursor.BytesRead);
        Assert.Equal(1, bankSource.Opens);
        Assert.Equal(1, sheetSource.Opens);
        Assert.Equal(0, bankSource.Reads);
        Assert.Equal(0, sheetSource.Reads);
        Assert.False(Directory.Exists(actualDirectory));
    }

    /// <summary>Cancellation before admission or during original bank/sheet reads retains the exact token and publishes nothing.</summary>
    /// <param name="phase">The real input boundary at which cancellation occurs.</param>
    [Theory]
    [InlineData("pre")]
    [InlineData("bank")]
    [InlineData("sheet")]
    public void CancellationNeverSelectsFallbackOrPublishesOutput(string phase)
    {
        using var output = new AudioConversionTestDirectory();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var bank = CreateBank("KAT");
        var sheets = CreateSheets("KAT", "single");
        using var bankCursor = new BinkProbeTestStream(bank, bank.Length, maximumRead: 4, seekable: false);
        using var sheetCursor = new BinkProbeTestStream(sheets[0].Data, sheets[0].Data.Length, maximumRead: 4, seekable: false);
        bankCursor.AfterRead = count =>
        {
            if (phase == "bank" && count > 0)
            {
                cancellation.Cancel();
            }
        };
        sheetCursor.AfterRead = count =>
        {
            if (phase == "sheet" && count > 0)
            {
                cancellation.Cancel();
            }
        };
        using var bankSource = new WavePassThroughTestSource("bank.kat", () => bankCursor);
        using var sheetSource = new WavePassThroughTestSource("cue.sfx", () => sheetCursor);
        (string FileName, string RelativePath, AssetSource Source)[] inputs = [("cue.sfx", "cue.sfx", sheetSource)];
        if (phase == "pre")
        {
            cancellation.Cancel();
        }

        var error = Assert.ThrowsAny<OperationCanceledException>(() => SfxSourceExtractor.ExtractBankToWav(
            bankSource, "KAT", inputs, "canceled", output.Path, 0, cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(phase == "pre" ? 0 : 1, bankSource.Opens);
        Assert.Equal(phase == "sheet" ? 1 : 0, sheetSource.Opens);
        Assert.Equal(phase != "pre", bankCursor.Closed);
        Assert.Equal(phase == "sheet", sheetCursor.Closed);
        Assert.Equal(0, bankSource.Reads);
        Assert.Equal(0, sheetSource.Reads);
        Assert.Empty(Directory.GetFiles(output.Path, "*", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetDirectories(output.Path));
    }

    /// <summary>A later real publication failure preserves the first completed cue and caller-owned legacy scratch.</summary>
    /// <param name="format">The managed VAB or KAT writer used before publication fails.</param>
    [Theory]
    [InlineData("VAB")]
    [InlineData("KAT")]
    public void LaterPublicationFailurePreservesCompletedCueAndLegacyScratch(string format)
    {
        using var output = new AudioConversionTestDirectory();
        var bank = CreateBank(format);
        int[] samples = [0, 1];
        var cues = CreateCues(format, samples);
        SfxCueSheetBatchInput[] byteSheets = [new("cue.sfx", "cue.sfx", cues)];
        var expectedDirectory = Path.Combine(output.Path, "bytes");
        Assert.True(ExportBytes(bank, format, byteSheets, "bank", expectedDirectory, 0).Success);
        var actualDirectory = Path.Combine(output.Path, "source");
        var bankOutput = Path.Combine(actualDirectory, "bank");
        var blockedTarget = Path.Combine(bankOutput, "001.wav");
        var legacyScratch = Path.Combine(bankOutput, "__sfx_tmp");
        Directory.CreateDirectory(blockedTarget);
        Directory.CreateDirectory(legacyScratch);
        byte[] sentinel = [0xDE, 0xAD];
        var sentinelPath = Path.Combine(legacyScratch, "keep.bin");
        File.WriteAllBytes(sentinelPath, sentinel);
        using var bankSource = new WavePassThroughTestSource("bank", () => new MemoryStream(bank, false));
        using var sheetSource = new WavePassThroughTestSource("cue.sfx", () => new MemoryStream(cues, false));
        (string FileName, string RelativePath, AssetSource Source)[] sheets = [("cue.sfx", "cue.sfx", sheetSource)];

        var error = Record.Exception(() => SfxSourceExtractor.ExtractBankToWav(bankSource, format, sheets,
            "bank", actualDirectory, 0, TestContext.Current.CancellationToken));

        Assert.NotNull(error);
        Assert.True(error is IOException or UnauthorizedAccessException, error.ToString());
        Assert.Equal(File.ReadAllBytes(Path.Combine(expectedDirectory, "bank", "000.wav")),
            File.ReadAllBytes(Path.Combine(bankOutput, "000.wav")));
        Assert.True(Directory.Exists(blockedTarget));
        Assert.Equal(sentinel, File.ReadAllBytes(sentinelPath));
        Assert.Empty(Directory.EnumerateDirectories(bankOutput, ".__sfx_tmp_*"));
        Assert.Single(Directory.GetFiles(bankOutput, "*.wav", SearchOption.AllDirectories));
    }

    /// <summary>A marked sheet close blocks every output and retains all borrowed sources until the exact cursor retires.</summary>
    [Fact]
    public async Task SheetCloseFailureRetainsSourceLastOrderAndRetry()
    {
        using var output = new AudioConversionTestDirectory();
        var closeFailure = new IOException("The second sheet remains busy.");
        var sheets = CreateSheets("KAT", "collision");
        using var bankCursor = new AudioRetirementTestStream(CreateBank("KAT"));
        using var firstCursor = new AudioRetirementTestStream(sheets[0].Data);
        using var secondCursor = new AudioRetirementTestStream(sheets[1].Data)
        {
            CloseFailure = closeFailure,
            CloseFailuresRemaining = 2,
            BeforeClose = () => Assert.Empty(Directory.GetFiles(output.Path, "*", SearchOption.AllDirectories))
        };
        using var bankSource = new WavePassThroughTestSource("bank.kat", () => bankCursor);
        using var firstSource = new WavePassThroughTestSource("first.sfx", () => firstCursor);
        using var secondSource = new WavePassThroughTestSource("second.sfx", () => secondCursor);
        (string FileName, string RelativePath, AssetSource Source)[] inputs =
        [
            (sheets[0].FileName, sheets[0].RelativePath, firstSource),
            (sheets[1].FileName, sheets[1].RelativePath, secondSource)
        ];

        var error = Assert.Throws<IOException>(() => SfxSourceExtractor.ExtractBankToWav(bankSource, "KAT",
            inputs, "bank", output.Path, 0, TestContext.Current.CancellationToken));

        Assert.Same(closeFailure, error);
        Assert.True(bankCursor.Closed);
        Assert.True(firstCursor.Closed);
        Assert.False(secondCursor.Closed);
        Assert.Equal(1, secondCursor.DisposeAttempts);
        Assert.Null(error.Data[AudioSourceInput.RetirementDataKey]);
        var retirement = AudioSourceInput.GetRetirement(error);
        Assert.NotNull(retirement);
        await using var owner = new MediaInputOwner(retirement, new ExploreArchiveOwner(secondSource),
            new ExploreArchiveOwner(firstSource), new ExploreArchiveOwner(bankSource));
        Assert.Same(closeFailure, await Assert.ThrowsAsync<IOException>(async () => await owner.DisposeAsync()));
        Assert.False(bankSource.Disposed);
        Assert.False(firstSource.Disposed);
        Assert.False(secondSource.Disposed);
        Assert.False(secondCursor.Closed);
        await owner.DisposeAsync();
        Assert.True(secondCursor.Closed);
        Assert.Equal(3, secondCursor.DisposeAttempts);
        Assert.True(bankSource.Disposed);
        Assert.True(firstSource.Disposed);
        Assert.True(secondSource.Disposed);
        Assert.Same(retirement, AudioSourceInput.GetRetirement(error));
        Assert.Empty(Directory.GetFiles(output.Path, "*", SearchOption.AllDirectories));
    }

    /// <summary>An explicitly interpreted physical VAB named .wav retains raw-bank layout, requested rate and original bytes.</summary>
    [Fact]
    public async Task RenamedPhysicalVabKeepsRawFallbackAndOriginalBytes()
    {
        using var output = new AudioConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var bank = CreateBank("VAB");
        var sourcePath = Path.Combine(output.Path, "renamed.wav");
        await File.WriteAllBytesAsync(sourcePath, bank, token);
        var expectedDirectory = Path.Combine(output.Path, "bytes");
        var actualDirectory = Path.Combine(output.Path, "source");
        var expected = VabExtractor.ExtractToWav(bank, "planned", expectedDirectory, 22050);
        var source = new FileSystemAssetSource(sourcePath);
        (string FileName, string RelativePath, AssetSource Source)[] sheets = [];

        var actual = SfxSourceExtractor.ExtractBankToWav(source, "VAB", sheets, "planned",
            actualDirectory, 22050, token);

        Assert.True(actual.Success, actual.ErrorMessage);
        Assert.Equal(expected.SamplesWritten, actual.SamplesWritten);
        AssertOutputParity(expectedDirectory, actualDirectory);
        var preserved = await File.ReadAllBytesAsync(sourcePath, token);
        Assert.Equal(bank, preserved);
        Assert.Equal(0x56414270u, BinaryPrimitives.ReadUInt32LittleEndian(preserved));
        AssertLiteralOutputs(actualDirectory, "VAB", "empty", actual);

        var expectedInPlace = Path.Combine(output.Path, "in-place-bytes");
        var actualInPlace = Path.Combine(output.Path, "in-place-source");
        Directory.CreateDirectory(Path.Combine(expectedInPlace, "planned"));
        Directory.CreateDirectory(Path.Combine(actualInPlace, "planned"));
        var expectedOriginal = Path.Combine(expectedInPlace, "planned", "001.wav");
        var actualOriginal = Path.Combine(actualInPlace, "planned", "001.wav");
        await File.WriteAllBytesAsync(expectedOriginal, bank, token);
        await File.WriteAllBytesAsync(actualOriginal, bank, token);
        var expectedReplacement = VabExtractor.ExtractToWav(bank, "planned", expectedInPlace, 22050);
        var replacementSource = new FileSystemAssetSource(actualOriginal);

        var actualReplacement = SfxSourceExtractor.ExtractBankToWav(replacementSource, "VAB", sheets,
            "planned", actualInPlace, 22050, token);

        Assert.True(actualReplacement.Success, actualReplacement.ErrorMessage);
        Assert.Equal(expectedReplacement.SamplesWritten, actualReplacement.SamplesWritten);
        AssertOutputParity(expectedInPlace, actualInPlace);
        AssertLiteralOutputs(actualInPlace, "VAB", "empty", actualReplacement);
        var replaced = await File.ReadAllBytesAsync(actualOriginal, token);
        Assert.Equal(0x46464952u, BinaryPrimitives.ReadUInt32LittleEndian(replaced));
    }

    /// <summary>Builds tiny distinct source waveforms through the existing managed bank fixture builders.</summary>
    /// <param name="format">The VAB or KAT fixture grammar.</param>
    /// <returns>A complete two-sample bank with nonempty, independently distinguishable PCM.</returns>
    private static byte[] CreateBank(string format)
    {
        if (format == "KAT")
        {
            int[] values = [111, 222];
            int[] sizes = [4, 4];
            return SfxTestBuilder.CreateKat(values, sizes, 16000);
        }
        int[] sampleSizes = [16, 32];
        var bank = SfxTestBuilder.CreateVab(sampleSizes);
        var waveforms = bank.AsSpan(bank.Length - 48);
        waveforms[1] = SpuAdpcm.FlagEnd;
        waveforms.Slice(2, 14).Fill(0x22);
        waveforms.Slice(18, 14).Fill(0x11);
        waveforms[33] = SpuAdpcm.FlagEnd;
        waveforms.Slice(34, 14).Fill(0x11);
        return bank;
    }

    /// <summary>Builds the original-order synthetic cue cohorts without embedding any game data.</summary>
    /// <param name="format">The existing companion bank grammar.</param>
    /// <param name="mode">The explicit selection and output-layout scenario.</param>
    /// <returns>The borrowed-byte cohort used by the original exporter as an independent reference.</returns>
    private static SfxCueSheetBatchInput[] CreateSheets(string format, string mode)
    {
        int[] first = [0];
        int[] second = [1];
        int[] both = [0, 1];
        int[] invalidPrograms = [127];
        int[] invalidCategories = [15];
        var firstCue = CreateCues(format, first);
        var secondCue = CreateCues(format, second);
        var tunedCue = CreateCues(format, second, 72);
        var bothCues = CreateCues(format, both);
        var fallback = SfxTestBuilder.CreateSfx(invalidPrograms, invalidCategories);
        byte[] malformed = [0x12];
        return mode switch
        {
            "single" => [new("voice.sfx", "sounds/voice.sfx", tunedCue)],
            "multi" => [new("effects.sfx", "sounds/effects.sfx", bothCues), new("voice.sfx", "sounds/voice.sfx", secondCue)],
            "collision" => [new("demo.sfx", "archive/A/demo.sfx", firstCue), new("DEMO.SFX", "archive/a/DEMO.SFX", secondCue)],
            "mixed" => [new("bad.sfx", "bad.sfx", malformed), new("fallback.sfx", "fallback.sfx", fallback), new("good.sfx", "good.sfx", tunedCue)],
            "fallback" => [new("fallback.sfx", "fallback.sfx", fallback)],
            "empty" => [],
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };
    }

    /// <summary>Expresses zero-based fixture samples through VAB tone categories or KAT direct programs.</summary>
    /// <param name="format">The existing VAB or KAT cue mapping.</param>
    /// <param name="samples">The zero-based fixture waveform selections in original cue order.</param>
    /// <param name="note">The authored note used by VAB's existing effective-rate calculation.</param>
    /// <returns>A complete sheet including the original terminator.</returns>
    private static byte[] CreateCues(string format, int[] samples, byte note = 60)
    {
        var programs = format == "VAB" ? new int[samples.Length] : samples;
        var categories = format == "VAB" ? samples : null;
        return SfxTestBuilder.CreateSfx(programs, categories, note: note);
    }

    /// <summary>Runs the unchanged byte batch and its one raw-bank fallback as the output reference.</summary>
    /// <param name="bank">The original tiny complete bank bytes.</param>
    /// <param name="format">The existing bank grammar.</param>
    /// <param name="sheets">The original-order complete cue sheets.</param>
    /// <param name="stem">The preplanned output stem.</param>
    /// <param name="outputDirectory">The isolated reference output directory.</param>
    /// <param name="sampleRate">The VAB raw-bank rate, ignored by true cues and KAT.</param>
    /// <returns>The original conversion result and accounting.</returns>
    private static AudioConvertResult ExportBytes(byte[] bank, string format, SfxCueSheetBatchInput[] sheets,
        string stem, string outputDirectory, int sampleRate)
    {
        var bytes = new SfxExtractor.SfxBankBytes(bank, format);
        if (SfxCueSheetBatchExporter.TryExtractToWav(sheets, stem, bytes, outputDirectory, out var result,
                TestContext.Current.CancellationToken))
        {
            return result;
        }
        return format == "VAB"
            ? VabExtractor.ExtractToWav(bank, stem, outputDirectory, sampleRate)
            : KatExtractor.ExtractToWav(bank, stem, outputDirectory);
    }

    /// <summary>Observes actual lazy sheet enumeration, including the boundary after the last original sheet retires.</summary>
    /// <param name="sheets">The explicit original-order sheet identities and borrowed sources.</param>
    /// <param name="observe">Checks the real boundary before each yielded source and after the final one.</param>
    /// <returns>The same inputs without opening or owning any source itself.</returns>
    private static IEnumerable<(string FileName, string RelativePath, AssetSource Source)> ObserveSheets(
        (string FileName, string RelativePath, AssetSource Source)[] sheets, Action<int> observe)
    {
        for (var index = 0; index < sheets.Length; index++)
        {
            observe(index);
            yield return sheets[index];
        }
        observe(sheets.Length);
    }

    /// <summary>Compares actual relative WAV names and every encoded output byte independently of the new batch's counts.</summary>
    /// <param name="expectedDirectory">The original byte export root.</param>
    /// <param name="actualDirectory">The retained-source export root.</param>
    private static void AssertOutputParity(string expectedDirectory, string actualDirectory)
    {
        var expected = Directory.GetFiles(expectedDirectory, "*.wav", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(expectedDirectory, path)).Order(StringComparer.Ordinal).ToArray();
        var actual = Directory.GetFiles(actualDirectory, "*.wav", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(actualDirectory, path)).Order(StringComparer.Ordinal).ToArray();
        Assert.NotEmpty(expected);
        Assert.Equal(expected, actual);
        foreach (var path in expected)
        {
            Assert.Equal(File.ReadAllBytes(Path.Combine(expectedDirectory, path)),
                File.ReadAllBytes(Path.Combine(actualDirectory, path)));
        }
    }

    /// <summary>Checks literal output names, accounting, RIFF fields and independently known fixture PCM alongside old/new parity.</summary>
    /// <param name="outputDirectory">The actual retained-source output root.</param>
    /// <param name="format">The fixture's VAB or KAT interpretation.</param>
    /// <param name="mode">The original sheet-selection scenario.</param>
    /// <param name="result">The actual batch accounting.</param>
    private static void AssertLiteralOutputs(string outputDirectory, string format, string mode, AudioConvertResult result)
    {
        var paths = Directory.GetFiles(outputDirectory, "*.wav", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(outputDirectory, path).Replace('\\', '/'))
            .Order(StringComparer.Ordinal).ToArray();
        var raw = mode is "fallback" or "empty";
        var expectedCount = mode switch { "multi" => 3, "collision" => 2, "fallback" or "empty" => 2, _ => 1 };
        Assert.Equal(expectedCount, result.SamplesWritten);
        Assert.Equal(expectedCount, paths.Length);
        string[] expectedPaths = mode switch
        {
            "multi" => ["planned/effects/000.wav", "planned/effects/001.wav", "planned/voice/000.wav"],
            "fallback" or "empty" when format == "VAB" => ["planned/001.wav", "planned/002.wav"],
            "fallback" or "empty" => ["planned/000.wav", "planned/001.wav"],
            "collision" => [],
            _ => ["planned/000.wav"]
        };
        if (mode == "collision")
        {
            var directories = Directory.GetDirectories(Path.Combine(outputDirectory, "planned"));
            Assert.Equal(2, directories.Length);
            Assert.Equal(2, directories.Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase).Count);
            Assert.All(paths, path => Assert.Equal("000.wav", Path.GetFileName(path)));
        }
        else
        {
            Assert.Equal(expectedPaths, paths);
        }

        var sampleIdentities = new List<int>();
        foreach (var relative in paths)
        {
            var wave = File.ReadAllBytes(Path.Combine(outputDirectory, relative));
            var first = BinaryPrimitives.ReadInt16LittleEndian(wave.AsSpan(44, 2));
            var firstLiteral = format == "VAB" ? 8192 : 111;
            var secondLiteral = format == "VAB" ? 4096 : 222;
            Assert.True(first == firstLiteral || first == secondLiteral);
            var sample = first == firstLiteral ? 0 : 1;
            sampleIdentities.Add(sample);
            if (mode != "collision")
            {
                var expectedSample = 1;
                if (mode == "multi")
                {
                    expectedSample = relative == "planned/effects/000.wav" ? 0 : 1;
                }
                else if (raw)
                {
                    expectedSample = relative == expectedPaths[0] ? 0 : 1;
                }
                Assert.Equal(expectedSample, sample);
            }
            var frames = 2;
            var rate = 16000;
            if (format == "VAB")
            {
                frames = sample == 0 ? 28 : 56;
                rate = mode switch { "fallback" or "empty" => 22050, "single" or "mixed" => 88200, _ => 44100 };
            }
            Assert.Equal(44 + frames * 2, wave.Length);
            Assert.Equal(0x46464952u, BinaryPrimitives.ReadUInt32LittleEndian(wave));
            Assert.Equal(36 + frames * 2, BinaryPrimitives.ReadInt32LittleEndian(wave.AsSpan(4, 4)));
            Assert.Equal(0x45564157u, BinaryPrimitives.ReadUInt32LittleEndian(wave.AsSpan(8, 4)));
            Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(wave.AsSpan(20, 2)));
            Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(wave.AsSpan(22, 2)));
            Assert.Equal(rate, BinaryPrimitives.ReadInt32LittleEndian(wave.AsSpan(24, 4)));
            Assert.Equal(rate * 2, BinaryPrimitives.ReadInt32LittleEndian(wave.AsSpan(28, 4)));
            Assert.Equal(2, BinaryPrimitives.ReadUInt16LittleEndian(wave.AsSpan(32, 2)));
            Assert.Equal(16, BinaryPrimitives.ReadUInt16LittleEndian(wave.AsSpan(34, 2)));
            Assert.Equal(frames * 2, BinaryPrimitives.ReadInt32LittleEndian(wave.AsSpan(40, 4)));
            for (var frame = 0; frame < frames; frame++)
            {
                var expectedPcm = format == "VAB" || frame == 0 ? first : -first;
                Assert.Equal(expectedPcm, BinaryPrimitives.ReadInt16LittleEndian(wave.AsSpan(44 + frame * 2, 2)));
            }
        }
        if (mode == "collision")
        {
            int[] expectedSamples = [0, 1];
            Assert.Equal(expectedSamples, sampleIdentities.Order().ToArray());
        }
    }
}
