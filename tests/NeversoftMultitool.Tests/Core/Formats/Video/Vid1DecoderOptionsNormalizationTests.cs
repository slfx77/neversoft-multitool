using NeversoftMultitool.Core.Formats.Vid1;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Checks captured VID1 settings preserve the decoder's existing environment interpretation.</summary>
public sealed class Vid1DecoderOptionsNormalizationTests
{
    /// <summary>Checks aliases, shared cursors and the deliberately different flag-skip case rule.</summary>
    /// <param name="raw">The environment value.</param><param name="expected">The effective reader layout.</param>
    [Theory]
    [InlineData(null, "shared-coded")]
    [InlineData("", "shared-coded")]
    [InlineData("shared-coded", "shared-coded")]
    [InlineData("coded-flags", "coded-flags")]
    [InlineData("bitstream", "bitstream")]
    [InlineData("header", "header")]
    [InlineData("legacy-header", "header")]
    [InlineData("header-split", "header-split")]
    [InlineData("split-no-flagskip", "split-no-flagskip")]
    [InlineData("SpLiT-No-FlAgSkIp", "split-no-flagskip")]
    [InlineData("split", "split")]
    [InlineData("SHARED-CODED", "split")]
    [InlineData("BITSTREAM", "split")]
    [InlineData("LEGACY-HEADER", "split")]
    [InlineData("header ", "split")]
    [InlineData("unknown", "split")]
    public void ReaderModePreservesLayoutAndCaseRules(string? raw, string expected)
    {
        Assert.Equal(expected, Capture("VID1_READER_MODE", raw).ReaderMode);
    }

    /// <summary>Checks absent prediction enables all blocks while empty or unknown values disable prediction.</summary>
    /// <param name="raw">The environment value.</param><param name="expected">The effective prediction selection.</param>
    [Theory]
    [InlineData(null, "all")]
    [InlineData("ALL", "all")]
    [InlineData("LuMa", "luma")]
    [InlineData("CHROMA", "chroma")]
    [InlineData("none", "none")]
    [InlineData("", "none")]
    [InlineData("all ", "none")]
    [InlineData("unknown", "none")]
    public void PredictionModePreservesAbsentAndUnknownDistinction(string? raw, string expected)
    {
        Assert.Equal(expected, Capture("VID1_A878_PREDICT", raw).PredictionMode);
    }

    /// <summary>Checks explicit scan overrides and fallback to prediction-derived scan selection.</summary>
    /// <param name="raw">The environment value.</param><param name="expected">The effective scan selection.</param>
    [Theory]
    [InlineData(null, "auto")]
    [InlineData("", "auto")]
    [InlineData("AUTO", "auto")]
    [InlineData("ZIGZAG", "zigzag")]
    [InlineData("Horizontal", "horizontal")]
    [InlineData("vertical", "vertical")]
    [InlineData("vertical ", "auto")]
    [InlineData("unknown", "auto")]
    public void ScanModePreservesExplicitOverrides(string? raw, string expected)
    {
        Assert.Equal(expected, Capture("VID1_A878_SCAN_MODE", raw).ScanMode);
    }

    /// <summary>Checks invalid rounding stays frame-derived and valid integers contribute their low bit.</summary>
    /// <param name="raw">The environment value.</param><param name="expected">The forced bit or null for automatic rounding.</param>
    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("invalid", null)]
    [InlineData("2147483648", null)]
    [InlineData("0", 0)]
    [InlineData("1", 1)]
    [InlineData("2", 0)]
    [InlineData("3", 1)]
    [InlineData("-1", 1)]
    [InlineData("-2147483648", 0)]
    public void RoundingBiasRetainsAutomaticStateAndLowBit(string? raw, int? expected)
    {
        Assert.Equal(expected, Capture("VID1_ROUNDING_BIAS", raw).RoundingBias);
    }

    /// <summary>Checks offsets retain their full signed range and invalid input keeps the existing zero default.</summary>
    /// <param name="raw">The environment value.</param><param name="expected">The effective signed offset.</param>
    [Theory]
    [InlineData(null, 0)]
    [InlineData("invalid", 0)]
    [InlineData("2147483648", 0)]
    [InlineData(" 17 ", 17)]
    [InlineData("-2147483648", int.MinValue)]
    [InlineData("2147483647", int.MaxValue)]
    public void WriteOffsetPreservesSignedRange(string? raw, int expected)
    {
        Assert.Equal(expected, Capture("VID1_A878_WRITE_OFFSET", raw).WriteOffset);
    }

    /// <summary>Checks field prediction accepts only the exact opt-in string.</summary>
    /// <param name="raw">The environment value.</param><param name="expected">Whether field prediction is enabled.</param>
    [Theory]
    [InlineData(null, false)]
    [InlineData("1", true)]
    [InlineData("01", false)]
    [InlineData(" 1", false)]
    [InlineData("true", false)]
    public void FieldPredictionRequiresExactOptIn(string? raw, bool expected)
    {
        Assert.Equal(expected, Capture("VID1_FIELD_PREDICTION", raw).FieldPrediction);
    }

    /// <summary>Checks bundle B accepts either letter case without trimming or interpreting other values.</summary>
    /// <param name="raw">The environment value.</param><param name="expected">Whether bundle B is selected.</param>
    [Theory]
    [InlineData(null, false)]
    [InlineData("B", true)]
    [InlineData("b", true)]
    [InlineData(" B", false)]
    [InlineData("A", false)]
    public void ResidualBundlePreservesCaseRule(string? raw, bool expected)
    {
        Assert.Equal(expected, Capture("VID1_INTER_RESIDUAL_BUNDLE", raw).InterResidualBundleB);
    }

    /// <summary>Checks logging retains the parsed exclusive frame limit, including negative values.</summary>
    /// <param name="raw">The environment value.</param><param name="expected">The effective exclusive limit.</param>
    [Theory]
    [InlineData(null, 0)]
    [InlineData("invalid", 0)]
    [InlineData("2147483648", 0)]
    [InlineData("-7", -7)]
    [InlineData("2147483647", int.MaxValue)]
    public void LoggingLimitPreservesParsedValue(string? raw, int expected)
    {
        Assert.Equal(expected, Capture("VID1_LOG_FRAMES", raw).LogFramesLimit);
    }

    /// <summary>Creates a snapshot with one configured variable and the default process latch.</summary>
    /// <param name="name">The configured variable name.</param><param name="value">Its captured value.</param>
    /// <returns>An isolated snapshot that never reads the process environment.</returns>
    private static Vid1DecoderOptions Capture(string name, string? value)
    {
        return Vid1DecoderOptions.FromEnvironment(key => key == name ? value : null, false);
    }
}
