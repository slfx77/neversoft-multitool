namespace NeversoftMultitool.Core.Formats.Video;

/// <summary>Describes one complete frame with sorted final chunk occurrences and no compressed payload copy.</summary>
/// <param name="FrameNumber">The existing nonnegative signed frame identifier.</param>
/// <param name="Width">Width from the frame's first recognized video sector.</param>
/// <param name="Height">Height from that first sector.</param>
/// <param name="Chunks">Final chunk occurrences in ascending index order.</param>
/// <param name="PayloadBytes">The sum of their complete allocated piece lengths.</param>
internal sealed record StrFrameInfo(int FrameNumber, int Width, int Height, StrFrameChunk[] Chunks, int PayloadBytes);
