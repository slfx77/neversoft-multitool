using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Texture;
using Slfx77.Multitool.Core.Media;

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
}
