namespace NeversoftMultitool.Core.Formats.Vid1;

/// <summary>Indexes a compressed frame and its inherited header state without retaining packet bytes.</summary>
/// <param name="Offset">Absolute VIDD chunk offset in the protected source.</param>
/// <param name="Size">Validated complete VIDD extent, including the chunk header.</param>
/// <param name="SpritePointCountBefore">Sprite-point state before this frame was parsed.</param>
/// <param name="SpriteWarpAccuracyBefore">Sprite accuracy before this frame was parsed.</param>
/// <param name="SeekInfo">Metadata used for safe intra-frame seek anchors.</param>
internal readonly record struct Vid1IndexedVideoFrame(long Offset, int Size, int? SpritePointCountBefore,
    int? SpriteWarpAccuracyBefore, Vid1SeekFrameInfo SeekInfo);
