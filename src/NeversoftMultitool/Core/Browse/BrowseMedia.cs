// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Browse;

/// <summary>What a file holds, from its name only; a file can hold several kinds, such as a PSX model with textures.</summary>
[Flags]
internal enum BrowseMedia
{
    /// <summary>No media rule claims the name.</summary>
    None = 0,

    /// <summary>Game textures (PSX, TEX, IMG, PVR, GBA and GBC carts and others).</summary>
    Texture = 1,

    /// <summary>A bitmap picture (RLE, BMR, ZLB, BMP, TGA, PNG, JPEG, GIF, TIFF, N64 images).</summary>
    Bitmap = 2,

    /// <summary>A model the Models view shows.</summary>
    Model = 4,

    /// <summary>A level, such as a THAW PS2 worldzone PAK.</summary>
    Level = 8,

    /// <summary>Sound; name rules arrive in step 9.</summary>
    Audio = 16,

    /// <summary>Movies; name rules arrive in step 8.</summary>
    Video = 32,

    /// <summary>A script (QB, SQB, TRG, the GBC program catalog).</summary>
    Script = 64
}
