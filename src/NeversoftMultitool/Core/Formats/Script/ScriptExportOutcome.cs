namespace NeversoftMultitool.Core.Formats.Script;

/// <summary>Reports one script export without retaining its parsed graph or serialized text.</summary>
/// <param name="Success">Whether the destination was written completely.</param>
/// <param name="ErrorMessage">The existing parser or input/output failure text when the item failed.</param>
internal sealed record ScriptExportOutcome(bool Success, string? ErrorMessage = null)
{
    /// <summary>The exported QB's indexed script count; zero for TRG or failed exports.</summary>
    public int ScriptCount { get; init; }

    /// <summary>The exported QB's indexed global count; zero for TRG or failed exports.</summary>
    public int GlobalCount { get; init; }

    /// <summary>QB name and enum tokens resolved locally or globally when verbose statistics were requested.</summary>
    public int ResolvedNameCount { get; init; }

    /// <summary>Total QB name and enum tokens when verbose statistics were requested.</summary>
    public int NameCount { get; init; }

    /// <summary>The exported TRG's declared node count; zero for QB or failed exports.</summary>
    public int NodeCount { get; init; }

    /// <summary>The exported TRG's major format version; zero for QB or failed exports.</summary>
    public int VersionMajor { get; init; }

    /// <summary>The exported TRG's minor format version; zero for QB or failed exports.</summary>
    public int VersionMinor { get; init; }

    /// <summary>The CLI's five most frequent TRG node types, or empty when verbose statistics were not requested.</summary>
    public string NodeTypeSummary { get; init; } = "";
}
