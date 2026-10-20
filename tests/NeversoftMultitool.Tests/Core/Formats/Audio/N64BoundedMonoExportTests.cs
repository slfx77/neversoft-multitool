using System.Buffers.Binary;
using System.Runtime.InteropServices;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Media.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Pins bounded mono decoding, original decoded-wave loop replay and actual prepared-output admission.</summary>
public sealed class N64BoundedMonoExportTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>Literal ABI1 wrap/clamp samples remain an independent oracle for the advancing frame decoder.</summary>
    [Fact]
    public void CursorPreservesLiteralSignedAccumulatorVector()
    {
        var coefficients = new short[64];
        Array.Fill(coefficients, short.MaxValue, 8, 8);
        var book = new N64SoundToolsAdpcmBook(2, 4, coefficients);
        var encoded = Convert.FromHexString("C07777777777777777");
        short[] expected =
        [
            28672, 32767, 32767, -32768, -32768, 32767, 32767, -32768,
            -32768, -32768, 32767, 32767, -32768, -32768, 32767, 32767
        ];
        Assert.Equal(16, N64AdpcmDecoder.ValidateEncodedFrames(encoded, book, Token));
        var cursor = new N64AdpcmCursor(encoded, book, null);

        var actual = Enumerable.Range(0, expected.Length).Select(index => cursor.ReadSample(index, Token)).ToArray();

        Assert.Equal(expected, actual);
        Assert.Equal(expected, N64AdpcmDecoder.Decode(encoded, book));
    }

    /// <summary>Partial-frame checkpoints replay original samples and history; authored engine loop-state values are irrelevant.</summary>
    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 7)]
    [InlineData(7, 9)]
    [InlineData(8, 16)]
    [InlineData(15, 17)]
    [InlineData(16, 33)]
    [InlineData(17, 48)]
    public void CheckpointPreservesEveryLoopStartGranularity(int start, int end)
    {
        var prepared = CreatePrepared(start, end, 8_209);
        var mono = N64AdpcmDecoder.Decode(prepared.EncodedMono.Span, prepared.Playback.PointerWave.Book);
        var cursor = new N64AdpcmCursor(prepared.EncodedMono, prepared.Playback.PointerWave.Book, start);
        for (var frame = 0; frame < 8_209; frame++)
        {
            var sourceIndex = frame < end ? frame : start + (frame - end) % (end - start);
            Assert.Equal(mono[sourceIndex], cursor.ReadSample(sourceIndex, Token));
        }

        AssertCompleteWaveMatchesPublicArray(prepared);
        var loop = Assert.IsType<N64SoundToolsAdpcmLoop>(prepared.Playback.PointerWave.Loop);
        Assert.All(loop.State, value => Assert.Equal(short.MinValue, value));
    }

    /// <summary>Hard stops on both sides of source/loop/block boundaries retain complete independent WAV bytes.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(16)]
    [InlineData(33)]
    [InlineData(34)]
    [InlineData(4095)]
    [InlineData(4096)]
    [InlineData(4097)]
    [InlineData(8209)]
    public void FiniteHardStopPreservesExactArrayOutput(int outputFrames)
    {
        var prepared = CreatePrepared(7, 33, outputFrames);
        Assert.Equal(outputFrames, prepared.Plan.OutputSampleFrameCount);
        Assert.Null(prepared.WavLoop);

        AssertCompleteWaveMatchesPublicArray(prepared);
    }

    /// <summary>An unlooped effect repeat keeps its original zero tail and independent sampler-loop bytes.</summary>
    [Fact]
    public void EffectCycleBeyondNaturalWaveEndKeepsSilentTail()
    {
        var prepared = CreatePrepared(null, null, 100);
        var playback = prepared.Playback with
        {
            Continuation = prepared.Playback.Continuation with
            {
                Classification = N64SoundToolsFxContinuationResolver.InfiniteRepeatClassification
            },
            ControlTimeline = prepared.Playback.ControlTimeline with { RepeatMixerSampleCount = 100 }
        };
        var plan = N64SoundToolsEffectPcmRenderer.Prepare(prepared.DecodedSampleFrameCount, playback, Token);
        var loop = Assert.IsType<N64SoundToolsRenderedLoop>(plan.Loop);
        prepared = prepared with
        {
            Playback = playback,
            Plan = plan,
            WavLoop = new((uint)loop.StartSampleFrame, (uint)(loop.EndSampleFrameExclusive - 1), 0)
        };

        var actual = CollectWords(prepared);

        Assert.Equal(200, actual.Length);
        Assert.All(actual[(prepared.DecodedSampleFrameCount * 2)..], value => Assert.Equal(0, value));
        AssertCompleteWaveMatchesPublicArray(prepared);
    }

    /// <summary>Each enumeration starts with its own zero history and checkpoint while reusing its own output buffer.</summary>
    [Fact]
    public void ConcurrentEnumerationsDoNotShareMutableDecoderOrLoopState()
    {
        var prepared = CreatePrepared(15, 33, 8_209);
        var blocks = N64SoundToolsEffectPcmRenderer.RenderPreparedBlocks(prepared, Token);
        using var first = blocks.GetEnumerator();
        using var second = blocks.GetEnumerator();
        while (first.MoveNext())
        {
            var expected = first.Current.ToArray();
            Assert.True(second.MoveNext());
            Assert.Equal(expected, second.Current.ToArray());
            Assert.True(MemoryMarshal.TryGetArray(first.Current, out var left));
            Assert.True(MemoryMarshal.TryGetArray(second.Current, out var right));
            Assert.NotSame(left.Array, right.Array);
        }
        Assert.False(second.MoveNext());
    }

    /// <summary>The normal catalog preparation and block consumer allocate neither the large mono wave nor complete stereo output.</summary>
    [Fact]
    public void PreparedPathBorrowsOwnedEncodedWaveAndKeepsPcmAllocationBounded()
    {
        var fixture = BuildLongSources();
        var catalog = fixture.Open(cancellationToken: Token);
        var id = catalog.GetEffect(0, Token).Id;
        var warm = catalog.PrepareRender(id, Token);
        _ = ConsumeWithoutCollecting(warm);
        var before = GC.GetAllocatedBytesForCurrentThread();

        var prepared = catalog.PrepareRender(id, Token);
        var result = ConsumeWithoutCollecting(prepared);

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(1_048_576, prepared.DecodedSampleFrameCount);
        Assert.Equal(prepared.Plan.OutputSampleFrameCount, result.Frames);
        Assert.Equal(Math.Min(prepared.Plan.OutputSampleFrameCount, 4096) * 2, result.MaximumWords);
        Assert.True(result.SameBuffer);
        Assert.InRange(allocated, 0, 256 * 1024);
        Assert.True(MemoryMarshal.TryGetArray(warm.EncodedMono, out var original));
        Assert.True(MemoryMarshal.TryGetArray(prepared.EncodedMono, out var current));
        Assert.Same(original.Array, current.Array);
        Assert.NotSame(fixture.WaveData, current.Array);
        Assert.Equal(original.Offset, current.Offset);
        Assert.Equal(original.Count, current.Count);
    }

    /// <summary>A malformed unused frame after a finite hard stop is rejected before the session enters its publisher.</summary>
    [Fact]
    public void InvalidUnplayedTailRejectsBeforeOutputAdmission()
    {
        var fixture = BuildLongSources();
        var validCatalog = fixture.Open(cancellationToken: Token);
        var finite = validCatalog.PrepareRender(validCatalog.GetEffect(0, Token).Id, Token);
        Assert.True(finite.Plan.OutputSampleFrameCount < finite.DecodedSampleFrameCount - 16);
        fixture.WaveData[0x10 + 65_535 * N64AdpcmDecoder.FrameSize] = 0xD0;
        var catalog = fixture.Open(cancellationToken: Token);
        using var scratch = new N64CatalogScratchDirectory();
        var source = Path.Combine(scratch.Path, "source.z64");
        File.WriteAllText(source, "protected ROM input");
        using var session = new N64RomAudioSession(new FileSystemAssetSource(source), (_, token) =>
        {
            token.ThrowIfCancellationRequested();
            return catalog;
        });
        var entered = false;
        var destination = Path.Combine(scratch.Path, "absent", "result.wav");

        var error = Assert.Throws<InvalidDataException>(() => session.ConsumePreparedRender(
            catalog.GetEffect(0, Token).Id, (prepared, token) =>
            {
                entered = true;
                N64AudioOutput.WritePreparedRender(prepared, destination, [source], token);
            }, Token));

        Assert.Contains("frame 65535 scale 13", error.Message);
        Assert.False(entered);
        Assert.False(Directory.Exists(Path.GetDirectoryName(destination)));
        Assert.Equal("protected ROM input", File.ReadAllText(source));
    }

    /// <summary>Cancellation retains the linked token during a partially consumed decoded frame and never publishes another block.</summary>
    [Fact]
    public void CanceledCursorAndBlockProducerKeepOriginalToken()
    {
        var prepared = CreatePrepared(7, 33, 8_209);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var cursor = new N64AdpcmCursor(prepared.EncodedMono, prepared.Playback.PointerWave.Book, 7);
        _ = cursor.ReadSample(0, cancellation.Token);
        using var blocks = N64SoundToolsEffectPcmRenderer.RenderPreparedBlocks(prepared, cancellation.Token).GetEnumerator();
        Assert.True(blocks.MoveNext());
        cancellation.Cancel();

        var cursorError = Assert.ThrowsAny<OperationCanceledException>(() => cursor.ReadSample(1, cancellation.Token));
        var blockError = Assert.ThrowsAny<OperationCanceledException>(() => blocks.MoveNext());
        var validationError = Assert.ThrowsAny<OperationCanceledException>(() =>
            N64AdpcmDecoder.ValidateEncodedFrames(prepared.EncodedMono.Span,
                prepared.Playback.PointerWave.Book, cancellation.Token));

        Assert.Equal(cancellation.Token, cursorError.CancellationToken);
        Assert.Equal(cancellation.Token, blockError.CancellationToken);
        Assert.Equal(cancellation.Token, validationError.CancellationToken);
    }

    private static N64RomAudioPreparedRender CreatePrepared(int? loopStart, int? loopEnd, int outputFrames)
    {
        var catalog = N64RomAudioCatalogTests.BuildSources().Open(cancellationToken: Token);
        var original = catalog.PrepareRender(catalog.GetEffect(0, Token).Id, Token);
        var coefficients = new short[16];
        coefficients[6] = 512;
        coefficients[7] = -256;
        for (var index = 8; index < coefficients.Length; index++) { coefficients[index] = 1024; }
        var book = new N64SoundToolsAdpcmBook(2, 1, coefficients);
        byte[] encoded =
        [
            0x00, 0x78, 0xF1, 0x2E, 0x3D, 0x4C, 0x5B, 0x6A, 0x90,
            0x30, 0x12, 0x34, 0x56, 0x78, 0x9A, 0xBC, 0xDE, 0xF0,
            0xC0, 0x77, 0x88, 0x77, 0x88, 0x77, 0x88, 0x77, 0x88,
            0x10, 0x92, 0x3E, 0x45, 0x6F, 0x71, 0x8D, 0xAB, 0xC0
        ];
        var count = N64AdpcmDecoder.ValidateEncodedFrames(encoded, book, Token);
        var playback = original.Playback with
        {
            MixerOutputRateHz = 22050,
            NearestWavRateHz = 22050,
            PointerWave = original.Playback.PointerWave with
            {
                WaveLength = (uint)encoded.Length,
                Book = book,
                Loop = loopStart.HasValue
                    ? new N64SoundToolsAdpcmLoop((uint)loopStart.Value, (uint)loopEnd!.Value, uint.MaxValue,
                        Enumerable.Repeat(short.MinValue, 16).ToArray()) : null
            },
            ControlTimeline = original.Playback.ControlTimeline with
            {
                MixerRampSampleCount = 8,
                StopMixerSampleOffset = outputFrames,
                ControlUpdates =
                [
                    new N64SoundToolsEffectControlUpdate(0, 0, 0, 0, 0, 0, 16384, 8192, 16384, 8192, "fixed"),
                    new N64SoundToolsEffectControlUpdate(1, 0, 4096, 0, 0, 0, 16384, 8192, 0, 0, "boundary")
                ]
            }
        };
        return original with
        {
            Playback = playback,
            EncodedMono = encoded,
            DecodedSampleFrameCount = count,
            Plan = N64SoundToolsEffectPcmRenderer.Prepare(count, playback, Token),
            WavLoop = null
        };
    }

    private static void AssertCompleteWaveMatchesPublicArray(N64RomAudioPreparedRender prepared)
    {
        var mono = N64AdpcmDecoder.Decode(prepared.EncodedMono.Span, prepared.Playback.PointerWave.Book);
        var reference = N64SoundToolsEffectPcmRenderer.Render(mono, prepared.Playback, Token);
        Assert.Equal(reference.Plan, prepared.Plan);
        Assert.Equal(reference.InterleavedPcm16, CollectWords(prepared));
        Pcm16WaveLoop? loop = prepared.WavLoop is { } value
            ? new Pcm16WaveLoop(value.StartSampleFrame, value.EndSampleFrameInclusive, value.PlayCount) : null;
        using var expected = new MemoryStream();
        WaveExporter.WritePcm16(expected, prepared.Playback.NearestWavRateHz, 2, reference.InterleavedPcm16, loop);
        using var actual = new MemoryStream();
        WaveExporter.WritePcm16Blocks(actual, prepared.Playback.NearestWavRateHz, 2,
            prepared.Plan.OutputSampleFrameCount,
            N64SoundToolsEffectPcmRenderer.RenderPreparedBlocks(prepared, Token), loop, Token);
        Assert.Equal(expected.ToArray(), actual.ToArray());
    }

    private static short[] CollectWords(N64RomAudioPreparedRender prepared)
    {
        var words = new List<short>();
        foreach (var block in N64SoundToolsEffectPcmRenderer.RenderPreparedBlocks(prepared, Token))
        {
            words.AddRange(block.ToArray());
        }
        return words.ToArray();
    }

    private static (long Frames, int MaximumWords, bool SameBuffer) ConsumeWithoutCollecting(N64RomAudioPreparedRender prepared)
    {
        long frames = 0;
        var maximum = 0;
        short[]? first = null;
        var same = true;
        foreach (var block in N64SoundToolsEffectPcmRenderer.RenderPreparedBlocks(prepared, Token))
        {
            Assert.True(MemoryMarshal.TryGetArray(block, out var segment));
            first ??= segment.Array;
            same &= ReferenceEquals(first, segment.Array);
            frames += block.Length / 2;
            maximum = Math.Max(maximum, block.Length);
        }
        return (frames, maximum, same);
    }

    private static N64RomAudioCatalogTests.SyntheticSources BuildLongSources()
    {
        var fixture = N64RomAudioCatalogTests.BuildSources();
        const int encodedLength = 65_536 * N64AdpcmDecoder.FrameSize;
        const int secondBase = 0x10 + encodedLength;
        const int thirdBase = secondBase + 0x10;
        var wave = new byte[thirdBase + 18];
        fixture.WaveData.AsSpan(0, 0x10).CopyTo(wave);
        wave.AsSpan(0x10, encodedLength).Fill(0x11);
        fixture.WaveData.AsSpan(0x30, 9).CopyTo(wave.AsSpan(secondBase));
        fixture.WaveData.AsSpan(0x40, 18).CopyTo(wave.AsSpan(thirdBase));
        BinaryPrimitives.WriteUInt32BigEndian(fixture.PointerData.AsSpan(0x30 + 4), encodedLength);
        BinaryPrimitives.WriteUInt32BigEndian(fixture.PointerData.AsSpan(0xD0), secondBase);
        BinaryPrimitives.WriteUInt32BigEndian(fixture.PointerData.AsSpan(0x1A0), thirdBase);
        return fixture with { WaveData = wave };
    }
}
