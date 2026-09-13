using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Vid1;
using Slfx77.Multitool.Core.Assets;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Checks occurrence and recipe identity fields cannot alias merely because filenames or display strings match.</summary>
public sealed class Vid1PosterCacheIdentityTests
{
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
            Vid1PosterCacheIdentity.Create(reference, "atvi.vid", hash, 96, options),
            Vid1PosterCacheIdentity.Create(new AssetReference("source-b", reference.Path), "atvi.vid", hash, 96, options),
            Vid1PosterCacheIdentity.Create(new AssetReference(reference.SourceId, "two/atvi.vid"), "atvi.vid", hash, 96, options),
            Vid1PosterCacheIdentity.Create(reference, "other.vid", hash, 96, options),
            Vid1PosterCacheIdentity.Create(reference, "atvi.vid", otherHash, 96, options),
            Vid1PosterCacheIdentity.Create(reference, "atvi.vid", hash, 192, options)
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
        var first = Vid1PosterCacheIdentity.Create(new AssetReference(longSource, "a|b.vid"), "c.vid", hash, 96, options);
        var second = Vid1PosterCacheIdentity.Create(new AssetReference(longSource, "a.vid"), "b|c.vid", hash, 96, options);
        var surrogateOne = Vid1PosterCacheIdentity.Create(new AssetReference("\uD800", "a.vid"), "a.vid", hash, 96, options);
        var surrogateTwo = Vid1PosterCacheIdentity.Create(new AssetReference("\uD801", "a.vid"), "a.vid", hash, 96, options);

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

        Assert.Equal(Vid1PosterCacheIdentity.Create(reference, "atvi.vid", new byte[32], 96, quiet),
            Vid1PosterCacheIdentity.Create(reference, "atvi.vid", new byte[32], 96, verbose));
    }
}
