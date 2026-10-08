namespace NeversoftMultitool.Core.Formats.Vid1;

/// <summary>A validated chunk extent in a borrowed seekable stream.</summary>
/// <param name="Tag">Four-byte ASCII chunk tag.</param>
/// <param name="Offset">Absolute offset of the eight-byte chunk header.</param>
/// <param name="Size">Validated inclusive chunk size, at least eight bytes.</param>
internal readonly record struct Vid1PosterChunk(string Tag, long Offset, int Size)
{
    /// <summary>The exclusive end of the validated chunk extent.</summary>
    internal long End => Offset + Size;
}
