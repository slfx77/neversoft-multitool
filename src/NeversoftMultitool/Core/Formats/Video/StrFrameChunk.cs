namespace NeversoftMultitool.Core.Formats.Video;

/// <summary>Locates one final occurrence of a compressed sector piece without retaining its payload.</summary>
/// <param name="Offset">Physical byte offset after the video sector header.</param>
/// <param name="Length">Form 1 or Form 2 compressed piece length.</param>
internal readonly record struct StrFrameChunk(long Offset, int Length);
