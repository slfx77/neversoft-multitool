// SPDX-License-Identifier: 0BSD

using System.Runtime.ExceptionServices;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Resolves one explicit cue against a single retained bank capture and existing stream writers.</summary>
internal static class SfxSourceExtractor
{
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
    /// <returns>A local metadata-only descriptor, never passed to byte-array export or retained beyond cue mapping.</returns>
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
