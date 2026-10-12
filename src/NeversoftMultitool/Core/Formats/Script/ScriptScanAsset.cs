using Slfx77.Multitool.Core.Assets;

namespace NeversoftMultitool.Core.Formats.Script;

/// <summary>Captures one script's original input and occurrence independently of presentation order.</summary>
/// <param name="Source">The original loose file or archive entry retained by the Explore lifetime.</param>
/// <param name="Kind">The parser family selected by the existing script-name policy.</param>
/// <param name="Reference">The source-qualified identity, including original ancestor ordinals for nested entries.</param>
/// <param name="RelativePath">The source-relative display path, including the root archive name when applicable.</param>
/// <remarks>Nested references identify captured inputs; all payload reads use Source and its retained lifetime.</remarks>
internal sealed record ScriptScanAsset(AssetSource Source, ScriptAssetKind Kind, AssetReference Reference,
    string RelativePath)
{
    /// <summary>The captured original byte extent, or null when metadata was unavailable; never inferred by reading payload bytes.</summary>
    internal long? ByteLength { get; init; }

    /// <summary>Preserves the existing script catalog's full virtual display identity.</summary>
    internal string DisplayName => Source.DisplayName;
}
