using System.Security.Cryptography;
using System.Text;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Tests.Core.Formats.Audio;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.Core.Formats.Texture;

/// <summary>Checks actual persisted pixels, exact captured bytes, companion fallback and admission bounds.</summary>
public sealed class TextureBrowserThumbnailProducerTests
{
    [Fact]
    public void SameSizeAndTimestampChangesInvalidateStoredPixels()
    {
        const string identity = "folder/source/SAMPLE.PSX";
        using var fixture = new TextureBrowserThumbnailFixture();
        File.WriteAllBytes(fixture.InputPath, [17]);
        var timestamp = File.GetLastWriteTimeUtc(fixture.InputPath);
        var source = new FileSystemAssetSource(fixture.InputPath);
        var producer = new TextureBrowserThumbnailProducer(fixture.Cache);
        var decodes = 0;
        DecodedImage Decode(AssetSource input, int index, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            decodes++;
            Assert.Equal(0, index);
            Assert.Equal("SAMPLE.PSX", input.EntryName);
            Assert.Null(input.FileSystemPath);
            return TextureBrowserThumbnailFixture.Pixel(input.ReadBytes()[0]);
        }

        var first = producer.Produce(source, identity, 0, 1, true, Decode, TestContext.Current.CancellationToken);
        var hit = producer.Produce(source, identity, 0, 1, true, Decode, TestContext.Current.CancellationToken);
        File.WriteAllBytes(fixture.InputPath, [29]);
        File.SetLastWriteTimeUtc(fixture.InputPath, timestamp);
        var changed = producer.Produce(source, identity, 0, 1, true, Decode, TestContext.Current.CancellationToken);

        Assert.Equal(17, Assert.IsType<DecodedImage>(first).Pixels.Span[0]);
        Assert.Equal(17, Assert.IsType<DecodedImage>(hit).Pixels.Span[0]);
        Assert.Equal(29, Assert.IsType<DecodedImage>(changed).Pixels.Span[0]);
        Assert.Equal(2, decodes);
        Assert.Equal(2, fixture.StoredThumbnails());
    }

    [Fact]
    public void OriginalOccurrenceTextureIndexAndPixelSizeEachSeparatePersistence()
    {
        const string firstOccurrence = "archive/original-0/SAMPLE.PSX";
        using var fixture = new TextureBrowserThumbnailFixture();
        var source = new TextureBrowserThumbnailFixture.Source();
        var producer = new TextureBrowserThumbnailProducer(fixture.Cache);
        var decodes = 0;
        DecodedImage Decode(AssetSource input, int index, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            decodes++;
            return TextureBrowserThumbnailFixture.Pixel((byte)(input.ReadBytes()[0] + index));
        }

        var token = TestContext.Current.CancellationToken;
        var first = producer.Produce(source, firstOccurrence, 0, 1, true, Decode, token);
        producer.Produce(source, "archive/original-1/SAMPLE.PSX", 0, 1, true, Decode, token);
        var nextTexture = producer.Produce(source, firstOccurrence, 1, 1, true, Decode, token);
        var larger = producer.Produce(source, firstOccurrence, 0, 2, true, Decode, token);
        producer.Produce(source, firstOccurrence, 0, 1, true, Decode, token);

        Assert.Equal(11, Assert.IsType<DecodedImage>(first).Pixels.Span[0]);
        Assert.Equal(12, Assert.IsType<DecodedImage>(nextTexture).Pixels.Span[0]);
        Assert.Equal(2, Assert.IsType<DecodedImage>(larger).Width);
        Assert.Equal(4, decodes);
        Assert.Equal(4, fixture.StoredThumbnails());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CapturedDecodingUsesOnePrimaryReadAndNoSecondPayloadCopy(bool forwardOnly)
    {
        var source = new TextureBrowserThumbnailFixture.Source { RejectReadBytes = true, ForwardOnly = forwardOnly };
        var producer = new TextureBrowserThumbnailProducer(null);
        var image = producer.Produce(source, "original-7", 0, 1, true, (input, _, token) =>
        {
            token.ThrowIfCancellationRequested();
            Assert.NotSame(source, input);
            var captured = input.ReadBytes();
            Assert.Same(captured, input.ReadBytes());
            source.Primary[0] = 77;
            Assert.Equal(11, captured[0]);
            return TextureBrowserThumbnailFixture.Pixel(captured[0]);
        }, TestContext.Current.CancellationToken);

        Assert.Equal(11, Assert.IsType<DecodedImage>(image).Pixels.Span[0]);
        Assert.Equal(1, source.OpenCount);
        Assert.Equal(1, source.DisposedStreams);
    }

    [Fact]
    public void CompanionDependentDecodeReceivesOriginalSourceAndNeverPersists()
    {
        using var fixture = new TextureBrowserThumbnailFixture();
        var source = new TextureBrowserThumbnailFixture.Source();
        var producer = new TextureBrowserThumbnailProducer(fixture.Cache);
        DecodedImage Decode(AssetSource input, int _, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Assert.Same(source, input);
            return TextureBrowserThumbnailFixture.Pixel(Assert.IsType<byte[]>(input.TryReadCompanion("palette.bin"))[0]);
        }

        var first = producer.Produce(source, "original-3", 0, 1, false, Decode, TestContext.Current.CancellationToken);
        source.Companion = [31];
        var changed = producer.Produce(source, "original-3", 0, 1, false, Decode, TestContext.Current.CancellationToken);

        Assert.Equal(23, Assert.IsType<DecodedImage>(first).Pixels.Span[0]);
        Assert.Equal(31, Assert.IsType<DecodedImage>(changed).Pixels.Span[0]);
        Assert.False(Directory.Exists(fixture.CachePath));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OversizedDeclaredInputStopsBeforeReadingOrDecoding(bool persistentEligible)
    {
        var source = new TextureBrowserThumbnailFixture.Source
        {
            DeclaredLength = TextureBrowserThumbnailProducer.MaximumSourceBytes + 1L
        };
        var producer = new TextureBrowserThumbnailProducer(null);

        Assert.Throws<NotSupportedException>(() => producer.Produce(source, "oversized", 0, 1,
            persistentEligible, static (_, _, _) => throw new InvalidOperationException("Decode must not run."),
            TestContext.Current.CancellationToken));

        Assert.Equal(0, source.ReadCount);
        Assert.Equal(1, source.DisposedStreams);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancellationDuringCaptureOrDecodeDisposesInputAndDoesNotPersist(bool duringDecode)
    {
        using var fixture = new TextureBrowserThumbnailFixture();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var source = new TextureBrowserThumbnailFixture.Source { OnRead = duringDecode ? null : cancellation.Cancel };
        var producer = new TextureBrowserThumbnailProducer(fixture.Cache);
        var decodes = 0;

        Assert.Throws<OperationCanceledException>(() => producer.Produce(source, "canceled", 0, 1, true,
            (_, _, _) =>
            {
                decodes++;
                cancellation.Cancel();
                return TextureBrowserThumbnailFixture.Pixel(1);
            }, cancellation.Token));

        Assert.Equal(duringDecode ? 1 : 0, decodes);
        Assert.Equal(1, source.DisposedStreams);
        Assert.Equal(0, fixture.StoredThumbnails());
    }

    [Fact]
    public void DecodedDimensionsAreCheckedBeforeFittingOrPersistence()
    {
        using var fixture = new TextureBrowserThumbnailFixture();
        var source = new TextureBrowserThumbnailFixture.Source();
        var producer = new TextureBrowserThumbnailProducer(fixture.Cache);
        var width = TextureBrowserThumbnailProducer.MaximumDecodedEdge + 1;

        Assert.Throws<NotSupportedException>(() => producer.Produce(source, "large-pixels", 0, 1, true,
            (_, _, _) => new DecodedImage(width, 1, new byte[width * 4]), TestContext.Current.CancellationToken));

        Assert.Equal(0, fixture.StoredThumbnails());
    }

    [Fact]
    public void AccidentalCompanionReadCannotPublishAnIncompletePersistentIdentity()
    {
        using var fixture = new TextureBrowserThumbnailFixture();
        var source = new TextureBrowserThumbnailFixture.Source();
        var producer = new TextureBrowserThumbnailProducer(fixture.Cache);

        Assert.Throws<NotSupportedException>(() => producer.Produce(source, "misclassified", 0, 1, true,
            (input, _, _) => TextureBrowserThumbnailFixture.Pixel(input.TryReadCompanion("palette.bin")![0]),
            TestContext.Current.CancellationToken));

        Assert.Equal(0, fixture.StoredThumbnails());
    }

    /// <summary>Already persisted v1 identities remain readable independently of the producer's new hash path.</summary>
    [Fact]
    public async Task IndependentlyWrittenVersionOneKeyHitsWithoutDecoding()
    {
        using var fixture = new TextureBrowserThumbnailFixture();
        var source = new TextureBrowserThumbnailFixture.Source();
        const string occurrence = "archive/original-17/SAMPLE.PSX";
        var token = TestContext.Current.CancellationToken;
        var key = BuildVersionOneKey(occurrence, source.EntryName, 3, 2, source.Primary);
        var cache = Assert.IsType<ThumbnailDiskCache>(fixture.Cache.TryOpen(token));
        Assert.True(cache.TryStore(key, TextureBrowserThumbnailFixture.Pixel(91), token));
        await using var producer = new TextureBrowserThumbnailProducer(fixture.Cache);

        var image = producer.Produce(source, occurrence, 3, 2, true,
            static (_, _, _) => throw new InvalidOperationException("A compatible cache hit must not decode."), token);

        Assert.Equal(91, Assert.IsType<DecodedImage>(image).Pixels.Span[0]);
        Assert.Equal(1, source.OpenCount);
        Assert.Equal(1, source.DisposedStreams);
        Assert.Equal(1, fixture.StoredThumbnails());
    }

    /// <summary>Actual PNG decoding uses captured streaming cursors and a stable old-format persistence identity.</summary>
    /// <param name="seekable">Whether the original fragmented cursor supports the hash-first path.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RealPngStreamsThroughCapturedSourceAndRetainsPersistentIdentity(bool seekable)
    {
        using var fixture = new TextureBrowserThumbnailFixture();
        var token = TestContext.Current.CancellationToken;
        var bytes = PngExporter.Encode(TextureBrowserThumbnailFixture.Pixel(37), token);
        var original = bytes.ToArray();
        var cursors = new List<BinkProbeTestStream>();
        using var source = new WavePassThroughTestSource("original.png", () =>
        {
            var cursor = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 3, seekable: seekable);
            cursors.Add(cursor);
            return cursor;
        });
        await using var producer = new TextureBrowserThumbnailProducer(fixture.Cache);
        const string occurrence = "archive/original-18/images/original.png";
        var decodes = 0;
        DecodedImage Decode(AssetSource input, int index, CancellationToken cancellation)
        {
            decodes++;
            Assert.NotSame(source, input);
            Assert.Equal(source.EntryName, input.EntryName);
            Assert.Null(input.FileSystemPath);
            return DecodeRealPng(input, index, cancellation);
        }

        var first = producer.Produce(source, occurrence, 0, 1, true, Decode, token);
        var hit = producer.Produce(source, occurrence, 0, 1, true, Decode, token);

        Assert.Equal(37, Assert.IsType<DecodedImage>(first).Pixels.Span[0]);
        Assert.Equal(37, Assert.IsType<DecodedImage>(hit).Pixels.Span[0]);
        Assert.Equal(1, decodes);
        Assert.Equal(2, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Equal(2, cursors.Count);
        Assert.All(cursors, cursor => Assert.True(cursor.Closed));
        Assert.All(cursors, cursor => Assert.Equal(1, cursor.DisposeCount));
        Assert.Equal(seekable ? bytes.LongLength * 2 : bytes.LongLength, cursors[0].BytesRead);
        Assert.Equal(bytes.LongLength, cursors[1].BytesRead);
        Assert.Equal(original, bytes);
        var cache = Assert.IsType<ThumbnailDiskCache>(fixture.Cache.TryOpen(token));
        Assert.NotNull(cache.TryRead(BuildVersionOneKey(occurrence, source.EntryName, 0, 1, original), token));
        Assert.Equal(1, fixture.StoredThumbnails());
    }

    /// <summary>A source changed after initial hashing is cached under captured bytes, never the obsolete first digest.</summary>
    [Fact]
    public async Task SeekableRewindMutationRecapturesAndRekeysTheDecodedBytes()
    {
        using var fixture = new TextureBrowserThumbnailFixture();
        byte[] bytes = [17];
        var original = bytes.ToArray();
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length);
        var changed = false;
        cursor.BeforePositionSet = position =>
        {
            if (!changed && position == 0 && cursor.BytesRead >= bytes.Length)
            {
                bytes[0] = 29;
                changed = true;
            }
        };
        using var source = new WavePassThroughTestSource("SAMPLE.PSX", () => cursor);
        await using var producer = new TextureBrowserThumbnailProducer(fixture.Cache);
        const string occurrence = "archive/original-19/SAMPLE.PSX";
        var token = TestContext.Current.CancellationToken;
        var decodes = 0;
        var image = producer.Produce(source, occurrence, 0, 1, true, (input, _, cancellation) =>
        {
            cancellation.ThrowIfCancellationRequested();
            decodes++;
            return TextureBrowserThumbnailFixture.Pixel(input.ReadBytes()[0]);
        }, token);

        Assert.True(changed);
        Assert.Equal(29, Assert.IsType<DecodedImage>(image).Pixels.Span[0]);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.Equal(1, decodes);
        Assert.True(cursor.Closed);
        var cache = Assert.IsType<ThumbnailDiskCache>(fixture.Cache.TryOpen(token));
        Assert.Null(cache.TryRead(BuildVersionOneKey(occurrence, source.EntryName, 0, 1, original), token));
        var stored = cache.TryRead(BuildVersionOneKey(occurrence, source.EntryName, 0, 1, bytes), token);
        Assert.Equal(29, Assert.IsType<DecodedImage>(stored).Pixels.Span[0]);
        Assert.Equal(1, fixture.StoredThumbnails());
    }

    /// <summary>Capture-time or actual PNG decode cancellation closes the original cursor without publishing artwork.</summary>
    /// <param name="duringDecode">Cancels after actual standard-image decoding instead of during fragmented capture.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StreamingPngCancellationDoesNotPublishCachedPixels(bool duringDecode)
    {
        using var fixture = new TextureBrowserThumbnailFixture();
        var bytes = PngExporter.Encode(TextureBrowserThumbnailFixture.Pixel(47), TestContext.Current.CancellationToken);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 3);
        cursor.AfterRead = _ =>
        {
            if (!duringDecode)
            {
                cancellation.Cancel();
            }
        };
        using var source = new WavePassThroughTestSource("cancel.png", () => cursor);
        await using var producer = new TextureBrowserThumbnailProducer(fixture.Cache);
        var decodes = 0;

        Assert.Throws<OperationCanceledException>(() => producer.Produce(source, "original-20", 0, 1, true,
            (input, index, token) =>
            {
                decodes++;
                var image = DecodeRealPng(input, index, token);
                cancellation.Cancel();
                return image;
            }, cancellation.Token));

        Assert.Equal(duringDecode ? 1 : 0, decodes);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.Equal(0, fixture.StoredThumbnails());
        await producer.DisposeAsync();
    }

    /// <summary>Successful decoding cannot publish pixels before the original cursor's once-failed close completes.</summary>
    [Fact]
    public async Task OriginalCursorCloseFailureDefersPersistenceUntilExplicitRetirement()
    {
        using var fixture = new TextureBrowserThumbnailFixture();
        var failure = new IOException("Original texture cursor close failed.");
        using var cursor = new AudioRetirementTestStream(
            PngExporter.Encode(TextureBrowserThumbnailFixture.Pixel(57), TestContext.Current.CancellationToken))
        {
            CloseFailure = failure,
            CloseFailuresRemaining = 1,
            BeforeClose = () => Assert.Equal(0, fixture.StoredThumbnails())
        };
        using var source = new WavePassThroughTestSource("close.png", () => cursor);
        await using var producer = new TextureBrowserThumbnailProducer(fixture.Cache);
        var token = TestContext.Current.CancellationToken;
        var actual = Assert.Throws<IOException>(() => producer.Produce(source, "original-21", 0, 1, true,
            DecodeRealPng, token));

        Assert.Same(failure, actual);
        Assert.Equal(1, cursor.DisposeAttempts);
        Assert.False(cursor.Closed);
        Assert.Equal(0, fixture.StoredThumbnails());
        Assert.Throws<IOException>(() => producer.Produce(source, "original-21", 0, 1, true,
            DecodeRealPng, token));
        Assert.Equal(1, source.Opens);
        await producer.DisposeAsync();
        await producer.DisposeAsync();
        Assert.True(cursor.Closed);
        Assert.Equal(2, cursor.DisposeAttempts);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Equal(0, fixture.StoredThumbnails());
    }

    /// <summary>Marked prerequisites survive the action and retire before the original cursor on separate explicit retries.</summary>
    [Fact]
    public async Task MarkedDependencyAndOriginalCursorRemainOrderedAcrossExplicitRetries()
    {
        using var fixture = new TextureBrowserThumbnailFixture();
        var order = new List<string>();
        var prerequisite = new AssetInputRetirementFixture("dependency", order, failures: 1);
        var failure = new IOException("Original texture read failed.");
        var close = new IOException("Original retained cursor close failed.");
        failure.Data[StreamingMediaProcess.RetirementDataKey] = prerequisite;
        using var cursor = new AudioRetirementTestStream([1])
        {
            ReadFailure = failure,
            CloseFailure = close,
            CloseFailuresRemaining = 1,
            BeforeClose = () => order.Add("cursor")
        };
        using var source = new WavePassThroughTestSource("marked.png", () => cursor);
        await using var producer = new TextureBrowserThumbnailProducer(fixture.Cache);
        var actual = Assert.Throws<IOException>(() => producer.Produce(source, "original-22", 0, 1, true,
            DecodeRealPng, TestContext.Current.CancellationToken));

        Assert.Same(failure, actual);
        Assert.Empty(order);
        Assert.Equal(0, prerequisite.Attempts);
        Assert.Equal(0, cursor.DisposeAttempts);
        Assert.False(cursor.Closed);
        Assert.Equal(0, fixture.StoredThumbnails());
        var first = await Assert.ThrowsAnyAsync<Exception>(async () => await producer.DisposeAsync());
        AssertFailureContains(first, prerequisite.Failure);
        Assert.Equal("dependency", Assert.Single(order));
        Assert.Equal(0, cursor.DisposeAttempts);
        Assert.False(cursor.Closed);
        var second = await Assert.ThrowsAnyAsync<Exception>(async () => await producer.DisposeAsync());
        AssertFailureContains(second, close);
        Assert.Equal(["dependency", "dependency", "cursor"], order);
        Assert.Equal(1, prerequisite.SuccessfulDisposals);
        Assert.False(cursor.Closed);
        await producer.DisposeAsync();
        Assert.Equal(["dependency", "dependency", "cursor", "cursor"], order);
        Assert.True(cursor.Closed);
        Assert.Equal(2, prerequisite.Attempts);
        Assert.Equal(2, cursor.DisposeAttempts);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Equal(0, fixture.StoredThumbnails());
    }

    /// <summary>Builds the old persisted identity independently, including Int32 length followed by raw SHA-256 bytes.</summary>
    private static ThumbnailCacheKey BuildVersionOneKey(string occurrence, string entryName, int textureIndex,
        int cellPixels, byte[] bytes)
    {
        using var identity = new MemoryStream();
        using (var writer = new BinaryWriter(identity, new UTF8Encoding(false, true), leaveOpen: true))
        {
            writer.Write("nmt-texture-browser-rgba8-shared-pixel-fit-v1");
            writer.Write(occurrence);
            writer.Write(entryName);
            writer.Write(textureIndex);
            writer.Write(cellPixels);
            writer.Write(bytes.Length);
            writer.Write(SHA256.HashData(bytes));
        }
        return new ThumbnailCacheKey(identity.ToArray());
    }

    /// <summary>Invokes the real standard-image stream decoder without a whole-payload ReadBytes fallback.</summary>
    private static DecodedImage DecodeRealPng(AssetSource input, int index, CancellationToken token)
    {
        Assert.Equal(0, index);
        var result = TextureSourceDecoding.ParseStandardImage(input, token);
        Assert.True(result.Success, result.ErrorMessage);
        var texture = Assert.Single(result.Textures);
        return new DecodedImage(texture.Width, texture.Height, texture.Pixels);
    }

    /// <summary>Requires an original failure object without depending on optional aggregate wrapping.</summary>
    private static void AssertFailureContains(Exception actual, Exception expected)
    {
        if (ReferenceEquals(actual, expected))
        {
            return;
        }
        Assert.Contains(expected, Assert.IsAssignableFrom<AggregateException>(actual).Flatten().InnerExceptions);
    }

}
