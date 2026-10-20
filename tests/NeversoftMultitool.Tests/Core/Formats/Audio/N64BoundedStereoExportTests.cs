using System.Collections;
using System.Runtime.InteropServices;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Media.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Exercises bounded stereo production and the normal N64 export owner without changing mono decoding.</summary>
public sealed class N64BoundedStereoExportTests
{
    private static readonly byte[] Sentinel = [0x51, 0x52, 0x53, 0x54];
    private static readonly short[] HalfQuarterGain = [500, 250];
    private static readonly short[] RepeatedHalfQuarterGain = [500, 250, 500, 250];
    private static readonly short[] SilentFrames = [0, 0, 0, 0];
    private static readonly short[] SilentFrame = [0, 0];
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>The shared writer receives exact full windows and a nonempty final tail.</summary>
    [Theory]
    [InlineData(16)]
    [InlineData(4096)]
    [InlineData(4112)]
    [InlineData(8208)]
    public void BlocksPreservePublicRenderAndWaveBytesAcrossWindows(int frames)
    {
        var playback = CreatePlayback(frames);
        var mono = Enumerable.Range(0, frames).Select(index => unchecked((short)(index * 37))).ToArray();
        var expected = N64SoundToolsEffectPcmRenderer.Render(mono, playback, Token);
        var plan = N64SoundToolsEffectPcmRenderer.Prepare(mono, playback, Token);
        using var reference = new MemoryStream();
        WaveExporter.WritePcm16(reference, playback.NearestWavRateHz, 2, expected.InterleavedPcm16);
        using var actual = new MemoryStream();

        var written = WaveExporter.WritePcm16Blocks(actual, playback.NearestWavRateHz, 2,
            N64SoundToolsEffectPcmRenderer.RenderPreparedBlocks(mono, playback, plan, Token), Token);

        Assert.Equal(frames, written);
        Assert.Equal(reference.ToArray(), actual.ToArray());
        Assert.Equal(mono, Enumerable.Range(0, frames).Select(index => unchecked((short)(index * 37))));
    }

    /// <summary>Literal half/quarter gains and the eight-sample target boundary independently pin timing across windows.</summary>
    [Fact]
    public void ControlBoundaryUsesOriginalGlobalFrameAndIndependentSampleVector()
    {
        var playback = CreatePlayback(4112);
        var mono = Enumerable.Repeat((short)1000, 4112).ToArray();
        var plan = N64SoundToolsEffectPcmRenderer.Prepare(mono, playback, Token);
        using var cursor = N64SoundToolsEffectPcmRenderer.RenderPreparedBlocks(mono, playback, plan, Token).GetEnumerator();
        Assert.True(cursor.MoveNext());
        Assert.Equal(8192, cursor.Current.Length);
        Assert.Equal(HalfQuarterGain, cursor.Current.Span[^2..].ToArray());
        Assert.True(cursor.MoveNext());
        Assert.Equal(32, cursor.Current.Length);
        Assert.Equal(RepeatedHalfQuarterGain, cursor.Current.Span[..4].ToArray());
        Assert.Equal(SilentFrames, cursor.Current.Span.Slice(16, 4).ToArray());
        Assert.Equal(SilentFrame, cursor.Current.Span[^2..].ToArray());
        Assert.False(cursor.MoveNext());
    }

    /// <summary>Measures only the stereo producer after its mono input/metadata exist; mono and ROM storage remain unbounded here.</summary>
    [Fact]
    public void StereoProducerReusesOneBufferWithoutAllocatingItsCompleteOutput()
    {
        var playback = CreatePlayback(1_048_576);
        var mono = new short[1_048_576];
        var plan = N64SoundToolsEffectPcmRenderer.Prepare(mono, playback, Token);
        _ = ConsumeBlocks(mono, playback, plan, Token);
        var before = GC.GetAllocatedBytesForCurrentThread();

        var measured = ConsumeBlocks(mono, playback, plan, Token);

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(1_048_576, measured.Frames);
        Assert.Equal(8192, measured.MaximumWords);
        Assert.True(measured.SameBuffer);
        Assert.InRange(allocated, 0, 64 * 1024);
    }

    /// <summary>The original public array limit remains eager even though the new consumer could stream more frames.</summary>
    [Fact]
    public void OriginalArrayLimitStillRejectsBeforeAnyOutputAdmission()
    {
        var mono = new short[16];
        var playback = CreatePlayback(mono.Length);
        playback = playback with
        {
            PointerWave = playback.PointerWave with
            {
                Loop = new N64SoundToolsAdpcmLoop(0, 16, uint.MaxValue, [])
            },
            ControlTimeline = playback.ControlTimeline with { StopMixerSampleOffset = Array.MaxLength / 2L + 1 }
        };
        var error = Assert.Throws<InvalidDataException>(() =>
            N64SoundToolsEffectPcmRenderer.Render(mono, playback, Token));
        Assert.Equal("rendered N64 effect exceeds the runtime PCM array limit", error.Message);
    }

    /// <summary>The actual batch method used by ConvertN64Rom publishes exact loop-free renders and unchanged report membership.</summary>
    [Fact]
    public void NormalBatchPublishesExactPreparedRendersAndRetainsReportContract()
    {
        var catalog = N64RomAudioCatalogTests.BuildSources().Open(cancellationToken: Token);
        using var scratch = new N64CatalogScratchDirectory();
        var source = WriteSource(scratch.Path);
        using var session = CreateSession(source, catalog);
        var output = Path.Combine(scratch.Path, "export");

        var result = N64AudioOutput.ExportAll(session, output, [source], Token);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(4, result.SamplesWritten);
        foreach (var entry in catalog.Enumerate(Token).Where(entry => entry.IsPlayable))
        {
            var rendered = catalog.Render(entry.Id, Token);
            var actual = File.ReadAllBytes(N64AudioOutput.ResolveOutputPath(output, entry.OutputRelativePath));
            Assert.Equal(ExpectedWave(rendered), actual);
        }
        using var report = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "catalog.json")));
        Assert.Equal("completed", report.RootElement.GetProperty("completionState").GetString());
        Assert.Equal(4, report.RootElement.GetProperty("samplesWritten").GetInt32());
        Assert.Equal(6, report.RootElement.GetProperty("unavailableEntries").GetInt32());
        Assert.Empty(report.RootElement.GetProperty("failures").EnumerateArray());
        Assert.Equal("protected ROM input", File.ReadAllText(source));
        AssertNoTemporaryFiles(scratch.Path);
    }

    /// <summary>Late malformed ADPCM is completely rejected before the session calls the output publisher.</summary>
    [Fact]
    public void MalformedEncodedFrameFailsBeforePreparedPublisher()
    {
        var fixture = N64RomAudioCatalogTests.BuildSources();
        fixture.WaveData[0x19] = 0xD0;
        var catalog = fixture.Open(cancellationToken: Token);
        using var scratch = new N64CatalogScratchDirectory();
        var source = WriteSource(scratch.Path);
        using var session = CreateSession(source, catalog);
        var entered = false;
        var output = Path.Combine(scratch.Path, "absent", "result.wav");

        Assert.Throws<InvalidDataException>(() => session.ConsumePreparedRender(catalog.GetEffect(0, Token).Id,
            (prepared, token) =>
            {
                entered = true;
                N64AudioOutput.WritePreparedRender(prepared, output, [source], token);
            }, Token));

        Assert.False(entered);
        Assert.False(Directory.Exists(Path.GetDirectoryName(output)));
        Assert.Equal("protected ROM input", File.ReadAllText(source));
        AssertNoTemporaryFiles(scratch.Path);
    }

    /// <summary>A session disposed between blocks still cancels the synchronous producer's original linked lifetime.</summary>
    [Fact]
    public void SessionLifetimeRemainsLinkedThroughBlockConsumption()
    {
        var catalog = N64RomAudioCatalogTests.BuildSources().Open(cancellationToken: Token);
        using var scratch = new N64CatalogScratchDirectory();
        var source = WriteSource(scratch.Path);
        using var session = CreateSession(source, catalog);

        Assert.ThrowsAny<OperationCanceledException>(() => session.ConsumePreparedRender(catalog.GetEffect(1, Token).Id,
            (prepared, token) =>
            {
                Assert.True(prepared.Plan.OutputSampleFrameCount > 4096);
                using var cursor = N64SoundToolsEffectPcmRenderer.RenderPreparedBlocks(prepared, token).GetEnumerator();
                Assert.True(cursor.MoveNext());
                session.Dispose();
                var canceled = Assert.ThrowsAny<OperationCanceledException>(() => cursor.MoveNext());
                Assert.Equal(token, canceled.CancellationToken);
                token.ThrowIfCancellationRequested();
            }, Token));
    }

    /// <summary>Cancellation after the complete staged WAV is written preserves an old output and removes its exact stage.</summary>
    [Fact]
    public void FinalSourceRecheckCancellationPreservesDestinationAndCleansStage()
    {
        var catalog = N64RomAudioCatalogTests.BuildSources().Open(cancellationToken: Token);
        var prepared = catalog.PrepareRender(catalog.GetEffect(1, Token).Id, Token);
        Assert.Null(prepared.WavLoop);
        using var scratch = new N64CatalogScratchDirectory();
        var source = WriteSource(scratch.Path);
        var output = Path.Combine(scratch.Path, "result.wav");
        File.WriteAllBytes(output, Sentinel);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var reads = 0;
        var sources = new ObservedSources(source, () =>
        {
            if (++reads == 2)
            {
                var stage = Assert.Single(Directory.GetFiles(scratch.Path, ".result.wav.*.tmp"));
                Assert.Equal(44 + prepared.Plan.OutputSampleFrameCount * 4, new FileInfo(stage).Length);
                Assert.Equal(Sentinel, File.ReadAllBytes(output));
                cancellation.Cancel();
            }
        });

        Assert.ThrowsAny<OperationCanceledException>(() =>
            N64AudioOutput.WritePreparedRender(prepared, output, sources, cancellation.Token));

        Assert.Equal(2, reads);
        Assert.Equal(Sentinel, File.ReadAllBytes(output));
        Assert.Equal("protected ROM input", File.ReadAllText(source));
        AssertNoTemporaryFiles(scratch.Path);
    }

    /// <summary>Sampler-loop output matches the independent public array render and exact smpl serialization.</summary>
    [Fact]
    public void SamplerLoopRetainsOriginalArrayWriterAndExactWaveBytes()
    {
        var catalog = N64RomAudioCatalogTests.BuildSources().Open(cancellationToken: Token);
        var original = catalog.PrepareRender(catalog.GetEffect(1, Token).Id, Token);
        var playback = original.Playback with
        {
            InitialEvent = original.Playback.InitialEvent with
            {
                LengthMode = N64SoundToolsFxInitialEventResolver.IndefiniteLengthMode
            },
            ControlTimeline = original.Playback.ControlTimeline with { SettledMixerSampleOffset = 9000 }
        };
        var originalMono = N64AdpcmDecoder.Decode(original.EncodedMono.Span, original.Playback.PointerWave.Book);
        var expected = N64SoundToolsEffectPcmRenderer.Render(originalMono, playback, Token);
        var loop = Assert.IsType<N64SoundToolsRenderedLoop>(expected.Plan.Loop);
        var wavLoop = new Pcm16WavLoop((uint)loop.StartSampleFrame, (uint)(loop.EndSampleFrameExclusive - 1), 0);
        var prepared = original with { Playback = playback, Plan = expected.Plan, WavLoop = wavLoop };
        using var scratch = new N64CatalogScratchDirectory();
        var source = WriteSource(scratch.Path);
        var output = Path.Combine(scratch.Path, "loop.wav");

        N64AudioOutput.WritePreparedRender(prepared, output, [source], Token);

        Assert.Equal(ExpectedWave(new N64RomAudioRenderResult(prepared.Entry, playback, expected,
            prepared.CueReference, wavLoop)), File.ReadAllBytes(output));
        Assert.Equal(44 + expected.InterleavedPcm16.Length * sizeof(short) + 68, new FileInfo(output).Length);
        AssertNoTemporaryFiles(scratch.Path);
    }

    /// <summary>Failed replacement of an existing directory leaves its source and directory intact and discards the stage.</summary>
    [Fact]
    public void OutputFailureRetainsInputAndCleansExactStage()
    {
        var catalog = N64RomAudioCatalogTests.BuildSources().Open(cancellationToken: Token);
        var prepared = catalog.PrepareRender(catalog.GetEffect(0, Token).Id, Token);
        using var scratch = new N64CatalogScratchDirectory();
        var source = WriteSource(scratch.Path);
        var output = Path.Combine(scratch.Path, "result.wav");
        Directory.CreateDirectory(output);

        var failure = Record.Exception(() => N64AudioOutput.WritePreparedRender(prepared, output, [source], Token));

        Assert.True(failure is IOException or UnauthorizedAccessException, failure?.ToString());
        Assert.True(Directory.Exists(output));
        Assert.Equal("protected ROM input", File.ReadAllText(source));
        AssertNoTemporaryFiles(scratch.Path);
    }

    private static N64SoundToolsEffectPlayback CreatePlayback(int frames)
    {
        var catalog = N64RomAudioCatalogTests.BuildSources().Open(cancellationToken: Token);
        var original = catalog.PrepareRender(catalog.GetEffect(0, Token).Id, Token).Playback;
        return original with
        {
            MixerOutputRateHz = 22050,
            NearestWavRateHz = 22050,
            PointerWave = original.PointerWave with { WaveLength = checked((uint)(frames / 16 * 9)), Loop = null },
            ControlTimeline = original.ControlTimeline with
            {
                MixerRampSampleCount = 8,
                StopMixerSampleOffset = frames + 1L,
                ControlUpdates =
                [
                    new N64SoundToolsEffectControlUpdate(0, 0, 0, 0, 0, 0, 16384, 8192, 16384, 8192, "fixed"),
                    new N64SoundToolsEffectControlUpdate(1, 0, 4096, 0, 0, 0, 16384, 8192, 0, 0, "boundary")
                ]
            }
        };
    }

    private static (long Frames, int MaximumWords, bool SameBuffer) ConsumeBlocks(short[] mono,
        N64SoundToolsEffectPlayback playback, N64SoundToolsEffectRenderPlan plan, CancellationToken token)
    {
        long frames = 0;
        var maximum = 0;
        short[]? first = null;
        var same = true;
        foreach (var block in N64SoundToolsEffectPcmRenderer.RenderPreparedBlocks(mono, playback, plan, token))
        {
            if (!MemoryMarshal.TryGetArray(block, out var segment)) { same = false; }
            first ??= segment.Array;
            same &= ReferenceEquals(first, segment.Array);
            frames += block.Length / 2;
            maximum = Math.Max(maximum, block.Length);
        }
        return (frames, maximum, same);
    }

    private static byte[] ExpectedWave(N64RomAudioRenderResult rendered)
    {
        using var output = new MemoryStream();
        Pcm16WaveLoop? loop = rendered.WavLoop is { } value
            ? new Pcm16WaveLoop(value.StartSampleFrame, value.EndSampleFrameInclusive, value.PlayCount) : null;
        WaveExporter.WritePcm16(output, rendered.Rendered.SampleRateHz, rendered.Rendered.ChannelCount,
            rendered.Rendered.InterleavedPcm16, loop);
        return output.ToArray();
    }

    private static N64RomAudioSession CreateSession(string source, N64RomAudioCatalog catalog) =>
        new(new FileSystemAssetSource(source), (_, token) =>
        {
            token.ThrowIfCancellationRequested();
            return catalog;
        });

    private static string WriteSource(string directory)
    {
        var source = Path.Combine(directory, "source.z64");
        File.WriteAllText(source, "protected ROM input");
        return source;
    }

    private static void AssertNoTemporaryFiles(string directory) =>
        Assert.Empty(Directory.GetFiles(directory, ".*.tmp", SearchOption.AllDirectories));

    private sealed class ObservedSources(string source, Action read) : IReadOnlyList<string?>
    {
        public int Count => 1;
        public string this[int index]
        {
            get
            {
                Assert.Equal(0, index);
                read();
                return source;
            }
        }
        public IEnumerator<string?> GetEnumerator() { yield return this[0]; }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
