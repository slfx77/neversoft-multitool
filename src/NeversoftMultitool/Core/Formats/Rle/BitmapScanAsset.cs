using Slfx77.Multitool.Core.Assets;

namespace NeversoftMultitool.Core.Formats.Rle;

/// <summary>Captures a bitmap's original input and exact browser occurrence before presentation can reorder it.</summary>
/// <param name="Source">The original file or archive entry, retained by its Explore lifetime.</param>
/// <param name="FileName">The original leaf name used to select the bitmap decoder.</param>
/// <param name="RelativePath">The original source-relative display path, including any nested containers.</param>
/// <param name="DetectedWidth">The legacy width probe result; zero means a failed or unavailable probe.</param>
/// <param name="Reference">The source-qualified browser identity; nested tokens identify the captured input only.</param>
/// <remarks>Nested references are not reopened through the root archive; all reads use <see cref="Source"/>.</remarks>
internal sealed record BitmapScanAsset(AssetSource Source, string FileName, string RelativePath,
    int DetectedWidth, AssetReference Reference);
