// SPDX-License-Identifier: 0BSD

using System.Runtime.ExceptionServices;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Resolves explicit cues against one retained bank capture and the existing stream writers.</summary>
internal static class SfxSourceExtractor
{
    /// <summary>Captures a bank once, retires all original sheets, then exports true cues or that same raw bank.</summary>
    /// <param name="bankSource">The borrowed original bank; caller-owned source and output preflight remain unchanged.</param>
    /// <param name="bankFormat">The existing VAB or KAT interpretation, independent of the source extension.</param>
    /// <param name="sheets">Lazy original-order bindings, enumerated only after complete bank capture and original closure.</param>
    /// <param name="stem">The preplanned parent-bank output stem.</param>
    /// <param name="outputDir">The caller-owned destination, including any existing files or scratch directories.</param>
    /// <param name="sampleRate">The raw VAB fallback rate; true cues retain their authored effective rates.</param>
    /// <param name="cancellationToken">Cancels capture, sheet reads, resolution and the existing writer boundaries.</param>
    /// <param name="members">An explicit VAB waveform or cue subset, or null for the entire bank.</param>
    /// <returns>The existing cue or once-only raw-bank result after the capture retires.</returns>
    /// <exception cref="IOException">Bank capture, metadata access or marked original-input retirement fails.</exception>
    /// <exception cref="OperationCanceledException">The request or an original source operation is canceled.</exception>
    /// <remarks>Ordinary unreadable sheets remain ignored. Failed retirement is deliberately not swallowed: no output
    /// is admitted while an original sheet cursor remains retained. Encoded memory is bounded by Shared capture;
    /// parsed metadata remains proportional to cue and bank-entry counts. Byte-only AssetSource implementations
    /// retain their existing OpenRead fallback allocation. No borrowed source or source lease is disposed here.</remarks>
    internal static AudioConvertResult ExtractBankToWav(AssetSource bankSource, string bankFormat,
        IEnumerable<(string FileName, string RelativePath, AssetSource Source)> sheets, string stem,
        string outputDir, int sampleRate, CancellationToken cancellationToken,
        IReadOnlySet<VabMemberIdentity>? members = null)
    {
        ArgumentNullException.ThrowIfNull(bankSource);
        ArgumentNullException.ThrowIfNull(sheets);
        if (members is not null && bankFormat != "VAB")
        {
            throw new ArgumentException("VAB member selection requires a VAB bank.", nameof(bankFormat));
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (bankSource is ArchiveAssetSource { Entry.Size: > int.MaxValue } archived)
        {
            throw new InvalidDataException(
                $"{archived.Backend.DisplayPath}::{archived.Entry.FullName}: entry size {archived.Entry.Size} exceeds the 2 GB per-entry limit.");
        }

        var snapshot = AudioSourceInput.PrepareSnapshot(bankSource, Array.MaxLength, cancellationToken);
        AudioConvertResult? result = null;
        Exception? failure = null;
        try
        {
            result = ExtractCapturedBank(snapshot.Stream, bankFormat, sheets, stem, outputDir, sampleRate,
                cancellationToken, members);
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }
        catch (Exception error)
        {
            failure = error;
            throw;
        }
        finally
        {
            AudioSourceInput.RetireSnapshot(snapshot, failure, result);
        }
    }

    /// <summary>Consumes every original sheet before interpreting the retained bank or creating any output.</summary>
    /// <param name="bank">One completed caller-retained capture, positioned again before every bank writer.</param>
    /// <param name="bankFormat">The original VAB or KAT interpretation.</param>
    /// <param name="sheets">Original-order borrowed sheet bindings, each opened and retired at most once.</param>
    /// <param name="stem">The complete-batch planned parent stem.</param>
    /// <param name="outputDir">Caller-owned publication root.</param>
    /// <param name="sampleRate">Only the raw VAB fallback's effective rate.</param>
    /// <param name="cancellationToken">The original request token, including sheet and writer boundaries.</param>
    /// <param name="members">The captured selection, which must match the resolved bank identities.</param>
    /// <returns>The true-sheet batch result or the original raw-bank result once.</returns>
    private static AudioConvertResult ExtractCapturedBank(Stream bank, string bankFormat,
        IEnumerable<(string FileName, string RelativePath, AssetSource Source)> sheets, string stem,
        string outputDir, int sampleRate, CancellationToken cancellationToken,
        IReadOnlySet<VabMemberIdentity>? members)
    {
        var parsed = new List<(string FileName, string RelativePath, List<SfxCue> Cues)>();
        foreach (var sheet in sheets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var cues = AudioSourceInput.ExecuteReadable<List<SfxCue>?>(sheet.Source, input =>
                    SfxCueResolver.TryParseCues(input, SfxCueLayout.LittleEndian, out var rows, out _) ? rows : null,
                    cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (cues is not null)
                {
                    parsed.Add((sheet.FileName, sheet.RelativePath, cues));
                }
            }
            catch (Exception error)
            {
                // Classify through a temporary envelope: the original failure still receives enclosing snapshot
                // markers before its caller performs the completed-failure lookup and caches that full owner.
                if (error is OperationCanceledException ||
                    AudioSourceInput.GetRetirement(new AggregateException(error)) is not null)
                {
                    throw;
                }
                cancellationToken.ThrowIfCancellationRequested();
                // Preserve unreadable-sheet compatibility after its original cursor has actually retired.
            }
        }
        cancellationToken.ThrowIfCancellationRequested();

        var resolved = new List<(string FileName, string RelativePath, SfxExtractionPlan Plan)>();
        if (parsed.Count > 0)
        {
            var metadata = ReadBankMetadata(bank, bankFormat, cancellationToken);
            foreach (var sheet in parsed)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var mappings = SfxCueResolver.CreateCueMappings(sheet.Cues, metadata);
                if (mappings.Count > 0 && mappings.All(static mapping => mapping.Cue is not null))
                {
                    resolved.Add((sheet.FileName, sheet.RelativePath, new SfxExtractionPlan(metadata, mappings)));
                }
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (members is not null && resolved.Count > 0)
        {
            var matched = new HashSet<VabMemberIdentity>();
            for (var index = 0; index < resolved.Count; index++)
            {
                var sheet = resolved[index];
                var mappings = sheet.Plan.Mappings.Where(mapping =>
                {
                    var member = new VabMemberIdentity(mapping.BankSample.ExternalIndex, sheet.RelativePath,
                        mapping.CueIndex);
                    if (!members.Contains(member))
                    {
                        return false;
                    }

                    matched.Add(member);
                    return true;
                }).ToArray();
                resolved[index] = (sheet.FileName, sheet.RelativePath, sheet.Plan with { Mappings = mappings });
            }

            if (members.Count == 0 || !members.SetEquals(matched))
            {
                return new AudioConvertResult { ErrorMessage = "The selected VAB cues do not match this bank" };
            }
        }

        if (SfxCueSheetBatchExporter.TryExtractResolvedToWav(resolved, stem, bank, outputDir,
                out var cueResult, cancellationToken))
        {
            if (members is not null && cueResult.SamplesWritten != members.Count)
            {
                return new AudioConvertResult
                {
                    SamplesWritten = cueResult.SamplesWritten,
                    ErrorMessage = $"{cueResult.SamplesWritten} of {members.Count} selected VAB cues were written."
                };
            }

            return cueResult;
        }

        bank.Position = 0;
        return bankFormat == "VAB"
            ? VabExtractor.ExtractPreparedToWav(bank, stem, outputDir, sampleRate, cancellationToken, members)
            : KatExtractor.ExtractPreparedToWav(bank, stem, outputDir, cancellationToken);
    }

    /// <summary>Adapts one existing bounded bank writer to the byte exporter's ordinary null-on-writer-error policy.</summary>
    /// <param name="bank">The borrowed stable complete bank capture; it remains open after decoding.</param>
    /// <param name="bankFormat">The original VAB or KAT discriminator.</param>
    /// <param name="mapping">The original cue index, authored bank sample and effective VAB rate.</param>
    /// <param name="stem">The existing temporary-output basename.</param>
    /// <param name="outputDir">The invocation-owned scratch directory, never the final caller directory.</param>
    /// <param name="cancellationToken">Cancels bounded decoding before the per-cue exporter publishes output.</param>
    /// <returns>The completely written temporary WAV, or null for the existing ordinary sample-writer failure.</returns>
    internal static string? ExtractCapturedSampleToWav(Stream bank, string bankFormat, SfxCueMapping mapping,
        string stem, string outputDir, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            bank.Position = 0;
            return bankFormat switch
            {
                "VAB" => VabExtractor.ExtractSingleToWavFromStream(bank, stem, mapping.BankSample.ExternalIndex,
                    outputDir, mapping.EffectiveSampleRate, cancellationToken),
                "KAT" => KatExtractor.ExtractSingleFromStream(bank, stem, mapping.BankSample.ExternalIndex,
                    outputDir, cancellationToken),
                _ => null
            };
        }
        catch (Exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    /// <summary>Captures the complete bank before applying the existing cue-preview failure policy.</summary>
    /// <param name="sfxSource">The borrowed original cue-sheet occurrence.</param>
    /// <param name="stem">The existing selected-sample output basename.</param>
    /// <param name="cueIndex">The original cue identity, including bank indices under full-bank fallback.</param>
    /// <param name="bankSource">The borrowed explicit bank occurrence, opened once.</param>
    /// <param name="bankFormat">The existing VAB or KAT discriminator.</param>
    /// <param name="outputDir">The caller's preview destination.</param>
    /// <param name="cancellationToken">Cancels preparation, parsing and existing writers.</param>
    /// <returns>The unchanged selected path or null for ordinary post-capture cue/decoder failures.</returns>
    /// <exception cref="ArgumentNullException">Either explicit source is null.</exception>
    /// <exception cref="IOException">Original bank input or retained input retirement fails.</exception>
    /// <exception cref="NotSupportedException">The bank exceeds the former array input limit.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled.</exception>
    internal static string? ExtractSingleToWav(AssetSource sfxSource, string stem, int cueIndex,
        AssetSource bankSource, string bankFormat, string outputDir, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sfxSource);
        ArgumentNullException.ThrowIfNull(bankSource);
        cancellationToken.ThrowIfCancellationRequested();
        if (bankSource is ArchiveAssetSource { Entry.Size: > int.MaxValue } archived)
        {
            throw new InvalidDataException(
                $"{archived.Backend.DisplayPath}::{archived.Entry.FullName}: entry size {archived.Entry.Size} exceeds the 2 GB per-entry limit.");
        }

        var snapshot = AudioSourceInput.PrepareSnapshot(bankSource, Array.MaxLength, cancellationToken);
        string? result = null;
        Exception? failure = null;
        try
        {
            result = ExtractCaptured(sfxSource, snapshot.Stream, stem, cueIndex, bankFormat, outputDir,
                cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (Exception error)
        {
            failure = error;
        }
        finally
        {
            AudioSourceInput.RetireSnapshot(snapshot, failure, result);
        }

        if (failure is not null)
        {
            // Retirement lookup is last: snapshot cleanup can append additional prerequisites to this failure.
            if (failure is OperationCanceledException || AudioSourceInput.GetRetirement(failure) is not null)
            {
                ExceptionDispatchInfo.Capture(failure).Throw();
            }

            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    /// <summary>Parses the complete original cue sheet and decodes the freshly resolved sample from the retained bank.</summary>
    /// <param name="sfxSource">The explicit sheet; only its independently opened cursor is owned here.</param>
    /// <param name="bank">The borrowed captured bank, retained through output completion.</param>
    /// <param name="stem">The existing output basename.</param>
    /// <param name="cueIndex">The requested original occurrence.</param>
    /// <param name="bankFormat">The explicit bank discriminator.</param>
    /// <param name="outputDir">The caller's preview destination.</param>
    /// <param name="cancellationToken">The original request token.</param>
    /// <returns>The existing selected WAV path or null for an unsupported, unreadable or unresolved cue.</returns>
    /// <exception cref="OperationCanceledException">The request is canceled.</exception>
    /// <exception cref="IOException">Cue reading, metadata, output or owned-input retirement fails.</exception>
    private static string? ExtractCaptured(AssetSource sfxSource, Stream bank, string stem, int cueIndex,
        string bankFormat, string outputDir, CancellationToken cancellationToken)
    {
        var cues = AudioSourceInput.Execute<List<SfxCue>?>(sfxSource, input =>
            SfxCueResolver.TryParseCues(input, SfxCueLayout.LittleEndian, out var rows, out _) ? rows : null,
            Array.MaxLength, cancellationToken);
        if (cues is null)
        {
            return null;
        }

        var metadata = ReadBankMetadata(bank, bankFormat, cancellationToken);
        var mapping = SfxCueResolver.CreateCueMappings(cues, metadata)
            .FirstOrDefault(candidate => candidate.CueIndex == cueIndex);
        if (mapping is null)
        {
            return null;
        }

        bank.Position = 0;
        return bankFormat switch
        {
            "VAB" => VabExtractor.ExtractSingleToWavFromStream(bank, stem, mapping.BankSample.ExternalIndex,
                outputDir, mapping.EffectiveSampleRate, cancellationToken),
            "KAT" => KatExtractor.ExtractSingleFromStream(bank, stem, mapping.BankSample.ExternalIndex,
                outputDir, cancellationToken),
            _ => null
        };
    }

    /// <summary>Reuses existing metadata readers and the bounded VAB tone prefix for local cue resolution only.</summary>
    /// <param name="bank">The borrowed stable bank capture.</param>
    /// <param name="bankFormat">The existing bank discriminator.</param>
    /// <param name="cancellationToken">Cancels metadata traversal and the boundary after the bounded prefix read.</param>
    /// <returns>A metadata-only cue descriptor; it never supplies encoded input to the byte-array exporter.</returns>
    /// <exception cref="IOException">The captured metadata cannot be read.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled.</exception>
    private static SfxBankSource ReadBankMetadata(Stream bank, string bankFormat, CancellationToken cancellationToken)
    {
        bank.Position = 0;
        if (bankFormat == "VAB")
        {
            var samples = VabExtractor.EnumerateSamplesFromStream(bank, cancellationToken)
                .Select(static sample => new SfxBankSample(sample.Index, sample.DataSize, sample.SampleRate,
                    1, "SPU-ADPCM")).ToList();
            bank.Position = 0;
            var prefix = SfxCueResolver.ReadVabCueMetadataPrefix(bank);
            cancellationToken.ThrowIfCancellationRequested();
            return new SfxBankSource("", bankFormat, samples, prefix);
        }

        var katSamples = bankFormat == "KAT"
            ? KatExtractor.EnumerateSamplesFromStream(bank, cancellationToken)
                .Select(static sample => new SfxBankSample(sample.Index, sample.DataSize, sample.SampleRate,
                    sample.Channels, sample.Encoding)).ToList()
            : [];
        return new SfxBankSource("", bankFormat, katSamples);
    }
}
