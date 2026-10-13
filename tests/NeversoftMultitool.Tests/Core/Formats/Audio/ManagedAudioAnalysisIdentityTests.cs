using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.Video;
using NeversoftMultitool.Tests.Core.Formats.Video;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks managed waveform identity without consuming playback and verifies Shared's final cache composition.</summary>
public sealed class ManagedAudioAnalysisIdentityTests
{
    /// <summary>Identical recipes and dependencies are stable, while either changed input invalidates the captured identity.</summary>
    [Fact]
    public void RecipeAndExternalFingerprintAreIndependentImmutableInputs()
    {
        byte[] external = [1, 2, 3];
        var identity = ManagedAudioAnalysisIdentity.Create("fixture-recipe-v1", external);
        Assert.Equal(identity, ManagedAudioAnalysisIdentity.Create("fixture-recipe-v1", [1, 2, 3]));
        Assert.NotEqual(identity, ManagedAudioAnalysisIdentity.Create("fixture-recipe-v2", external));
        external[1] = 7;
        Assert.NotEqual(identity, ManagedAudioAnalysisIdentity.Create("fixture-recipe-v1", external));
        Assert.Equal(identity, ManagedAudioAnalysisIdentity.Create("fixture-recipe-v1", [1, 2, 3]));
    }

    /// <summary>Identity does not read or reposition encoded input, consume PCM, change selection or ignore canceled/disposed calls.</summary>
    /// <param name="kind">The fixed-channel XA, raw XA or interleaved STR decoder.</param>
    [Theory]
    [InlineData("xa")]
    [InlineData("raw")]
    [InlineData("str")]
    public async Task IdentityLeavesPlaybackCursorAndOriginalReadsUntouched(string kind)
    {
        var token = TestContext.Current.CancellationToken;
        using var input = new StrObservedStream(Bytes(kind)) { MaximumRead = 7 };
        await using var decoder = Open(kind, input, token);
        var identityProvider = Assert.IsAssignableFrom<IAudioAnalysisIdentityProvider>(decoder);
        var first = await decoder.ReadAudioAsync(new float[6], token);
        Assert.Equal(3, first.FrameCount);
        var reads = input.BytesRead;
        var position = input.Position;
        var selection = decoder.Selection;

        var identity = await identityProvider.GetAnalysisIdentityAsync(token);

        Assert.NotNull(identity);
        Assert.Equal(identity, await identityProvider.GetAnalysisIdentityAsync(token));
        Assert.Equal(reads, input.BytesRead);
        Assert.Equal(position, input.Position);
        Assert.Equal(selection, decoder.Selection);
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(token);
        await canceled.CancelAsync();
        var cancellation = await Assert.ThrowsAsync<OperationCanceledException>(() =>
            ReadIdentityAsync(identityProvider, canceled.Token));
        Assert.Equal(canceled.Token, cancellation.CancellationToken);
        Assert.Equal(reads, input.BytesRead);
        Assert.Equal(position, input.Position);
        Assert.Equal(3, (await decoder.ReadAudioAsync(new float[2], token)).StartFrame);
        await decoder.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => ReadIdentityAsync(identityProvider, token));
    }

    /// <summary>Raw groups, fixed-channel sectors and STR's aggregate soundtrack use distinct decoder recipes.</summary>
    [Fact]
    public async Task ActualDecoderInterpretationsHaveDistinctIdentities()
    {
        var token = TestContext.Current.CancellationToken;
        var identities = new HashSet<AudioWaveformCacheKey>();
        foreach (var kind in new[] { "xa", "raw", "str" })
        {
            using var input = new StrObservedStream(Bytes(kind));
            await using var decoder = Open(kind, input, token);
            var identity = await Assert.IsAssignableFrom<IAudioAnalysisIdentityProvider>(decoder).GetAnalysisIdentityAsync(token);
            Assert.NotNull(identity);
            Assert.True(identities.Add(identity));
        }
    }

    /// <summary>STR without selected audio declines persistent analysis identity without touching its retained video input.</summary>
    /// <param name="hasAudio">Whether an existing audio track is explicitly deselected.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StrAbsentOrDeselectedAudioHasNoIdentity(bool hasAudio)
    {
        var token = TestContext.Current.CancellationToken;
        using var input = new StrObservedStream(StrDecodedMediaTestFixture.Video(audio: hasAudio));
        await using var decoder = new StrDecodedMediaDecoder(input, leaveOpen: true, cancellationToken: token);
        if (hasAudio)
        {
            Assert.NotNull(await decoder.GetAnalysisIdentityAsync(token));
            await decoder.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.Zero,
                new DecodedMediaTrackSelection("video:0", null)), token);
        }
        var position = input.Position;
        var reads = input.BytesRead;

        Assert.Null(await decoder.GetAnalysisIdentityAsync(token));

        Assert.Equal(reads, input.BytesRead);
        Assert.Equal(position, input.Position);
        Assert.Equal(new DecodedMediaTrackSelection("video:0", null), decoder.Selection);
    }

    /// <summary>Real Shared cache entries hit only for the same selected occurrence, recipe and external fingerprint.</summary>
    [Fact]
    public async Task SharedFinalCacheSeparatesSelectedChannelRecipeAndDependency()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new XaStreamConversionFixture();
        var seven = XaPlaybackTestData.Create("seven");
        var two = (byte[])seven.Clone();
        for (var offset = 0; offset < two.Length; offset += XaStreamConversionFixture.SectorBytes)
        {
            two[offset + 1] = two[offset + 5] = 2;
        }
        using var firstInput = new MemoryStream(seven, writable: false);
        using var secondInput = new MemoryStream(two, writable: false);
        await using var firstDecoder = new XaDecodedMediaDecoder(firstInput, leaveOpen: true, cancellationToken: token);
        await using var secondDecoder = new XaDecodedMediaDecoder(secondInput, leaveOpen: true, cancellationToken: token);
        var firstTrack = Assert.Single(firstDecoder.Description.Tracks);
        var secondTrack = Assert.Single(secondDecoder.Description.Tracks);
        Assert.Equal("7", firstTrack.NativeId);
        Assert.Equal("2", secondTrack.NativeId);
        Assert.Equal(await firstDecoder.GetAnalysisIdentityAsync(token), await secondDecoder.GetAnalysisIdentityAsync(token));
        var description = firstDecoder.Description with { Tracks = [firstTrack, secondTrack] };
        var path = Path.Combine(fixture.Expected, "multiplexed.xa");
        await File.WriteAllBytesAsync(path, XaStreamConversionFixture.Join(seven, two), token);
        var dependency = ManagedAudioAnalysisIdentity.Create("fixture-decoder-v1", [1, 2, 3]);
        var envelope = new AudioWaveformEnvelope(37800, 2, 1, 1, 1, true, 0, 0,
            [new AudioWaveformPeak(-0.25f, 0.5f), new AudioWaveformPeak(-0.5f, 0.25f)]);
        var first = await OpenEntryAsync(fixture.Actual, path, firstTrack, description, "waveform-v1", dependency, token);
        Assert.True(first.TryStore(envelope, token));

        var same = await OpenEntryAsync(fixture.Actual, path, firstTrack, description, "waveform-v1", dependency, token);
        Assert.Equal(envelope.GetPeak(0, 0), Assert.IsType<AudioWaveformEnvelope>(same.TryRead(token)).GetPeak(0, 0));
        var otherChannel = await OpenEntryAsync(fixture.Actual, path, secondTrack, description, "waveform-v1", dependency, token);
        Assert.Null(otherChannel.TryRead(token));
        var otherRecipe = await OpenEntryAsync(fixture.Actual, path, firstTrack, description, "waveform-v2", dependency, token);
        Assert.Null(otherRecipe.TryRead(token));
        var otherDependency = await OpenEntryAsync(fixture.Actual, path, firstTrack, description, "waveform-v1",
            ManagedAudioAnalysisIdentity.Create("fixture-decoder-v1", [1, 2, 4]), token);
        Assert.Null(otherDependency.TryRead(token));
    }

    /// <summary>Opens the public Shared composition boundary without accessing a private digest or bypassing storage.</summary>
    /// <param name="directory">The fixture-owned cache root.</param>
    /// <param name="path">The same retained multiplexed source for every occurrence.</param>
    /// <param name="track">The selected original channel's real decoder metadata.</param>
    /// <param name="description">The source's complete occurrence catalog and timing.</param>
    /// <param name="recipe">The requested waveform interpretation.</param>
    /// <param name="identity">The complete managed decoder and external dependency identity.</param>
    /// <param name="token">The test's existing cancellation token.</param>
    /// <returns>An actual cache entry after bounded hashing of the retained file.</returns>
    private static async Task<AudioWaveformCacheEntry> OpenEntryAsync(string directory, string path,
        DecodedMediaTrack track, DecodedMediaDescription description, string recipe, AudioWaveformCacheKey identity,
        CancellationToken token)
    {
        var request = AudioWaveformCacheRequest.FromPreparedMediaFile(directory, path, track, description, recipe,
            _ => ValueTask.FromResult(identity));
        var entry = await request.OpenAsync(token);
        Assert.NotNull(entry);
        return entry;
    }

    /// <summary>Creates one real application decoder while retaining input ownership for read observations.</summary>
    /// <param name="kind">The original decoded interpretation.</param>
    /// <param name="input">The test-owned encoded cursor.</param>
    /// <param name="token">The test token.</param>
    /// <returns>The actual portable decoded-media implementation.</returns>
    private static IDecodedMediaDecoder Open(string kind, Stream input, CancellationToken token) => kind == "str"
        ? new StrDecodedMediaDecoder(input, leaveOpen: true, cancellationToken: token)
        : new XaDecodedMediaDecoder(input, leaveOpen: true, cancellationToken: token);

    /// <summary>Uses existing stable stereo fixtures so cursor advancement is directly comparable across adapters.</summary>
    /// <param name="kind">Fixed-channel XA, raw XA or STR.</param>
    /// <returns>The original encoded fixture.</returns>
    private static byte[] Bytes(string kind) => kind switch
    {
        "str" => StrDecodedMediaTestFixture.Video(),
        "raw" => XaPlaybackTestData.Create("raw"),
        _ => XaPlaybackTestData.Create("seven")
    };

    /// <summary>Consumes one identity ValueTask and exposes an ordinary task to exception assertions.</summary>
    /// <param name="provider">The actual decoder identity provider.</param>
    /// <param name="token">The exact request token being tested.</param>
    /// <returns>The single completed identity lookup.</returns>
    private static async Task<AudioWaveformCacheKey?> ReadIdentityAsync(IAudioAnalysisIdentityProvider provider,
        CancellationToken token) => await provider.GetAnalysisIdentityAsync(token).ConfigureAwait(false);
}
