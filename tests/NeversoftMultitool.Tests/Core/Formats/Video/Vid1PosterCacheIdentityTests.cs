using Slfx77.Multitool.Media.Video;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Vid1;
using Slfx77.Multitool.Core.Assets;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Checks occurrence and recipe identity fields cannot alias merely because filenames or display strings match.</summary>
public sealed class Vid1PosterCacheIdentityTests
{
    /// <summary>Checks shared serialization retains all 362 bytes of the fixed legacy VID1 key representation.</summary>
    [Fact]
    public void SharedKeyRetainsCompleteLegacySerialization()
    {
        // Golden bytes transcribe the BinaryWriter field order and exact UTF-16 hashes at parent 75840e23.
        var legacyBytes = Convert.FromHexString(
            "166e6d742d766964312d706f737465722d6b65792d763103ec8e17d0fc6a7f51da59bbc1c623c5d8738f1d334f9bafe6ceb0cec31dd99567112b61e0c7f255cb23e79fceb99d3c5e4f98f299014dd8f2cd03aff3a517b206907e3613341c8a4bfe39a2c50bb1b70a48406b1258c0bfaddcf5fec5a712b4000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f216e6d742d766964312d73747265616d2d706f737465722d70726f66696c652d76313c6475726174696f6e2d74656e74682d6361707065642d6f6e652d7365636f6e642d72676261382d6e6561726573742d6e6f2d75707363616c652d76316b766964312d706978656c732d76317c7265616465723d7368617265642d636f6465647c726f756e643d6175746f7c70726564696374696f6e3d616c6c7c7363616e3d6175746f7c6f66667365743d307c6669656c643d307c62756e646c65423d307c6c6f775065656b3d306000000060000000");
        var digest = Enumerable.Range(0, 32).Select(value => (byte)value).ToArray();
        var options = Vid1DecoderOptions.FromEnvironment(_ => null, false);

        var key = VideoPosterCacheIdentity.Create(new AssetReference("source", "folder/atvi.vid"), "atvi.vid",
            digest, 96, 96, Vid1CachedPoster.CreatePolicy(options));

        Assert.Equal(362, legacyBytes.Length);
        Assert.Equal(new Slfx77.Multitool.Core.Caching.ThumbnailCacheKey(legacyBytes), key);
        Assert.Equal("f2fe1690e728776693c0fb4f377ef158da103faa4bf259455c96784c7234b858", key.Digest);
    }

    /// <summary>Checks source, relative placement, original variant filename, bytes and size independently distinguish posters.</summary>
    [Fact]
    public void CompletePixelInputsRemainDistinct()
    {
        var options = Vid1PosterOptionsFixture.Options();
        var hash = SHA256.HashData(new byte[] { 1 });
        var otherHash = SHA256.HashData(new byte[] { 2 });
        var reference = new AssetReference("source-a", "one/atvi.vid");
        var keys = new[]
        {
            VideoPosterCacheIdentity.Create(reference, "atvi.vid", hash, 96, 96, Vid1CachedPoster.CreatePolicy(options)),
            VideoPosterCacheIdentity.Create(new AssetReference("source-b", reference.Path), "atvi.vid", hash, 96, 96, Vid1CachedPoster.CreatePolicy(options)),
            VideoPosterCacheIdentity.Create(new AssetReference(reference.SourceId, "two/atvi.vid"), "atvi.vid", hash, 96, 96, Vid1CachedPoster.CreatePolicy(options)),
            VideoPosterCacheIdentity.Create(reference, "other.vid", hash, 96, 96, Vid1CachedPoster.CreatePolicy(options)),
            VideoPosterCacheIdentity.Create(reference, "atvi.vid", otherHash, 96, 96, Vid1CachedPoster.CreatePolicy(options)),
            VideoPosterCacheIdentity.Create(reference, "atvi.vid", hash, 192, 192, Vid1CachedPoster.CreatePolicy(options))
        };
        Assert.Equal(keys.Length, keys.Distinct().Count());
    }

    /// <summary>Checks framing and exact UTF-16 identity survive long values, delimiters and unmatched surrogates.</summary>
    [Fact]
    public void NamesRemainBoundedAndUnambiguouslyFramed()
    {
        var options = Vid1PosterOptionsFixture.Options();
        var hash = new byte[32];
        var longSource = "source-" + new string('x', 100_000);
        var first = VideoPosterCacheIdentity.Create(new AssetReference(longSource, "a|b.vid"), "c.vid", hash, 96, 96, Vid1CachedPoster.CreatePolicy(options));
        var second = VideoPosterCacheIdentity.Create(new AssetReference(longSource, "a.vid"), "b|c.vid", hash, 96, 96, Vid1CachedPoster.CreatePolicy(options));
        var surrogateOne = VideoPosterCacheIdentity.Create(new AssetReference("\uD800", "a.vid"), "a.vid", hash, 96, 96, Vid1CachedPoster.CreatePolicy(options));
        var surrogateTwo = VideoPosterCacheIdentity.Create(new AssetReference("\uD801", "a.vid"), "a.vid", hash, 96, 96, Vid1CachedPoster.CreatePolicy(options));

        Assert.Equal(64, first.Digest.Length);
        Assert.NotEqual(first, second);
        Assert.NotEqual(surrogateOne, surrogateTwo);
    }

    /// <summary>Checks logging and equivalent normalized option spellings reuse the same actual persistent key.</summary>
    [Fact]
    public void EquivalentPixelOptionsReuseIdentity()
    {
        var reference = new AssetReference("source", "atvi.vid");
        var quiet = Vid1DecoderOptions.FromEnvironment(_ => null, false);
        var verbose = Vid1DecoderOptions.FromEnvironment(name => name switch
        {
            "VID1_READER_MODE" => "shared-coded",
            "VID1_LOG_FRAMES" => "123",
            _ => null
        }, false);

        Assert.Equal(VideoPosterCacheIdentity.Create(reference, "atvi.vid", new byte[32], 96, 96, Vid1CachedPoster.CreatePolicy(quiet)),
            VideoPosterCacheIdentity.Create(reference, "atvi.vid", new byte[32], 96, 96, Vid1CachedPoster.CreatePolicy(verbose)));
    }
}
