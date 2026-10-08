using System.Globalization;

namespace NeversoftMultitool.Core.Formats.Vid1;

/// <summary>Captures effective VID1 diagnostic settings for one immutable decoding session.</summary>
/// <remarks>
/// Pixel settings are normalized to the behavior of the existing decoder. The cache identity
/// describes these settings only; callers must also identify the source, decoder and poster recipe.
/// </remarks>
internal sealed class Vid1DecoderOptions
{
    /// <summary>Initializes a session from already normalized values without retaining an environment reader.</summary>
    /// <param name="readerMode">The effective reader layout.</param>
    /// <param name="roundingBias">The forced rounding bit, or null for the frame-derived value.</param>
    /// <param name="predictionMode">The effective intra prediction selection.</param>
    /// <param name="scanMode">The effective scan selection.</param>
    /// <param name="writeOffset">The signed intra write offset.</param>
    /// <param name="fieldPrediction">Whether field prediction is enabled.</param>
    /// <param name="interResidualBundleB">Whether inter residuals use bundle B.</param>
    /// <param name="useSecondaryTailForLowPeek">The effective process-latched low-peek behavior.</param>
    /// <param name="logFramesLimit">The exclusive frame index limit for diagnostic logging.</param>
    private Vid1DecoderOptions(
        string readerMode, int? roundingBias, string predictionMode, string scanMode,
        int writeOffset, bool fieldPrediction, bool interResidualBundleB,
        bool useSecondaryTailForLowPeek, int logFramesLimit)
    {
        ReaderMode = readerMode;
        RoundingBias = roundingBias;
        PredictionMode = predictionMode;
        ScanMode = scanMode;
        WriteOffset = writeOffset;
        FieldPrediction = fieldPrediction;
        InterResidualBundleB = interResidualBundleB;
        UseSecondaryTailForLowPeek = useSecondaryTailForLowPeek;
        LogFramesLimit = logFramesLimit;
        PixelCacheIdentity =
            "vid1-pixels-v1|reader=" + readerMode +
            "|round=" + (roundingBias?.ToString(CultureInfo.InvariantCulture) ?? "auto") +
            "|prediction=" + predictionMode + "|scan=" + scanMode +
            "|offset=" + writeOffset.ToString(CultureInfo.InvariantCulture) +
            "|field=" + (fieldPrediction ? "1" : "0") +
            "|bundleB=" + (interResidualBundleB ? "1" : "0") +
            "|lowPeek=" + (useSecondaryTailForLowPeek ? "1" : "0");
    }

    /// <summary>Gets the canonical reader layout, including whether readers share a cursor.</summary>
    public string ReaderMode { get; }

    /// <summary>Gets the forced rounding bit, or null when each frame supplies its default.</summary>
    public int? RoundingBias { get; }

    /// <summary>Gets all, luma, chroma or none for intra prediction.</summary>
    public string PredictionMode { get; }

    /// <summary>Gets auto, zigzag, horizontal or vertical for intra coefficient scanning.</summary>
    public string ScanMode { get; }

    /// <summary>Gets the signed intra reconstruction offset; absent or invalid input means zero.</summary>
    public int WriteOffset { get; }

    /// <summary>Gets whether the exact opt-in value enabled field prediction.</summary>
    public bool FieldPrediction { get; }

    /// <summary>Gets whether inter residuals use coefficient bundle B instead of A.</summary>
    public bool InterResidualBundleB { get; }

    /// <summary>Gets the effective low-peek choice captured from the existing process latch.</summary>
    public bool UseSecondaryTailForLowPeek { get; }

    /// <summary>Gets the exclusive frame index limit for logging; invalid input means zero.</summary>
    public int LogFramesLimit { get; }

    /// <summary>Gets a bounded, invariant and versioned identity for pixel-affecting options, excluding logging.</summary>
    public string PixelCacheIdentity { get; }

    /// <summary>Captures each session setting once and uses the coefficient decoder's existing low-peek latch.</summary>
    /// <returns>An immutable snapshot that performs no further environment reads.</returns>
    /// <remarks>Reads occur sequentially; external environment changes during capture are not an atomic transaction.</remarks>
    public static Vid1DecoderOptions Capture()
    {
        return FromEnvironment(Environment.GetEnvironmentVariable,
            Vid1CoefficientDecoder.EffectiveSecondaryTailForLowPeek);
    }

    /// <summary>Captures settings from a supplied reader, preserving the decoder's numeric and case rules.</summary>
    /// <param name="read">Reads one value for each supported session variable. It is not retained.</param>
    /// <param name="effectiveSecondaryTailForLowPeek">The already effective low-peek latch, not a fresh environment value.</param>
    /// <returns>Normalized settings with a cache identity derived from the exact captured pixel options.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="read"/> is null.</exception>
    /// <remarks>Reader exceptions propagate. Integers use the current culture, matching the existing decoder.</remarks>
    public static Vid1DecoderOptions FromEnvironment(
        Func<string, string?> read, bool effectiveSecondaryTailForLowPeek)
    {
        ArgumentNullException.ThrowIfNull(read);
        var readerMode = NormalizeReaderMode(read("VID1_READER_MODE"));
        var roundingBias = int.TryParse(read("VID1_ROUNDING_BIAS"), out var bias) ? (int?)(bias & 1) : null;
        var predictionMode = read("VID1_A878_PREDICT")?.ToLowerInvariant() switch
        {
            null or "all" => "all",
            "luma" => "luma",
            "chroma" => "chroma",
            _ => "none"
        };
        var scanMode = read("VID1_A878_SCAN_MODE")?.ToLowerInvariant() switch
        {
            "zigzag" => "zigzag",
            "horizontal" => "horizontal",
            "vertical" => "vertical",
            _ => "auto"
        };
        var writeOffset = int.TryParse(read("VID1_A878_WRITE_OFFSET"), out var offset) ? offset : 0;
        var fieldPrediction = read("VID1_FIELD_PREDICTION") == "1";
        var interResidualBundleB = string.Equals(read("VID1_INTER_RESIDUAL_BUNDLE"), "B",
            StringComparison.OrdinalIgnoreCase);
        var logFramesLimit = int.TryParse(read("VID1_LOG_FRAMES"), out var limit) ? limit : 0;
        return new Vid1DecoderOptions(readerMode, roundingBias, predictionMode, scanMode,
            writeOffset, fieldPrediction, interResidualBundleB, effectiveSecondaryTailForLowPeek, logFramesLimit);
    }

    /// <summary>Normalizes reader aliases while retaining the existing special case rule for flag skipping.</summary>
    /// <param name="value">The unmodified reader-mode environment value.</param>
    /// <returns>A canonical layout with the same reader buffers, cursor sharing and flag-offset behavior.</returns>
    private static string NormalizeReaderMode(string? value)
    {
        if (string.Equals(value, "split-no-flagskip", StringComparison.OrdinalIgnoreCase))
        {
            return "split-no-flagskip";
        }

        return value switch
        {
            null or "" or "shared-coded" => "shared-coded",
            "coded-flags" => "coded-flags",
            "bitstream" => "bitstream",
            "header" or "legacy-header" => "header",
            "header-split" => "header-split",
            _ => "split"
        };
    }
}
