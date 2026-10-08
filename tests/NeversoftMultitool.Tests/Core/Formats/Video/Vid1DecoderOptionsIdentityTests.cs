using System.Globalization;
using NeversoftMultitool.Core.Formats.Vid1;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Checks immutable decoder snapshots and pixel identities cannot alias distinct effective settings.</summary>
public sealed class Vid1DecoderOptionsIdentityTests
{
    /// <summary>Checks each pixel setting independently changes identity, including automatic versus forced zero.</summary>
    /// <param name="name">The changed variable.</param><param name="value">A nondefault effective value.</param>
    [Theory]
    [InlineData("VID1_READER_MODE", "coded-flags")]
    [InlineData("VID1_READER_MODE", "bitstream")]
    [InlineData("VID1_READER_MODE", "header")]
    [InlineData("VID1_READER_MODE", "header-split")]
    [InlineData("VID1_READER_MODE", "split-no-flagskip")]
    [InlineData("VID1_READER_MODE", "split")]
    [InlineData("VID1_ROUNDING_BIAS", "0")]
    [InlineData("VID1_ROUNDING_BIAS", "1")]
    [InlineData("VID1_A878_PREDICT", "none")]
    [InlineData("VID1_A878_PREDICT", "luma")]
    [InlineData("VID1_A878_PREDICT", "chroma")]
    [InlineData("VID1_A878_SCAN_MODE", "zigzag")]
    [InlineData("VID1_A878_SCAN_MODE", "horizontal")]
    [InlineData("VID1_A878_SCAN_MODE", "vertical")]
    [InlineData("VID1_A878_WRITE_OFFSET", "-1")]
    [InlineData("VID1_FIELD_PREDICTION", "1")]
    [InlineData("VID1_INTER_RESIDUAL_BUNDLE", "B")]
    public void PixelOptionsChangeIdentity(string name, string value)
    {
        var defaults = Vid1DecoderOptions.FromEnvironment(_ => null, false);
        var changed = Vid1DecoderOptions.FromEnvironment(key => key == name ? value : null, false);

        Assert.NotEqual(defaults.PixelCacheIdentity, changed.PixelCacheIdentity);
    }

    /// <summary>Checks alternate spellings with identical behavior reuse one pixel identity.</summary>
    /// <param name="name">The configured variable.</param><param name="first">The first spelling.</param>
    /// <param name="second">The equivalent spelling.</param>
    [Theory]
    [InlineData("VID1_READER_MODE", null, "shared-coded")]
    [InlineData("VID1_READER_MODE", "legacy-header", "header")]
    [InlineData("VID1_READER_MODE", "SPLIT-NO-FLAGSKIP", "split-no-flagskip")]
    [InlineData("VID1_READER_MODE", "BITSTREAM", "unknown")]
    [InlineData("VID1_ROUNDING_BIAS", "-1", "3")]
    [InlineData("VID1_ROUNDING_BIAS", "0", "2")]
    [InlineData("VID1_ROUNDING_BIAS", null, "invalid")]
    [InlineData("VID1_A878_PREDICT", "", "none")]
    [InlineData("VID1_A878_SCAN_MODE", "invalid", "auto")]
    [InlineData("VID1_A878_WRITE_OFFSET", "invalid", "0")]
    [InlineData("VID1_INTER_RESIDUAL_BUNDLE", "b", "B")]
    public void EquivalentSettingsShareIdentity(string name, string? first, string? second)
    {
        var left = Vid1DecoderOptions.FromEnvironment(key => key == name ? first : null, false);
        var right = Vid1DecoderOptions.FromEnvironment(key => key == name ? second : null, false);

        Assert.Equal(left.PixelCacheIdentity, right.PixelCacheIdentity);
    }

    /// <summary>Checks captured logging can differ without invalidating identical pixels.</summary>
    [Fact]
    public void LoggingDoesNotAffectPixelIdentity()
    {
        var quiet = Vid1DecoderOptions.FromEnvironment(_ => null, false);
        var verbose = Vid1DecoderOptions.FromEnvironment(key => key == "VID1_LOG_FRAMES" ? "999" : null, false);

        Assert.Equal(0, quiet.LogFramesLimit);
        Assert.Equal(999, verbose.LogFramesLimit);
        Assert.Equal(quiet.PixelCacheIdentity, verbose.PixelCacheIdentity);
    }

    /// <summary>Checks the actual low-peek latch changes identity even when the live environment would disagree.</summary>
    [Fact]
    public void LowPeekUsesSuppliedEffectiveLatch()
    {
        var reads = new List<string>();
        var secondary = Vid1DecoderOptions.FromEnvironment(key =>
        {
            reads.Add(key);
            return key == "VID1_LOW_PEEK_MODE" ? "disabled" : null;
        }, true);
        var ordinary = Vid1DecoderOptions.FromEnvironment(_ => "secondary-tail", false);

        Assert.True(secondary.UseSecondaryTailForLowPeek);
        Assert.False(ordinary.UseSecondaryTailForLowPeek);
        Assert.DoesNotContain("VID1_LOW_PEEK_MODE", reads);
        var sameDefaults = Vid1DecoderOptions.FromEnvironment(_ => null, false);
        Assert.NotEqual(sameDefaults.PixelCacheIdentity, secondary.PixelCacheIdentity);
    }

    /// <summary>Checks a snapshot reads every supported session variable once and remains stable after the source changes.</summary>
    [Fact]
    public void CapturedOptionsRemainIndependentOfMutableReader()
    {
        var values = new Dictionary<string, string?>
        {
            ["VID1_READER_MODE"] = "header",
            ["VID1_ROUNDING_BIAS"] = "1",
            ["VID1_LOG_FRAMES"] = "12"
        };
        var reads = new Dictionary<string, int>();
        var first = Vid1DecoderOptions.FromEnvironment(key =>
        {
            reads[key] = reads.GetValueOrDefault(key) + 1;
            return values.GetValueOrDefault(key);
        }, false);
        var identity = first.PixelCacheIdentity;
        values["VID1_READER_MODE"] = "bitstream";
        values["VID1_ROUNDING_BIAS"] = "0";
        values["VID1_LOG_FRAMES"] = "99";
        var second = Vid1DecoderOptions.FromEnvironment(values.GetValueOrDefault, true);

        Assert.Equal("header", first.ReaderMode);
        Assert.Equal(1, first.RoundingBias);
        Assert.Equal(12, first.LogFramesLimit);
        Assert.Equal(identity, first.PixelCacheIdentity);
        Assert.Equal("bitstream", second.ReaderMode);
        Assert.Equal(0, second.RoundingBias);
        Assert.Equal(99, second.LogFramesLimit);
        Assert.NotEqual(first.PixelCacheIdentity, second.PixelCacheIdentity);
        string[] expectedKeys =
        ["VID1_READER_MODE", "VID1_ROUNDING_BIAS", "VID1_A878_PREDICT", "VID1_A878_SCAN_MODE",
            "VID1_A878_WRITE_OFFSET", "VID1_FIELD_PREDICTION", "VID1_INTER_RESIDUAL_BUNDLE", "VID1_LOG_FRAMES"];
        Assert.Equal(expectedKeys.Order(StringComparer.Ordinal), reads.Keys.Order(StringComparer.Ordinal));
        Assert.All(reads.Values, count => Assert.Equal(1, count));
    }

    /// <summary>Checks integer parsing keeps current-culture behavior while the resulting identity uses invariant numbers.</summary>
    [Fact]
    public void NumericCaptureUsesCurrentCultureAndIdentityUsesInvariantCulture()
    {
        var original = CultureInfo.CurrentCulture;
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NegativeSign = "~";
        culture.NumberFormat.PositiveSign = "!";
        try
        {
            CultureInfo.CurrentCulture = culture;
            var captured = Vid1DecoderOptions.FromEnvironment(key => key switch
            {
                "VID1_ROUNDING_BIAS" => "!3",
                "VID1_A878_WRITE_OFFSET" => "~37",
                "VID1_LOG_FRAMES" => "!12",
                _ => null
            }, false);

            Assert.Equal(1, captured.RoundingBias);
            Assert.Equal(-37, captured.WriteOffset);
            Assert.Equal(12, captured.LogFramesLimit);
            Assert.Contains("|round=1|", captured.PixelCacheIdentity);
            Assert.Contains("|offset=-37|", captured.PixelCacheIdentity);
            Assert.DoesNotContain("~", captured.PixelCacheIdentity);
            Assert.DoesNotContain("!", captured.PixelCacheIdentity);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    /// <summary>Checks arbitrary raw values cannot inject cache fields or grow the serialized identity without bound.</summary>
    [Fact]
    public void PixelIdentityHasVersionedBoundedCanonicalFields()
    {
        var untrusted = "|reader=header|round=1|" + new string('x', 100_000);
        var captured = Vid1DecoderOptions.FromEnvironment(_ => untrusted, true);

        Assert.Equal("vid1-pixels-v1|reader=split|round=auto|prediction=none|scan=auto|offset=0|field=0|bundleB=0|lowPeek=1",
            captured.PixelCacheIdentity);
        Assert.InRange(captured.PixelCacheIdentity.Length, 1, 256);
        Assert.All(captured.PixelCacheIdentity, character => Assert.InRange((int)character, 0x20, 0x7e));
    }

    /// <summary>Checks invalid readers fail directly and reader exceptions retain their identity.</summary>
    [Fact]
    public void CaptureRejectsNullReaderAndPreservesReaderFailures()
    {
        Assert.Throws<ArgumentNullException>(() => Vid1DecoderOptions.FromEnvironment(null!, false));
        var expected = new IOException("Settings source failed.");

        var actual = Assert.Throws<IOException>(() => Vid1DecoderOptions.FromEnvironment(_ => throw expected, false));

        Assert.Same(expected, actual);
    }
}
