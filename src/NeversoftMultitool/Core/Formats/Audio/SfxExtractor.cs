using System.Diagnostics.CodeAnalysis;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     Extracts SFX cue tables by resolving them against companion KAT/VAB soundbanks.
///     The on-disk format (decomp-verified against the THPS2 PSX prototype's SFX_ParseSFXFile /
///     playSFX, 2026-07-09) is a flat array of 16-byte cue records terminated by a
///     0xFFFFFFFF word: marker(u8, 0xFE = loop), VAB program(u8), category(u8, selects tone
///     1&lt;&lt;category), MIDI note(u8), pitch(u16), volume(u16), alias(u16 — the cue's lookup key).
///     VAB companions resolve exactly via the program tone table (tone +0x16 = VAG index);
///     Dreamcast/PC KAT companions use the Spider-Man-style direct program→sample rule, and
///     THPS2 DC banks (whose tone tables shipped only in the PSX VAB) fall back to full
///     companion-bank extraction so the asset still converts.
/// </summary>
public static class SfxExtractor
{
    internal const int EntrySize = 16;
    internal const uint CueTerminator = 0xFFFFFFFF;
    internal const byte LoopMarker = 0xFE;
    internal const int AliasScoreThreshold = 24;
    internal const int AliasMarginThreshold = 8;

    public static List<SfxSampleInfo> EnumerateSamples(string inputPath)
    {
        return SfxPathResolver.TryResolvePlan(inputPath, out var plan, out _)
            ? plan.Mappings.Select(static mapping => mapping.ToSampleInfo()).ToList()
            : [];
    }

    /// <summary>
    ///     In-memory variant: caller supplies SFX bytes plus optional companion KAT/VAB bytes.
    ///     Cross-sibling alias fallback is skipped (only the explicit companion is tried).
    /// </summary>
    public static List<SfxSampleInfo> EnumerateSamples(byte[] sfxData, SfxBankBytes? bankBytes)
    {
        return bankBytes is { } bank &&
               TryResolveSamples(sfxData, bank, out var resolution, out _)
            ? resolution.Samples.ToList()
            : [];
    }

    /// <summary>
    ///     Resolves an in-memory SFX table against one explicit companion bank
    ///     and preserves whether its rows are true cue mappings or the existing
    ///     conservative full-bank fallback.
    /// </summary>
    public static bool TryResolveSamples(
        byte[] sfxData,
        SfxBankBytes bankBytes,
        [NotNullWhen(true)] out SfxResolution? resolution,
        out string error)
    {
        if (!SfxByteBankResolver.TryResolvePlanFromBytes(sfxData, bankBytes, out var plan, out error))
        {
            resolution = null;
            return false;
        }

        if (plan.Mappings.Count == 0)
        {
            resolution = null;
            error = "Resolved SFX bank contains no sample mappings";
            return false;
        }

        var kind = plan.Mappings.All(static mapping => mapping.Cue != null)
            ? SfxResolutionKind.ResolvedCues
            : SfxResolutionKind.FullBankFallback;
        resolution = new SfxResolution(
            kind,
            plan.Mappings.Select(static mapping => mapping.ToSampleInfo()).ToList());
        return true;
    }

    /// <summary>Resolves the supplied SFX and companion-bank bytes and exports one cue to WAV.</summary>
    public static string? ExtractSingleToWav(
        byte[] sfxData, string stem, int cueIndex, SfxBankBytes? bankBytes, string outputDir)
    {
        if (!SfxByteBankResolver.TryResolvePlanFromBytes(sfxData, bankBytes, out var plan, out _))
        {
            return null;
        }

        var mapping = plan.Mappings.FirstOrDefault(candidate => candidate.CueIndex == cueIndex);
        if (mapping == null)
        {
            return null;
        }

        return SfxPathResolver.ExtractBankSampleToWav(
            plan.BankSource,
            mapping.BankSample.ExternalIndex,
            outputDir,
            mapping.EffectiveSampleRate,
            stem);
    }

    /// <summary>Resolves and exports one original cue without materializing its bank or cue sheet.</summary>
    /// <param name="sfxSource">The explicit borrowed cue-sheet occurrence; companion discovery is not repeated.</param>
    /// <param name="stem">The existing preview output basename.</param>
    /// <param name="cueIndex">The original cue ordinal, or original bank index under full-bank fallback.</param>
    /// <param name="bankSource">The explicit borrowed VAB or KAT companion, captured once before reading the sheet.</param>
    /// <param name="bankFormat">The existing VAB or KAT format discriminator.</param>
    /// <param name="outputDir">The existing caller-owned preview destination.</param>
    /// <param name="cancellationToken">Cancels capture, cue parsing, metadata and bounded decoding/writing.</param>
    /// <returns>The original selected-sample WAV path, or null under the existing cue/decoder failure policy.</returns>
    /// <exception cref="ArgumentNullException">An explicit source is null.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled.</exception>
    /// <exception cref="IOException">Bank capture or retryable owned-input retirement fails.</exception>
    /// <exception cref="NotSupportedException">The bank exceeds the former byte-array input limit.</exception>
    /// <remarks>The caller retains both source leases through the call and any marked asynchronous retirement.
    /// Shared snapshots bound capture memory and retain temporary disk proportional to the bank and any forward-only
    /// cue sheet. Source implementations using the base OpenRead fallback can still materialize their existing payload.</remarks>
    public static string? ExtractSingleSourceToWav(AssetSource sfxSource, string stem, int cueIndex,
        AssetSource bankSource, string bankFormat, string outputDir, CancellationToken cancellationToken = default) =>
        SfxSourceExtractor.ExtractSingleToWav(sfxSource, stem, cueIndex, bankSource, bankFormat, outputDir,
            cancellationToken);

    /// <summary>Exports filesystem-resolved cues with the original stem and no cancellation request.</summary>
    /// <param name="inputPath">Original SFX path used by the existing companion resolver.</param>
    /// <param name="outputDir">Caller-owned destination; only the invocation's unique scratch directory is retired.</param>
    /// <returns>The existing completed-sample and failure accounting.</returns>
    public static AudioConvertResult ExtractToWav(string inputPath, string outputDir) =>
        ExtractToWav(inputPath, outputDir, CancellationToken.None);

    /// <summary>Resolves one filesystem input and exports cues while observing the owning job's cancellation.</summary>
    /// <param name="inputPath">Original SFX path used by the existing companion resolver.</param>
    /// <param name="outputDir">Caller-owned destination.</param>
    /// <param name="cancellationToken">Checked before resolution, between cues and before each completed sample is published.</param>
    /// <returns>The existing result; completed WAVs remain when a later cue is canceled.</returns>
    /// <exception cref="OperationCanceledException">The owning request canceled; no raw-bank fallback is requested.</exception>
    public static AudioConvertResult ExtractToWav(string inputPath, string outputDir, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ExtractToWav(inputPath, Path.GetFileNameWithoutExtension(inputPath), outputDir, cancellationToken);
    }

    /// <summary>Retains the filesystem variant's explicit output stem and original no-token behavior.</summary>
    /// <param name="inputPath">Original SFX path.</param><param name="stem">The preplanned output stem.</param>
    /// <param name="outputDir">Caller-owned destination.</param><returns>The existing cue extraction result.</returns>
    public static AudioConvertResult ExtractToWav(string inputPath, string stem, string outputDir) =>
        ExtractToWav(inputPath, stem, outputDir, CancellationToken.None);

    /// <summary>Resolves filesystem companions once and cancels before publishing an interrupted cue.</summary>
    /// <param name="inputPath">Original SFX path.</param><param name="stem">The preplanned output stem.</param>
    /// <param name="outputDir">Caller-owned destination; earlier completed WAVs are retained.</param>
    /// <param name="cancellationToken">Cancels between resolution, decoding and publication boundaries.</param>
    /// <returns>The unchanged completed-sample or resolution-error result.</returns>
    /// <exception cref="OperationCanceledException">The owning job canceled; synchronous resolution/decoding first drains.</exception>
    public static AudioConvertResult ExtractToWav(string inputPath, string stem, string outputDir,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var resolved = SfxPathResolver.TryResolvePlan(inputPath, out var plan, out var error);
        cancellationToken.ThrowIfCancellationRequested();
        return resolved ? ExtractToWavCore(plan, stem, outputDir, cancellationToken)
            : new AudioConvertResult { ErrorMessage = error };
    }

    /// <summary>Preserves the original in-memory companion and output behavior without a cancellation request.</summary>
    /// <param name="sfxData">Borrowed complete SFX bytes.</param><param name="stem">The preplanned output stem.</param>
    /// <param name="bankBytes">The explicitly resolved companion bank, or null for the existing resolution failure.</param>
    /// <param name="outputDir">Caller-owned destination.</param><returns>The unchanged extraction result.</returns>
    public static AudioConvertResult ExtractToWav(byte[] sfxData, string stem, SfxBankBytes? bankBytes, string outputDir) =>
        ExtractToWav(sfxData, stem, bankBytes, outputDir, CancellationToken.None);

    /// <summary>Exports borrowed source bytes under the existing mapping and output rules with cooperative cancellation.</summary>
    /// <param name="sfxData">Borrowed complete SFX bytes; no caller data is mutated or retained beyond the call.</param>
    /// <param name="stem">The preplanned output stem.</param><param name="bankBytes">The explicitly resolved companion bank.</param>
    /// <param name="outputDir">Caller-owned destination; earlier published WAVs remain after cancellation.</param>
    /// <param name="cancellationToken">Cancels between synchronous resolution, sample decoding and publication.</param>
    /// <returns>The unchanged extraction result for completed work.</returns>
    /// <exception cref="OperationCanceledException">The owning job canceled before the next output publication.</exception>
    public static AudioConvertResult ExtractToWav(byte[] sfxData, string stem, SfxBankBytes? bankBytes, string outputDir,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var resolved = SfxByteBankResolver.TryResolvePlanFromBytes(sfxData, bankBytes, out var plan, out var error);
        cancellationToken.ThrowIfCancellationRequested();
        return resolved ? ExtractToWavCore(plan, stem, outputDir, cancellationToken)
            : new AudioConvertResult { ErrorMessage = error };
    }

    /// <summary>Decodes one cue into invocation-owned scratch and checks cancellation before moving it to the final destination.</summary>
    /// <param name="plan">The existing resolved source and original-order cue mappings, borrowed through completion.</param>
    /// <param name="stem">The existing output naming stem.</param>
    /// <param name="outputDir">Caller-owned output; only this call's unique scratch child is deleted.</param>
    /// <param name="cancellationToken">Cancels before creation, between cues and after each synchronous decode drains.</param>
    /// <returns>The original count/result once all cues complete.</returns>
    /// <exception cref="OperationCanceledException">Cancellation leaves earlier completed WAVs and retires the current scratch file.</exception>
    /// <remarks>Cancellation cannot interrupt a blocked filesystem call or one synchronous sample decoder.
    /// The decoder closes its writer before returning. No background task or source ownership is introduced.</remarks>
    internal static AudioConvertResult ExtractToWavCore(SfxExtractionPlan plan, string stem, string outputDir,
        CancellationToken cancellationToken) =>
        ExtractToWavCore(plan, stem, outputDir, null, cancellationToken);

    /// <summary>Uses the same lazy cue, owned scratch and publication loop for bytes and one captured bank.</summary>
    /// <param name="plan">Original-order mappings and their resolved bank interpretation.</param>
    /// <param name="stem">The unchanged output and scratch decoding basename.</param>
    /// <param name="outputDir">Caller-owned output containing the existing bank or sheet directory.</param>
    /// <param name="preparedBank">The borrowed stable bank capture, or null to use the original byte/path writer.</param>
    /// <param name="cancellationToken">Cancels before creation, between cues and before final publication.</param>
    /// <returns>The existing completed-output count and error policy.</returns>
    /// <remarks>No mapping snapshot or extra enumeration is introduced; the caller retains prepared input through cleanup.</remarks>
    internal static AudioConvertResult ExtractToWavCore(SfxExtractionPlan plan, string stem, string outputDir,
        Stream? preparedBank, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var outDir = Path.Combine(outputDir, stem);
        // This directory is unconditionally removed in the finally block, so
        // give this invocation a name that it owns instead of reusing a
        // predictable path that may already contain user data.
        var tempDir = Path.Combine(outDir, $".__sfx_tmp_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var filesWritten = 0;

            foreach (var mapping in plan.Mappings)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var tempPath = preparedBank is null
                    ? SfxPathResolver.ExtractBankSampleToWav(plan.BankSource, mapping.BankSample.ExternalIndex,
                        tempDir, mapping.EffectiveSampleRate, stem)
                    : SfxSourceExtractor.ExtractCapturedSampleToWav(preparedBank, plan.BankSource.BankFormat,
                        mapping, stem, tempDir, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (tempPath == null || !File.Exists(tempPath))
                {
                    continue;
                }

                Directory.CreateDirectory(outDir);
                var finalPath = Path.Combine(outDir, $"{mapping.CueIndex:D3}.wav");
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(tempPath, finalPath, true);
                filesWritten++;
            }
            cancellationToken.ThrowIfCancellationRequested();

            return new AudioConvertResult
            {
                Success = filesWritten > 0,
                SamplesWritten = filesWritten,
                ErrorMessage = filesWritten > 0 ? null : "No WAV files could be extracted from the resolved SFX bank"
            };
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    public static bool CanExtract(string inputPath, out string error)
    {
        return SfxPathResolver.TryResolvePlan(inputPath, out _, out error);
    }

    public readonly record struct SfxBankBytes(byte[] Data, string Format); // Format = "KAT" | "VAB"

    public sealed record SfxSampleInfo(
        int CueIndex,
        int BankSampleIndex,
        int DataSize,
        int SampleRate,
        int Channels,
        string Encoding,
        string BankFormat,
        int Alias = -1,
        bool Loop = false);
}
