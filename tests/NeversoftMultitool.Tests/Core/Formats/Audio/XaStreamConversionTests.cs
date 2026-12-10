using System.Buffers.Binary;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Tests.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Qualifies standalone XA source conversion against the unchanged byte-array API and source ownership rules.</summary>
public sealed class XaStreamConversionTests
{
    /// <summary>Fragmented reads preserve complete WAV bytes, each sector's coding, channel order and prediction.</summary>
    /// <param name="kind">The legacy encoded layout to compare.</param>
    [Theory]
    [InlineData("mono")]
    [InlineData("stereo")]
    [InlineData("multichannel")]
    [InlineData("raw")]
    public void SeekableRemainingRangeMatchesLegacyBytesWithBoundedReads(string kind)
    {
        using var fixture = new XaStreamConversionFixture();
        var data = XaStreamConversionFixture.Create(kind);
        var expected = XaDecoder.ConvertToWav(data, "audio", fixture.Expected);
        var prefixed = new byte[data.Length + 17];
        prefixed.AsSpan(0, 17).Fill(0xff);
        data.CopyTo(prefixed, 17);
        using var cursor = new StrObservedStream(prefixed) { MaximumRead = 7, Position = 17 };
        using var source = new WavePassThroughTestSource("original.xa", () => cursor);

        var actual = XaDecoder.ConvertSourceToWav(source, "audio", fixture.Actual,
            TestContext.Current.CancellationToken);

        AssertEquivalent(fixture, expected, actual);
        Assert.True(actual.Success);
        AssertDecodedFormat(fixture.Actual, kind);
        Assert.InRange(cursor.MaximumRequest, 1, XaStreamConversionFixture.SectorBytes);
        Assert.True(cursor.WasDisposed);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>A cursor without length or seek support uses bounded capture and still matches the exact old output.</summary>
    /// <param name="kind">The sectored or raw legacy format captured from a forward-only cursor.</param>
    [Theory]
    [InlineData("multichannel")]
    [InlineData("raw")]
    public void ForwardOnlyCaptureMatchesLegacyAndRetiresOnlyCursor(string kind)
    {
        using var fixture = new XaStreamConversionFixture();
        var data = XaStreamConversionFixture.Create(kind);
        var expected = XaDecoder.ConvertToWav(data, "audio", fixture.Expected);
        using var cursor = new WavePassThroughTestStream(new MemoryStream(data, writable: false),
            maximumRead: 7, exposeLength: false);
        using var source = new WavePassThroughTestSource("original.xa", () => cursor);

        var actual = XaDecoder.ConvertSourceToWav(source, "audio", fixture.Actual,
            TestContext.Current.CancellationToken);

        AssertEquivalent(fixture, expected, actual);
        Assert.True(actual.Success);
        Assert.Equal(data.Length, cursor.BytesRead);
        Assert.InRange(cursor.MaximumRequested, 1, 64 * 1024);
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>A later malformed repeated header rejects all sectored output and retains the integral raw fallback.</summary>
    /// <param name="sectors">Two sectors reject the format; four sectors also form integral raw groups.</param>
    /// <param name="success">The unchanged whole-input discriminator's expected outcome.</param>
    [Theory]
    [InlineData(2, false)]
    [InlineData(4, true)]
    public void MalformedLaterSubheaderMatchesLegacyFallback(int sectors, bool success)
    {
        using var fixture = new XaStreamConversionFixture();
        var data = XaStreamConversionFixture.Join(Enumerable.Range(0, sectors)
            .Select(index => XaStreamConversionFixture.Audio((byte)(index + 1), 0, 0x21)).ToArray());
        data[(sectors - 1) * XaStreamConversionFixture.SectorBytes + 4] ^= 1;
        var expected = XaDecoder.ConvertToWav(data, "audio", fixture.Expected);
        using var cursor = new StrObservedStream(data) { MaximumRead = 7 };
        using var source = new WavePassThroughTestSource("malformed.xa", () => cursor);

        var actual = XaDecoder.ConvertSourceToWav(source, "audio", fixture.Actual,
            TestContext.Current.CancellationToken);

        Assert.Equal(success, expected.Success);
        AssertEquivalent(fixture, expected, actual);
        Assert.False(Directory.Exists(Path.Combine(fixture.Actual, "audio")));
        Assert.True(cursor.WasDisposed);
    }

    /// <summary>The registered operation streams a physical source, while an explicit payload keeps the byte route.</summary>
    /// <param name="prepared">Whether the caller already supplied an independent encoded payload.</param>
    /// <returns>Completion after actual operation dispatch and cursor retirement.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OperationStreamsPhysicalSourceButHonorsPreparedPayload(bool prepared)
    {
        using var fixture = new XaStreamConversionFixture();
        var original = XaStreamConversionFixture.Create("multichannel");
        var payload = XaStreamConversionFixture.Create("mono");
        var path = Path.Combine(fixture.Root, "audio.xa");
        await File.WriteAllBytesAsync(path, original, TestContext.Current.CancellationToken);
        using var source = new WavePassThroughTestSource("audio.xa", () => File.OpenRead(path), path);
        var request = new AudioConversionRequest(source, "audio.xa", "XA", fixture.Actual, "planned")
        {
            Payload = prepared ? payload : null
        };
        var expected = XaDecoder.ConvertToWav(prepared ? payload : original, "planned", fixture.Expected);

        var actual = await new AudioConversionOperation().ExecuteAsync(request, TestContext.Current.CancellationToken);

        AssertEquivalent(fixture, expected, actual);
        Assert.True(actual.Success);
        Assert.Equal(prepared ? 0 : 1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Equal(original, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Equal(original.Length, exclusive.Length);
    }

    /// <summary>The flat CLI disambiguates a same-stem XA and VAG without losing either complete legacy WAV.</summary>
    [Fact]
    public void CliCollisionRenamedXaPreservesBothLegacyOutputs()
    {
        using var fixture = new XaStreamConversionFixture();
        var xa = XaStreamConversionFixture.Create("mono");
        var vag = new byte[16];
        File.WriteAllBytes(Path.Combine(fixture.Root, "same.xa"), xa);
        File.WriteAllBytes(Path.Combine(fixture.Root, "same.vag"), vag);
        var stems = AudioOutputStemPlanner.Plan([
            new AudioOutputStemInput("same.xa", "same.xa"),
            new AudioOutputStemInput("same.vag", "same.vag")]);
        Assert.NotEqual(stems[0], stems[1]);
        Assert.NotEqual("same", stems[0]);
        Assert.NotEqual("same", stems[1]);
        Assert.True(XaDecoder.ConvertToWav(xa, stems[0], fixture.Expected).Success);
        Assert.True(VagDecoder.ConvertToWav(vag, stems[1], fixture.Expected).Success);

        var exitCode = AudioCommand.Execute(fixture.Root, fixture.Actual, false, 0,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(0, exitCode);
        var paths = XaStreamConversionFixture.Files(fixture.Expected);
        Assert.Equal(2, paths.Length);
        Assert.Equal(paths, XaStreamConversionFixture.Files(fixture.Actual));
        foreach (var path in paths)
        {
            Assert.Equal(File.ReadAllBytes(Path.Combine(fixture.Expected, path)),
                File.ReadAllBytes(Path.Combine(fixture.Actual, path)));
        }
        Assert.Equal(xa, File.ReadAllBytes(Path.Combine(fixture.Root, "same.xa")));
        Assert.Equal(vag, File.ReadAllBytes(Path.Combine(fixture.Root, "same.vag")));
    }

    /// <summary>A canceled request never opens a source or creates an output stage.</summary>
    [Fact]
    public void PreCanceledRequestDoesNotOpenSource()
    {
        using var fixture = new XaStreamConversionFixture();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.Cancel();
        using var source = new WavePassThroughTestSource("audio.xa", () => throw new InvalidOperationException("Opened"));

        var failure = Assert.Throws<OperationCanceledException>(() =>
            XaDecoder.ConvertSourceToWav(source, "audio", fixture.Actual, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(0, source.Opens);
        Assert.Empty(XaStreamConversionFixture.Files(fixture.Actual));
        Assert.False(source.Disposed);
    }

    /// <summary>Cancellation while decoding the first payload removes its stage and preserves the previous final file.</summary>
    [Fact]
    public void CancellationBeforeFirstInstallPreservesExistingDestination()
    {
        using var fixture = new XaStreamConversionFixture();
        var destination = Path.Combine(fixture.Actual, "audio.wav");
        byte[] sentinel = [9, 7, 5];
        File.WriteAllBytes(destination, sentinel);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var cursor = new StrObservedStream(XaStreamConversionFixture.Create("mono")) { MaximumRead = 7 };
        cursor.AfterRead = () =>
        {
            if (cursor.Position % XaStreamConversionFixture.SectorBytes > 8)
            {
                cancellation.Cancel();
            }
        };
        using var source = new WavePassThroughTestSource("audio.xa", () => cursor);

        var failure = Assert.Throws<OperationCanceledException>(() =>
            XaDecoder.ConvertSourceToWav(source, "audio", fixture.Actual, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(sentinel, File.ReadAllBytes(destination));
        Assert.Equal(["audio.wav"], XaStreamConversionFixture.Files(fixture.Actual));
        Assert.True(cursor.WasDisposed);
    }

    /// <summary>Later cancellation or original source I/O failure retains the committed first channel and no later output.</summary>
    /// <param name="cancel">Whether the next-channel read cancels or throws the exact source exception.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InterruptionAfterFirstChannelPreservesCommittedOutput(bool cancel)
    {
        using var fixture = new XaStreamConversionFixture();
        var data = XaStreamConversionFixture.Create("multichannel");
        Assert.True(XaDecoder.ConvertToWav(data, "audio", fixture.Expected).Success);
        var directory = Directory.CreateDirectory(Path.Combine(fixture.Actual, "audio")).FullName;
        var first = Path.Combine(directory, "ch02.wav");
        var second = Path.Combine(directory, "ch05.wav");
        byte[] sentinel = [9, 7, 5];
        File.WriteAllBytes(second, sentinel);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var expectedFailure = new IOException("Second channel source read failed.");
        using var cursor = new StrObservedStream(data) { MaximumRead = 7 };
        long bytesAtInterruption = -1;
        cursor.AfterRead = () =>
        {
            if (!File.Exists(first))
            {
                return;
            }
            bytesAtInterruption = cursor.BytesRead;
            if (cancel)
            {
                cancellation.Cancel();
            }
            else
            {
                throw expectedFailure;
            }
        };
        using var source = new WavePassThroughTestSource("audio.xa", () => cursor);

        if (cancel)
        {
            var failure = Assert.Throws<OperationCanceledException>(() =>
                XaDecoder.ConvertSourceToWav(source, "audio", fixture.Actual, cancellation.Token));
            Assert.Equal(cancellation.Token, failure.CancellationToken);
        }
        else
        {
            Assert.Same(expectedFailure, Assert.Throws<IOException>(() =>
                XaDecoder.ConvertSourceToWav(source, "audio", fixture.Actual, cancellation.Token)));
        }

        Assert.Equal(File.ReadAllBytes(Path.Combine(fixture.Expected, "audio", "ch02.wav")), File.ReadAllBytes(first));
        Assert.Equal(sentinel, File.ReadAllBytes(second));
        Assert.Equal([Path.Combine("audio", "ch02.wav"), Path.Combine("audio", "ch05.wav")],
            XaStreamConversionFixture.Files(fixture.Actual));
        Assert.True(bytesAtInterruption > 0);
        Assert.Equal(bytesAtInterruption, cursor.BytesRead);
        Assert.True(cursor.WasDisposed);
        Assert.False(source.Disposed);
    }

    /// <summary>An ordinary later output conflict retains the legacy failure result and the earlier committed channel.</summary>
    [Fact]
    public void LaterOutputFailureReturnsLegacyZeroCountWithoutDeletingFirstChannel()
    {
        using var fixture = new XaStreamConversionFixture();
        var data = XaStreamConversionFixture.Create("multichannel");
        Assert.True(XaDecoder.ConvertToWav(data, "audio", fixture.Expected).Success);
        var conflict = Path.Combine(fixture.Actual, "audio", "ch05.wav");
        Directory.CreateDirectory(conflict);
        using var cursor = new StrObservedStream(data);
        using var source = new WavePassThroughTestSource("audio.xa", () => cursor);

        var result = XaDecoder.ConvertSourceToWav(source, "audio", fixture.Actual, TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal(0, result.SamplesWritten);
        Assert.False(string.IsNullOrEmpty(result.ErrorMessage));
        var first = Path.Combine("audio", "ch02.wav");
        Assert.Equal([first], XaStreamConversionFixture.Files(fixture.Actual));
        Assert.Equal(File.ReadAllBytes(Path.Combine(fixture.Expected, first)), File.ReadAllBytes(Path.Combine(fixture.Actual, first)));
        Assert.True(Directory.Exists(conflict));
        Assert.True(cursor.WasDisposed);
    }

    /// <summary>
    ///     A channel that changes rate is left out before any WAV is written and every other channel is written, the
    ///     ones after it included; the byte and the stream paths write the same files and name the channel left out.
    /// </summary>
    [Fact]
    public void ChannelThatChangesRateIsLeftOutAndTheOthersAreWritten()
    {
        using var fixture = new XaStreamConversionFixture();
        var data = XaStreamConversionFixture.Join(XaStreamConversionFixture.Audio(1, 0, 0x21),
            XaStreamConversionFixture.Audio(3, 0, 0x21), XaStreamConversionFixture.Audio(3, 4, 0),
            XaStreamConversionFixture.Audio(5, 0, 0x43), XaStreamConversionFixture.Audio(1, 0, 0));
        var expected = XaDecoder.ConvertToWav(data, "audio", fixture.Expected);
        using var cursor = new StrObservedStream(data);
        using var source = new WavePassThroughTestSource("audio.xa", () => cursor);
        var token = TestContext.Current.CancellationToken;

        var actual = XaDecoder.ConvertSourceToWav(source, "audio", fixture.Actual, token);

        AssertEquivalent(fixture, expected, actual);
        Assert.False(actual.Success);
        Assert.Equal(2, actual.SamplesWritten);
        Assert.Equal("XA channel 3 changes sample rate between sectors and was not converted; 2 other channels were "
                     + "written.", actual.ErrorMessage);
        Assert.Equal([Path.Combine("audio", "ch01.wav"), Path.Combine("audio", "ch05.wav")],
            XaStreamConversionFixture.Files(fixture.Actual));
        Assert.Equal("XA channel 2 changes sample rate between sectors.",
            XaDecoder.ConvertToWav(XaStreamConversionFixture.Create("mixed-rate"), "alone", fixture.Root).ErrorMessage);
    }

    /// <summary>A failed cursor close retains the completed result and installed bytes until that exact cursor can retire.</summary>
    /// <returns>Completion after explicitly retrying the retained cursor owner.</returns>
    [Fact]
    public async Task CloseFailureRetainsCompletedResultAndOutput()
    {
        using var fixture = new XaStreamConversionFixture();
        var data = XaStreamConversionFixture.Create("mono");
        var expected = XaDecoder.ConvertToWav(data, "audio", fixture.Expected);
        var closeFailure = new IOException("XA cursor remains held.");
        using var cursor = new AudioRetirementTestStream(data) { CloseFailure = closeFailure, CloseFailuresRemaining = 1 };
        using var source = new WavePassThroughTestSource("audio.xa", () => cursor);

        var failure = Assert.Throws<IOException>(() =>
            XaDecoder.ConvertSourceToWav(source, "audio", fixture.Actual, TestContext.Current.CancellationToken));

        Assert.Same(closeFailure, failure);
        Assert.Same(cursor, failure.Data["AudioSourceInput.InputRetirement"]);
        AssertEquivalent(fixture, expected, Assert.IsType<AudioConvertResult>(failure.Data["AudioSourceInput.OperationResult"]));
        Assert.False(cursor.Closed);
        var retirement = AudioSourceInput.GetRetirement(failure);
        Assert.NotNull(retirement);
        await retirement.DisposeAsync();
        Assert.True(cursor.Closed);
        Assert.Equal(2, cursor.DisposeAttempts);
        Assert.False(source.Disposed);
    }

    /// <summary>Compares the complete legacy result and every final or unexpectedly retained staged file.</summary>
    /// <param name="fixture">The two independently owned output roots.</param>
    /// <param name="expected">The unchanged byte decoder's result.</param>
    /// <param name="actual">The new source converter's result.</param>
    private static void AssertEquivalent(XaStreamConversionFixture fixture, AudioConvertResult expected, AudioConvertResult actual)
    {
        Assert.Equal(expected.Success, actual.Success);
        Assert.Equal(expected.SamplesWritten, actual.SamplesWritten);
        Assert.Equal(expected.ErrorMessage, actual.ErrorMessage);
        Assert.Equal(expected.Skipped, actual.Skipped);
        Assert.Equal(expected.Notice, actual.Notice);
        var paths = XaStreamConversionFixture.Files(fixture.Expected);
        Assert.Equal(paths, XaStreamConversionFixture.Files(fixture.Actual));
        foreach (var path in paths)
        {
            Assert.Equal(File.ReadAllBytes(Path.Combine(fixture.Expected, path)), File.ReadAllBytes(Path.Combine(fixture.Actual, path)));
        }
    }

    /// <summary>Checks independent declared formats and nonzero predictor carry into the second encoded window.</summary>
    /// <param name="directory">The actual source conversion output.</param>
    /// <param name="kind">The fixture's explicitly chosen original coding layout.</param>
    private static void AssertDecodedFormat(string directory, string kind)
    {
        if (kind == "multichannel")
        {
            AssertWave(Path.Combine(directory, "audio", "ch02.wav"), 37800, 1, 2 * XaStreamConversionFixture.SamplesPerSector,
                XaStreamConversionFixture.SamplesPerSector);
            // A mono sector of a stereo channel is spread to both sides: twice a stereo sector's samples.
            AssertWave(Path.Combine(directory, "audio", "ch05.wav"), 18900, 2, 3 * XaStreamConversionFixture.SamplesPerSector,
                XaStreamConversionFixture.SamplesPerSector);
            AssertWave(Path.Combine(directory, "audio", "ch07.wav"), 37800, 2, 3 * XaStreamConversionFixture.SamplesPerSector,
                2 * XaStreamConversionFixture.SamplesPerSector);
            return;
        }
        AssertWave(Path.Combine(directory, "audio.wav"), kind == "stereo" ? 18900 : 37800, kind == "mono" ? 1 : 2,
            kind switch { "raw" => 3 * 224, "stereo" => 3 * XaStreamConversionFixture.SamplesPerSector,
                _ => 2 * XaStreamConversionFixture.SamplesPerSector },
            kind == "raw" ? 224 : XaStreamConversionFixture.SamplesPerSector);
    }

    /// <summary>Verifies PCM layout, exact data extent and actual prediction after an encoded zero-input boundary.</summary>
    /// <param name="path">One complete installed WAV.</param>
    /// <param name="rate">Its independently declared rate.</param>
    /// <param name="channels">Its independently declared PCM channel count.</param>
    /// <param name="samples">The complete interleaved sample count.</param>
    /// <param name="boundary">The first sample whose encoded input is zero but whose history is retained.</param>
    private static void AssertWave(string path, int rate, int channels, int samples, int boundary)
    {
        var wave = File.ReadAllBytes(path);
        Assert.Equal(rate, BinaryPrimitives.ReadInt32LittleEndian(wave.AsSpan(24)));
        Assert.Equal(channels, BinaryPrimitives.ReadUInt16LittleEndian(wave.AsSpan(22)));
        Assert.Equal(samples * sizeof(short), BinaryPrimitives.ReadInt32LittleEndian(wave.AsSpan(40)));
        Assert.Equal(44 + samples * sizeof(short), wave.Length);
        Assert.NotEqual((short)0, BinaryPrimitives.ReadInt16LittleEndian(wave.AsSpan(44 + boundary * sizeof(short))));
    }
}
