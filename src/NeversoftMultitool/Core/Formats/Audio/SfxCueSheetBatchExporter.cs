using System.Diagnostics.CodeAnalysis;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     Exports the true cue mappings from every usable sheet owned by one bank.
///     Returning false is an explicit request for the caller to extract the raw
///     bank once; this happens only when no sheet resolves to authored cues.
/// </summary>
internal static class SfxCueSheetBatchExporter
{
    /// <summary>Retains original cue selection, output layout and raw-bank fallback without requesting cancellation.</summary>
    /// <param name="sheets">Borrowed original-order sheet bytes.</param><param name="bankStem">The bank's preplanned output stem.</param>
    /// <param name="bank">The explicitly resolved original bank bytes.</param><param name="outputDir">Caller-owned destination.</param>
    /// <param name="result">The existing result when a true sheet is selected, otherwise null.</param>
    /// <returns>False only when no sheet resolves to authored cues.</returns>
    internal static bool TryExtractToWav(
        IReadOnlyList<SfxCueSheetBatchInput> sheets,
        string bankStem,
        SfxExtractor.SfxBankBytes bank,
        string outputDir,
        [NotNullWhen(true)] out AudioConvertResult? result) =>
        TryExtractToWav(sheets, bankStem, bank, outputDir, out result, CancellationToken.None);

    /// <summary>Preserves original-order sheet selection and partial completed WAVs while honoring the owning conversion token.</summary>
    /// <param name="sheets">Borrowed original-order sheet bytes; no source ownership transfers.</param>
    /// <param name="bankStem">The bank's preplanned output stem.</param><param name="bank">The original resolved bank bytes.</param>
    /// <param name="outputDir">Caller-owned destination, never removed by cancellation.</param>
    /// <param name="result">The existing terminal result when authored cues were handled; absent on raw-bank fallback.</param>
    /// <param name="cancellationToken">Cancels between sheet resolution, planned outputs and each cue's decode/publication.</param>
    /// <returns>False only after uncanceled resolution finds no true cue sheet.</returns>
    /// <exception cref="OperationCanceledException">Requested cancellation propagates and cannot be mistaken for raw-bank fallback.</exception>
    internal static bool TryExtractToWav(
        IReadOnlyList<SfxCueSheetBatchInput> sheets,
        string bankStem,
        SfxExtractor.SfxBankBytes bank,
        string outputDir,
        [NotNullWhen(true)] out AudioConvertResult? result,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sheets);
        ArgumentNullException.ThrowIfNull(bankStem);
        ArgumentNullException.ThrowIfNull(outputDir);

        cancellationToken.ThrowIfCancellationRequested();
        var resolved = new List<(string FileName, string RelativePath, SfxExtractionPlan Plan)>();
        foreach (var sheet in sheets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SfxExtractionPlan? plan = null;
            var trueSheet = sheet.Data is not null &&
                SfxByteBankResolver.TryResolvePlanFromBytes(sheet.Data, bank, out plan, out _) &&
                plan.Mappings.Count > 0 && plan.Mappings.All(static mapping => mapping.Cue is not null);
            cancellationToken.ThrowIfCancellationRequested();
            if (trueSheet)
            {
                resolved.Add((sheet.FileName, sheet.RelativePath, plan!));
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return TryExtractResolvedToWav(resolved, bankStem, null, outputDir, out result, cancellationToken);
    }

    /// <summary>Publishes resolved byte or captured-stream sheets through one layout and count policy.</summary>
    /// <param name="resolved">Original-order true sheets whose complete resolution has already finished.</param>
    /// <param name="bankStem">The unchanged bank output stem.</param>
    /// <param name="preparedBank">A borrowed retained bank, or null for the existing byte/path plans.</param>
    /// <param name="outputDir">The caller-owned destination, never removed by cancellation.</param>
    /// <param name="result">The terminal cue result, or null when the caller must extract the raw bank once.</param>
    /// <param name="cancellationToken">Cancels the existing naming, cue publication and terminal boundaries.</param>
    /// <returns>Whether any true sheet selected cue export instead of raw-bank fallback.</returns>
    /// <remarks>Mapping enumerations remain lazy inside the existing per-cue exporter. No source is opened here.</remarks>
    internal static bool TryExtractResolvedToWav(
        IReadOnlyList<(string FileName, string RelativePath, SfxExtractionPlan Plan)> resolved,
        string bankStem,
        Stream? preparedBank,
        string outputDir,
        [NotNullWhen(true)] out AudioConvertResult? result,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (resolved.Count == 0)
        {
            result = null;
            return false;
        }

        if (resolved.Count == 1)
        {
            result = SfxExtractor.ExtractToWavCore(resolved[0].Plan, bankStem, outputDir, preparedBank,
                cancellationToken);
            return true;
        }

        var sheetStems = AudioOutputStemPlanner.Plan(resolved
            .Select(static sheet => new AudioOutputStemInput(sheet.FileName, sheet.RelativePath))
            .ToArray());
        cancellationToken.ThrowIfCancellationRequested();
        var bankOutputDir = Path.Combine(outputDir, bankStem);
        var samplesWritten = 0;
        string? firstError = null;

        for (var index = 0; index < resolved.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (resolved[index].Plan.Mappings.Count == 0)
            {
                continue;
            }

            var sheetResult = SfxExtractor.ExtractToWavCore(resolved[index].Plan, sheetStems[index],
                bankOutputDir, preparedBank, cancellationToken);
            samplesWritten = checked(samplesWritten + sheetResult.SamplesWritten);
            firstError ??= sheetResult.ErrorMessage;
        }

        cancellationToken.ThrowIfCancellationRequested();
        result = new AudioConvertResult
        {
            Success = samplesWritten > 0,
            SamplesWritten = samplesWritten,
            ErrorMessage = samplesWritten > 0
                ? null
                : firstError ?? "No WAV files could be extracted from the resolved SFX cue sheets"
        };
        return true;
    }
}
