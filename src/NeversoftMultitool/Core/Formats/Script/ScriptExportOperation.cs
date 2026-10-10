using NeversoftMultitool.Core.Formats.Qb;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core.Formats.Script;

/// <summary>Exports QB source or TRG JSON with recoverable per-item failures and independent job cancellation.</summary>
internal sealed class ScriptExportOperation : IExecutableOperation<ScriptExportRequest, ScriptExportOutcome>
{
    /// <summary>Parses or borrows one captured script and writes its existing serialized representation.</summary>
    /// <param name="request">The source, optional parse and output plan retained by the caller until completion.</param>
    /// <param name="cancellationToken">Cancels this job independently of source navigation.</param>
    /// <returns>Compact statistics or an item failure so other planned inputs can still be exported.</returns>
    /// <exception cref="OperationCanceledException">Cancellation stops execution; earlier outputs remain intact.</exception>
    public Task<ScriptExportOutcome> ExecuteAsync(ScriptExportRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var (text, outcome) = request.Kind switch
            {
                ScriptAssetKind.Qb => DecompileQb(request, cancellationToken),
                ScriptAssetKind.Trg => SerializeTrg(request, cancellationToken),
                _ => throw new ArgumentOutOfRangeException(nameof(request), request.Kind, "Unsupported script kind.")
            };

            cancellationToken.ThrowIfCancellationRequested();
            var outputDirectory = Path.GetDirectoryName(request.OutputPath);
            if (!string.IsNullOrEmpty(outputDirectory))
            {
                Directory.CreateDirectory(outputDirectory);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.WriteAllText(request.OutputPath, text);
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(outcome);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new ScriptExportOutcome(false, error.Message));
        }
    }

    /// <summary>Decompiles a borrowed or freshly parsed QB and reduces its graph to optional name counts.</summary>
    /// <param name="request">The captured QB source, parse, and empty-token/reporting policies.</param>
    /// <param name="cancellationToken">Checked after parsing and decompilation before any output is written.</param>
    /// <returns>The unchanged decompiler text and compact successful-export statistics.</returns>
    /// <exception cref="InvalidDataException">Empty tokens are rejected when the caller requests CLI compatibility.</exception>
    private static (string Text, ScriptExportOutcome Outcome) DecompileQb(ScriptExportRequest request,
        CancellationToken cancellationToken)
    {
        var qb = request.ParsedQb ?? ScriptAssetParser.ParseQb(request.Source);
        cancellationToken.ThrowIfCancellationRequested();
        if (request.RejectEmptyQbTokens && qb.Tokens.Count == 0)
        {
            throw new InvalidDataException("QB contains no recognized tokens.");
        }

        var text = QbDecompiler.Decompile(qb);
        cancellationToken.ThrowIfCancellationRequested();
        var resolved = 0;
        var names = 0;
        if (request.IncludeVerboseStatistics)
        {
            foreach (var token in qb.Tokens)
            {
                if (token.Type is not (QbTokenType.Name or QbTokenType.Enum))
                {
                    continue;
                }

                names++;
                if (qb.LocalNames.ContainsKey(token.NameChecksum) || QbKey.QbKey.TryResolve(token.NameChecksum) != null)
                {
                    resolved++;
                }
            }
        }

        return (text, new ScriptExportOutcome(true)
        {
            ScriptCount = qb.ScriptCount,
            GlobalCount = qb.GlobalCount,
            ResolvedNameCount = resolved,
            NameCount = names
        });
    }

    /// <summary>Uses the TRG writer's existing JSON serialization and captures its optional five-type summary.</summary>
    /// <param name="request">The captured TRG source, optional parse, and reporting policy.</param>
    /// <param name="cancellationToken">Checked after parsing and serialization before any output is written.</param>
    /// <returns>The same JSON used by <see cref="Trg.TrgFile.WriteJson" /> and compact node statistics.</returns>
    private static (string Text, ScriptExportOutcome Outcome) SerializeTrg(ScriptExportRequest request,
        CancellationToken cancellationToken)
    {
        var trg = request.ParsedTrg ?? ScriptAssetParser.ParseTrg(request.Source, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var text = trg.ToJson();
        cancellationToken.ThrowIfCancellationRequested();
        var types = request.IncludeVerboseStatistics
            ? string.Join(", ", trg.Nodes
                .GroupBy(node => node.Type)
                .OrderByDescending(group => group.Count())
                .Select(group => $"{group.Key}:{group.Count()}")
                .Take(5))
            : "";
        return (text, new ScriptExportOutcome(true)
        {
            NodeCount = trg.NodeCount,
            VersionMajor = trg.VersionMajor,
            VersionMinor = trg.VersionMinor,
            NodeTypeSummary = types
        });
    }
}
