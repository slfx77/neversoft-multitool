using System.Text;
using NeversoftMultitool.Core.Formats.Gbc;
using NeversoftMultitool.Core.Formats.Qb;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core.Formats.Script;

/// <summary>Exports script source, JSON or program listings with recoverable per-item failures and independent job cancellation.</summary>
internal sealed class ScriptExportOperation : IExecutableOperation<ScriptExportRequest, ScriptExportOutcome>
{
    /// <summary>The exception-data key carrying a real completed publication suppressed by this operation's existing post-write cancellation check.</summary>
    internal const string PublishedResultDataKey = "ScriptExportOperation.PublishedResult";

    /// <summary>Links an already completed processing failure to the unchanged requested-cancellation exception.</summary>
    internal const string ProcessingFailureDataKey = "ScriptExportOperation.ProcessingFailure";

    private const string RetirementDataKey = "ScriptExportOperation.Retirement";
    private static readonly IReadOnlyList<IReadOnlyList<string>> ProcessingRetirementStages =
    [
        [StagedStreamExport.OutputRetirementDataKey],
        [StagedStreamExport.InputRetirementDataKey, "SeekableInputSnapshot.InputRetirement",
            "PreEntrySnapshot.EncodedInputRetirement", "PreEntrySnapshot.DecodedInputRetirement"]
    ];
    private static readonly IReadOnlyList<IReadOnlyList<string>> CompletedRetirementStages = [[RetirementDataKey]];
    private static readonly IReadOnlyList<string> ProcessingFailureLinks = [ProcessingFailureDataKey];

    /// <summary>Returns only this operation's completed owner, including known aggregates and its explicit cancellation link.</summary>
    /// <param name="failure">The original script failure or complete captured workflow graph.</param>
    /// <returns>The same cached ordered owner, or null for ordinary or unrelated staged failures.</returns>
    /// <remarks>Lookup never cleans up or scans arbitrary wrappers. Aggregate projection deduplicates the exact cached
    /// owners instead of reopening their raw output/input markers; callers retain this owner before their source lease.</remarks>
    internal static IAsyncDisposable? GetRetirement(Exception failure) =>
        AssetInputRetirement.GetRetirement(failure, RetirementDataKey, CompletedRetirementStages, ProcessingFailureLinks);

    private readonly Func<string, Func<Stream, CancellationToken, Task>, CancellationToken,
        Task<StagedStreamExportResult>> _publish;

    /// <summary>Preserves parameterless construction and the existing Shared writer, overwrite, cancellation and cleanup policy.</summary>
    public ScriptExportOperation() : this(PublishAsync)
    {
    }

    /// <summary>Borrows an internal publication wrapper for deterministic boundary observations.</summary>
    /// <param name="publish">An owning publication delegate; its return confirms publication and must use the supplied original text writer and token.</param>
    /// <remarks>No output is inferred from file existence; ordinary callers use the unchanged parameterless construction.</remarks>
    internal ScriptExportOperation(Func<string, Func<Stream, CancellationToken, Task>, CancellationToken,
        Task<StagedStreamExportResult>> publish)
    {
        ArgumentNullException.ThrowIfNull(publish);
        _publish = publish;
    }

    /// <summary>Invokes the sole Shared generated-stream publisher with the existing overwrite and ownership policy.</summary>
    /// <param name="path">The original planned output destination.</param>
    /// <param name="write">The existing UTF-8 writer over Shared's borrowed temporary stream.</param>
    /// <param name="cancellationToken">The unchanged owning job token.</param>
    /// <returns>The actual committed byte count supplied by Shared after publication.</returns>
    private static Task<StagedStreamExportResult> PublishAsync(string path,
        Func<Stream, CancellationToken, Task> write, CancellationToken cancellationToken) =>
        StagedStreamExport.WriteGeneratedAsync(path, write, overwrite: true, cancellationToken: cancellationToken);

    /// <summary>Parses or borrows one captured script and stages its existing serialized representation before publication.</summary>
    /// <param name="request">The source, optional parse and output plan retained by the caller until completion.</param>
    /// <param name="cancellationToken">Cancels this job independently of source navigation.</param>
    /// <returns>Compact statistics or an item failure so other planned inputs can still be exported.</returns>
    /// <exception cref="OperationCanceledException">Cancellation stops execution; earlier outputs remain intact.</exception>
    /// <remarks>Existing formatting, overwrite policy and caller-owned input lifetime remain unchanged. Shared owns
    /// only the sibling temporary and publication; a prepublication failure retains any previous output. The original
    /// post-write cancellation check remains. Cancellation after publication still suppresses the ordinary return,
    /// but its original exception carries a confirmed publication receipt without changing CLI accounting.
    /// Failed output/input retirement is nonrecoverable until the host explicitly retries its retained owner;
    /// requested cancellation still throws the original job-token check and links the completed marked failure.</remarks>
    public async Task<ScriptExportOutcome> ExecuteAsync(ScriptExportRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var (write, outcome) = request.Kind switch
            {
                ScriptAssetKind.Qb => PrepareText(DecompileQb(request, cancellationToken)),
                ScriptAssetKind.Trg => PrepareText(SerializeTrg(request, cancellationToken)),
                ScriptAssetKind.GbcThps1 or ScriptAssetKind.GbcThps2 => PrepareGbcListing(request, cancellationToken),
                _ => throw new ArgumentOutOfRangeException(nameof(request), request.Kind, "Unsupported script kind.")
            };

            cancellationToken.ThrowIfCancellationRequested();
            var outputDirectory = Path.GetDirectoryName(request.OutputPath);
            if (!string.IsNullOrEmpty(outputDirectory))
            {
                Directory.CreateDirectory(outputDirectory);
            }

            cancellationToken.ThrowIfCancellationRequested();
            var publication = await _publish(request.OutputPath, write, cancellationToken).ConfigureAwait(false);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException cancellation)
            {
                // Construct the receipt only after the real publisher returns; the original cancellation still propagates.
                cancellation.Data[PublishedResultDataKey] = new ScriptExportPublishedResult(request, outcome, publication);
                throw;
            }
            return outcome;
        }
        catch (Exception error)
        {
            // Classification happens only after the publisher/source has finished attaching its known owners.
            var retirement = AssetInputRetirement.GetRetirement(error, RetirementDataKey,
                ProcessingRetirementStages, Array.Empty<string>());
            if (error is OperationCanceledException)
            {
                throw;
            }
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException cancellation)
            {
                if (retirement is not null)
                {
                    cancellation.Data[ProcessingFailureDataKey] = error;
                    cancellation.Data[RetirementDataKey] = retirement;
                }
                throw;
            }
            if (retirement is not null)
            {
                // Ordinary failures remain recoverable; unfinished cleanup must reach the existing host owner.
                throw;
            }
            return new ScriptExportOutcome(false, error.Message);
        }
    }

    private static (Func<Stream, CancellationToken, Task> Write, ScriptExportOutcome Outcome) PrepareText(
        (string Text, ScriptExportOutcome Outcome) result) =>
        ((output, token) => WriteTextAsync(output, result.Text, token), result.Outcome);

    private static (Func<Stream, CancellationToken, Task> Write, ScriptExportOutcome Outcome) PrepareGbcListing(
        ScriptExportRequest request, CancellationToken cancellationToken)
    {
        if (request.Kind == ScriptAssetKind.GbcThps1)
        {
            var catalog = request.ParsedGbcThps1 ?? ScriptAssetParser.ParseGbcThps1(request.Source, cancellationToken);
            return ((output, token) => WriteGbcListingAsync(output,
                writer => GbcThps1ProgramListing.Write(writer, catalog, null, token), token), new ScriptExportOutcome(true));
        }

        var frames = request.ParsedGbcThps2 ?? ScriptAssetParser.ParseGbcThps2(request.Source, cancellationToken);
        return ((output, token) => WriteGbcListingAsync(output,
            writer => GbcThps2FrameProgramListing.Write(writer, frames, null, token), token), new ScriptExportOutcome(true));
    }

    private static async Task WriteGbcListingAsync(Stream output, Action<TextWriter> write,
        CancellationToken cancellationToken)
    {
        await using var writer = new StreamWriter(output, new UTF8Encoding(false, true), 1024, leaveOpen: true);
        write(writer);
        await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Writes the existing complete text through a bounded encoder without changing its characters or line endings.</summary>
    /// <param name="output">Shared's borrowed sibling-temporary stream, never retained or closed here.</param>
    /// <param name="text">The unchanged decompiler or JSON representation already produced by the adapter.</param>
    /// <param name="cancellationToken">Cancels writes and flushing before Shared's publication boundary.</param>
    /// <returns>Completion after the UTF-8 bytes have been flushed to the borrowed temporary stream.</returns>
    /// <exception cref="EncoderFallbackException">The text contains an invalid UTF-16 sequence, retaining File.WriteAllText's strict encoding.</exception>
    /// <exception cref="IOException">The borrowed output cannot be written or flushed.</exception>
    /// <exception cref="OperationCanceledException">Writing or flushing observes cancellation.</exception>
    /// <remarks>UTF-8 without a BOM and strict fallback match the original default File.WriteAllText encoding.
    /// The serializer's full string remains in memory; this method does not claim streamed QB parsing or serialization.</remarks>
    private static async Task WriteTextAsync(Stream output, string text, CancellationToken cancellationToken)
    {
        await using var writer = new StreamWriter(output, new UTF8Encoding(false, true), 1024, leaveOpen: true);
        await writer.WriteAsync(text.AsMemory(), cancellationToken).ConfigureAwait(false);
        await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Decompiles a borrowed or freshly parsed QB and reduces its graph to optional name counts.</summary>
    /// <param name="request">The captured QB source, parse, and empty-token/reporting policies.</param>
    /// <param name="cancellationToken">Cancels source preparation and token reads, and is checked before publication.</param>
    /// <returns>The unchanged decompiler text and compact successful-export statistics.</returns>
    /// <exception cref="InvalidDataException">Empty tokens are rejected when the caller requests CLI compatibility.</exception>
    private static (string Text, ScriptExportOutcome Outcome) DecompileQb(ScriptExportRequest request,
        CancellationToken cancellationToken)
    {
        var qb = request.ParsedQb ?? ScriptAssetParser.ParseQb(request.Source, cancellationToken);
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
