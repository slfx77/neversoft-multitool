namespace NeversoftMultitool.Core.Formats.Vid1;

/// <summary>Retains the exact safe-intra classification without loading a frame's compressed packet.</summary>
/// <param name="PreambleClass">The existing parsed VOP preamble class.</param>
/// <param name="IsPartial">Whether the existing frame parser encountered an incomplete header.</param>
/// <param name="HasCodedPayload">Whether the complete frame has any bytes after its parsed header.</param>
internal readonly record struct Vid1SeekFrameInfo(int PreambleClass, bool IsPartial, bool HasCodedPayload);
