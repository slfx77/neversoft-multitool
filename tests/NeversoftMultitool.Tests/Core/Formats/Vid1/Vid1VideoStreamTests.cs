using System.Buffers.Binary;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Vid1;
using NeversoftMultitool.Tests.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Vid1;

/// <summary>Compares indexed VID1 frames with eager parsing while pinning bounded admission and presentation ordering.</summary>
public sealed class Vid1VideoStreamTests(TestPaths paths)
{
    private static readonly int[] MixedPresentationOrder = [0, 2, 1, 4, 3, 5];

    /// <summary>The one small optional atvi fixture preserves every packet plus selected real rendered frames and backward seeks.</summary>
    [Fact]
    public async Task AvailableAtviMatchesEagerPacketsRenderedFramesAndSeeks()
    {
        var token = TestContext.Current.CancellationToken;
        var originalPath = paths.FindSampleFile("Tony Hawk's American Wasteland (2005-8-22, GC - Final)", "atvi.vid");
        Assert.SkipWhen(originalPath is null, "Optional THAW GC 2005-8-22 Final atvi.vid fixture is unavailable.");
        Assert.InRange(new FileInfo(originalPath).Length, 1L, 4L * 1024 * 1024);
        using var fixture = new Vid1RetailTestFolder();
        var path = fixture.CopyFrom(originalPath);
        var data = await File.ReadAllBytesAsync(path, token);
        var originalHash = SHA256.HashData(data);
        var eager = Vid1DecodedMediaTestFixture.Parse(data, Path.GetFileName(path));
        Assert.SkipWhen(eager.FrameCount <= 8, "Optional atvi.vid fixture has fewer than nine presentation frames.");
        try
        {
            await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                64 * 1024, FileOptions.Asynchronous | FileOptions.RandomAccess);
            var lazy = Vid1VideoStream.Open(input, Path.GetFileName(path), token);
            Assert.Equal(new Vid1VideoHeader(eager.Width, eager.Height, eager.FrameCount,
                eager.FrameRateNumerator, eager.FrameRateDenominator), lazy.Header);
            Assert.Equal(eager.Variant, lazy.Variant);
            Assert.True(lazy.HasAudio);
            for (var index = eager.FrameCount - 1; index >= 0; index--)
            {
                token.ThrowIfCancellationRequested();
                AssertFrame(eager.Frames[index], lazy.ReadFrame(index, token));
                var seekInfo = lazy.GetSeekFrameInfo(index);
                Assert.Equal(eager.Frames[index].PreambleClass, seekInfo.PreambleClass);
                Assert.Equal(eager.Frames[index].IsPartial, seekInfo.IsPartial);
                Assert.Equal(eager.Frames[index].CodedPayload.Length > 0, seekInfo.HasCodedPayload);
            }
            var options = Vid1DecoderOptions.Capture();
            var reference = new Vid1BgraPresentationFrameProvider(eager, enableSeekAnchors: true, options: options);
            var indexed = new Vid1BgraPresentationFrameProvider(lazy.Header, lazy.ReadFrame, lazy.GetSeekFrameInfo,
                enableSeekAnchors: true, options: options);
            for (var ordinal = 0; ordinal < 3; ordinal++)
            {
                AssertPixels(Assert.IsType<Vid1DecodedBgraFrame>(reference.DecodeNextFrame(token)),
                    indexed.DecodeNextFrame(token));
            }
            foreach (var ordinal in new[] { 8, 1 })
            {
                Assert.Equal(ordinal, reference.SeekToEmissionOrdinal(ordinal, cancellationToken: token));
                Assert.Equal(ordinal, indexed.SeekToEmissionOrdinal(ordinal, cancellationToken: token));
                AssertPixels(Assert.IsType<Vid1DecodedBgraFrame>(reference.DecodeNextFrame(token)),
                    indexed.DecodeNextFrame(token));
            }
        }
        finally
        {
            await using var original = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None,
                64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            Assert.Equal(originalHash, await SHA256.HashDataAsync(original, token));
        }
    }

    /// <summary>Indexing retains video metadata and audio-header presence while random frame reads preserve every parsed field.</summary>
    /// <param name="audio">Whether an AUDH marker accompanies the video header.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RandomReadsMatchEagerMetadataAndIndependentFramePayloads(bool audio)
    {
        var token = TestContext.Current.CancellationToken;
        var data = Vid1VideoStreamFixture.Container(
        [
            Vid1VideoTestBuilder.CreateFrameChunk(new Vid1SyntheticVideoFrameSpec(0x2107, CodedPayload: new byte[100000])),
            Vid1VideoTestBuilder.CreateFrameChunk(new Vid1SyntheticVideoFrameSpec(0x8046, PreambleClass: 2)),
            Vid1VideoTestBuilder.CreateFrameChunk(new Vid1SyntheticVideoFrameSpec(0x4014, PreambleClass: 1))
        ], audio);
        var eager = Vid1DecodedMediaTestFixture.Parse(data);
        using var input = new Vid1PosterTestStream(data) { MaximumRead = 113 };

        var lazy = Vid1VideoStream.Open(input, "atvi.vid", token);

        Assert.Equal(new Vid1VideoHeader(eager.Width, eager.Height, eager.FrameCount,
            eager.FrameRateNumerator, eager.FrameRateDenominator), lazy.Header);
        Assert.Equal(eager.Variant, lazy.Variant);
        Assert.Equal(audio, lazy.HasAudio);
        Assert.InRange(input.BytesRead, 1L, 4096L);
        foreach (var index in new[] { 2, 0, 1, 0, 2 })
        {
            AssertFrame(eager.Frames[index], lazy.ReadFrame(index, token));
            var seek = lazy.GetSeekFrameInfo(index);
            Assert.Equal(eager.Frames[index].PreambleClass, seek.PreambleClass);
            Assert.Equal(eager.Frames[index].IsPartial, seek.IsPartial);
            Assert.Equal(eager.Frames[index].CodedPayload.Length > 0, seek.HasCodedPayload);
        }
        var first = lazy.ReadFrame(0, token);
        first.Bitstream[0] ^= 0xFF;
        var readsBeforeRepeat = input.BytesRead;
        AssertFrame(eager.Frames[0], lazy.ReadFrame(0, token));
        Assert.True(input.BytesRead > readsBeforeRepeat);
        Assert.False(input.WasDisposed);
    }

    /// <summary>Each index restores the state before its frame, including sprite configuration changed by a partial header.</summary>
    [Fact]
    public void RandomSpriteFramesInheritTheirOwnPrecedingStateIncludingPartialUpdates()
    {
        var token = TestContext.Current.CancellationToken;
        var data = Vid1VideoStreamFixture.Container(
        [
            Vid1VideoStreamFixture.Frame(0, points: 2, accuracy: 1),
            Vid1VideoStreamFixture.Frame(3, inheritedPoints: 2),
            Vid1VideoStreamFixture.Frame(0, points: 1, accuracy: 3, partial: true),
            Vid1VideoStreamFixture.Frame(3, inheritedPoints: 1),
            Vid1VideoStreamFixture.Frame(0, points: 0, accuracy: 2),
            Vid1VideoStreamFixture.Frame(3)
        ]);
        var eager = Vid1DecodedMediaTestFixture.Parse(data);
        Assert.True(eager.Frames[2].IsPartial);
        Assert.Equal(2, eager.Frames[1].SpritePointCount);
        Assert.Equal(new[] { 3, -4, 5, -6 }, eager.Frames[1].SpriteTrajectoryDeltas);
        Assert.Equal(1, eager.Frames[3].SpritePointCount);
        Assert.Equal(3, eager.Frames[3].SpriteWarpAccuracy);
        Assert.Equal(new[] { 3, -4 }, eager.Frames[3].SpriteTrajectoryDeltas);
        Assert.Equal(0, eager.Frames[5].SpritePointCount);
        using var input = new Vid1PosterTestStream(data) { MaximumRead = 3 };
        var lazy = Vid1VideoStream.Open(input, "atvi.vid", token);

        foreach (var index in new[] { 3, 1, 5, 2, 0, 4, 3, 1 })
        {
            AssertFrame(eager.Frames[index], lazy.ReadFrame(index, token));
            Assert.Equal(eager.Frames[index].IsPartial, lazy.GetSeekFrameInfo(index).IsPartial);
        }
        Assert.False(input.WasDisposed);
    }

    /// <summary>The bounded prefix covers both full matrices and maximum sprite deltas without confusing untouched payload with truncation.</summary>
    [Fact]
    public void BothFullMatricesAndThreeSpritePointsFitTheHeaderPrefix()
    {
        var token = TestContext.Current.CancellationToken;
        var data = Vid1VideoStreamFixture.Container(
            [Vid1VideoStreamFixture.Frame(3, points: 3, accuracy: 3, matrices: true)]);
        var eager = Vid1DecodedMediaTestFixture.Parse(data);
        var frame = Assert.Single(eager.Frames);
        Assert.False(frame.IsPartial);
        Assert.True(frame.UsesCustomQuantMatrices);
        Assert.Equal(64, frame.CustomIntraMatrix!.Length);
        Assert.Equal(64, frame.CustomInterMatrix!.Length);
        Assert.Equal(Enumerable.Range(1, 64).Select(static value => (byte)value), frame.CustomIntraMatrix.Order());
        Assert.Equal(Enumerable.Range(65, 64).Select(static value => (byte)value), frame.CustomInterMatrix.Order());
        Assert.Equal(new[] { 3, -4, 5, -6, 7, -8 }, frame.SpriteTrajectoryDeltas);
        Assert.InRange(frame.FlagBitOffset, 1025, (512 - 12) * 8);
        using var input = new Vid1PosterTestStream(data);
        var lazy = Vid1VideoStream.Open(input, "atvi.vid", token);
        Assert.InRange(input.BytesRead, 1L, 1024L);
        Assert.False(lazy.GetSeekFrameInfo(0).IsPartial);
        Assert.True(lazy.GetSeekFrameInfo(0).HasCodedPayload);

        AssertFrame(frame, lazy.ReadFrame(0, token));
    }

    /// <summary>Playback indexing admits large coded dimensions and packets without the poster's smaller policy or payload allocation.</summary>
    [Fact]
    public void IndexAdmissionSkipsHugeSparsePayloadBeyondPosterPolicy()
    {
        var token = TestContext.Current.CancellationToken;
        var prefix = Vid1VideoTestBuilder.CreateVideoVid1(width: 32768, height: 32768);
        const int frameOffset = 84;
        const int viddOffset = frameOffset + 32;
        const int viddSize = 20 * 1024 * 1024 + 17;
        BinaryPrimitives.WriteUInt32BigEndian(prefix.AsSpan(viddOffset + 4), viddSize);
        BinaryPrimitives.WriteUInt32BigEndian(prefix.AsSpan(frameOffset + 4), viddSize + 32);
        using var input = new Vid1PosterTestStream(prefix, viddOffset + (long)viddSize)
        {
            ReadLimit = viddOffset + 512
        };

        var lazy = Vid1VideoStream.Open(input, "atvi.vid", token);

        Assert.Equal(32768, lazy.Header.Width);
        Assert.Equal(32768, lazy.Header.Height);
        Assert.Equal(1, lazy.Header.FrameCount);
        Assert.False(lazy.GetSeekFrameInfo(0).IsPartial);
        Assert.True(lazy.GetSeekFrameInfo(0).HasCodedPayload);
        Assert.InRange(input.BytesRead, 1L, 2048L);
        Assert.InRange(input.MaximumReadEnd, 1L, viddOffset + 512L);
        Assert.False(input.WasDisposed);
    }

    /// <summary>The indexed provider preserves B-frame presentation pixels and emission-ordinal seeking after both forward and backward jumps.</summary>
    [Fact]
    public void IndexedPresentationMatchesEagerBFrameSequenceAndSeeks()
    {
        var token = TestContext.Current.CancellationToken;
        var data = Vid1DecodedMediaTestFixture.MixedVideo();
        var eager = Vid1DecodedMediaTestFixture.Parse(data);
        var options = Vid1PosterOptionsFixture.Options();
        var expected = Vid1DecodedMediaTestFixture.LegacyFrames(eager, options);
        Assert.Equal(MixedPresentationOrder, expected.Select(static frame => frame.FrameIndex));
        using var input = new Vid1PosterTestStream(data) { MaximumRead = 5 };
        var lazy = Vid1VideoStream.Open(input, "atvi.vid", token);
        var provider = new Vid1BgraPresentationFrameProvider(lazy.Header, lazy.ReadFrame, lazy.GetSeekFrameInfo,
            enableSeekAnchors: true, options: options);
        foreach (var frame in expected)
        {
            AssertPixels(frame, provider.DecodeNextFrame(token));
        }
        Assert.Null(provider.DecodeNextFrame(token));
        foreach (var ordinal in new[] { 3, 0, 4, 1 })
        {
            Assert.Equal(ordinal, provider.SeekToEmissionOrdinal(ordinal, cancellationToken: token));
            for (var index = ordinal; index < expected.Count; index++)
            {
                AssertPixels(expected[index], provider.DecodeNextFrame(token));
            }
            Assert.Null(provider.DecodeNextFrame(token));
        }
        Assert.False(input.WasDisposed);
    }

    /// <summary>Compares every header field and persistent state, with value comparisons for each owned array.</summary>
    /// <param name="expected">The existing eager parser's frame.</param>
    /// <param name="actual">The independently fetched indexed frame.</param>
    private static void AssertFrame(Vid1VideoFrame expected, Vid1VideoFrame actual)
    {
        Assert.Equal(expected with
        {
            CodedPayload = actual.CodedPayload,
            Bitstream = actual.Bitstream,
            CustomIntraMatrix = actual.CustomIntraMatrix,
            CustomInterMatrix = actual.CustomInterMatrix,
            SpriteTrajectoryDeltas = actual.SpriteTrajectoryDeltas
        }, actual);
        Assert.Equal(expected.CodedPayload, actual.CodedPayload);
        Assert.Equal(expected.Bitstream, actual.Bitstream);
        Assert.Equal(expected.CustomIntraMatrix, actual.CustomIntraMatrix);
        Assert.Equal(expected.CustomInterMatrix, actual.CustomInterMatrix);
        Assert.Equal(expected.SpriteTrajectoryDeltas, actual.SpriteTrajectoryDeltas);
    }

    /// <summary>Checks original decode identity and every rendered byte in the same presentation position.</summary>
    /// <param name="expected">The eager provider's independent rendered frame.</param>
    /// <param name="actual">The indexed provider's next result.</param>
    private static void AssertPixels(Vid1DecodedBgraFrame expected, Vid1DecodedBgraFrame? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected.FrameIndex, actual.FrameIndex);
        Assert.Equal(expected.Width, actual.Width);
        Assert.Equal(expected.Height, actual.Height);
        Assert.Equal(expected.Bgra8, actual.Bgra8);
    }
}
