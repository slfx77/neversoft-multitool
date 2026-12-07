// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Browse;

/// <summary>The preview surface a selected node needs; exactly one is visible.</summary>
internal enum FilesPreviewSurface
{
    /// <summary>A level or an unopened archive: its name and what it holds.</summary>
    Placeholder,

    /// <summary>The bytes as text or hex.</summary>
    Contents,

    /// <summary>A picture (from step 5; Contents until then).</summary>
    Image,

    /// <summary>A player for audio and video (from steps 8 and 9; Contents until then).</summary>
    Media,

    /// <summary>A 3D view of a model or level (from step 7; Contents until then).</summary>
    Model
}
