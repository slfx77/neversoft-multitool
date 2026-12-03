using NeversoftMultitool.Core.Formats.Gbc;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Trg;

namespace NeversoftMultitool.Core.Formats.Script;

/// <summary>Captures one script source, format and planned destination before an export begins.</summary>
/// <param name="Source">The exact file or materialized archive occurrence retained by the caller.</param>
/// <param name="Kind">The script interpretation selected by discovery.</param>
/// <param name="OutputPath">The destination assigned by the caller's complete batch path planner.</param>
/// <param name="RejectEmptyQbTokens">Preserves the CLI's rejection of QB inputs with no recognized tokens.</param>
/// <param name="IncludeVerboseStatistics">Includes name resolution or node-type counts for CLI reporting.</param>
internal sealed record ScriptExportRequest(AssetSource Source, ScriptAssetKind Kind, string OutputPath,
    bool RejectEmptyQbTokens = false, bool IncludeVerboseStatistics = false)
{
    /// <summary>An existing QB parse captured before execution, borrowed read-only for this export.</summary>
    public QbFile? ParsedQb { get; init; }

    /// <summary>An existing TRG parse captured before execution, borrowed read-only for this export.</summary>
    public TrgFile? ParsedTrg { get; init; }

    /// <summary>An existing THPS1 GBC catalog captured before execution, borrowed read-only for this export.</summary>
    public GbcThps1SpriteProgramCatalog? ParsedGbcThps1 { get; init; }

    /// <summary>An existing THPS2 GBC catalog captured before execution, borrowed read-only for this export.</summary>
    public GbcThps2FrameProgramCatalog? ParsedGbcThps2 { get; init; }
}
