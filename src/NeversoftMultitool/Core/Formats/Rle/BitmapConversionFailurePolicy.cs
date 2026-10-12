namespace NeversoftMultitool.Core.Formats.Rle;

/// <summary>Selects the existing caller's treatment of expected bitmap input and output exceptions.</summary>
internal enum BitmapConversionFailurePolicy
{
    /// <summary>Returns ordinary failed items so GUI batches can preserve successes and continue.</summary>
    RecoverExpectedFailures,

    /// <summary>Propagates original exceptions so CLI batches retain their existing fail-stop behavior.</summary>
    Propagate
}
