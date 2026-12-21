using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool;

/// <summary>Keeps GUI-only bank dispatch and item-failure policy outside Shared's ordered job machinery.</summary>
internal sealed class AudioConverterTabConversionOperation :
    IExecutableOperation<AudioConverterTabConversionInput, AudioConvertResult>
{
    /// <summary>Preflights the first item, then returns one decoder result before Shared checks cancellation.</summary>
    /// <param name="request">The original parent, complete options and output ordinal.</param>
    /// <param name="cancellationToken">The token owned by Shared for this exact admitted job.</param>
    /// <returns>A normal decoder result or an ordinary failed item; own-job cancellation propagates.</returns>
    /// <remarks>Failed input owners transfer to the captured batch before errors or cancellation are normalized.</remarks>
    public async Task<AudioConvertResult> ExecuteAsync(AudioConverterTabConversionInput request,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await Task.Run(() =>
            {
                if (request.Index == 0)
                {
                    Preflight(request.Batch, cancellationToken);
                }
                cancellationToken.ThrowIfCancellationRequested();
                request.Starting();
                try
                {
                    return AudioConverterTabOperations.ConvertFile(request.Entry, request.Batch.OutputDir,
                        request.Batch.VabSampleRate, request.Batch.OutputStems[request.Index],
                        request.Batch.MidiOptions, vabMembers: request.Batch.VabMembers.GetValueOrDefault(request.Index),
                        cancellationToken: cancellationToken);
                }
                catch (Exception error)
                {
                    request.Batch.CaptureInputFailure(error);
                    if (error is OperationCanceledException && cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    // A foreign-token cancellation was historically an ordinary failed row.
                    return new AudioConvertResult { ErrorMessage = error.Message };
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException error) when (cancellationToken.IsCancellationRequested)
        {
            request.Batch.CaptureInputFailure(error);
            // Legacy decoders may throw an unqualified OCE. Shared identifies cancellation by
            // its exact token, while this adapter preserves the GUI's own-token-state policy.
            throw new OperationCanceledException(cancellationToken);
        }
    }

    /// <summary>Protects source files required by the batch before any converter can write.</summary>
    /// <param name="batch">The original captured rows, naming plan and backend options.</param>
    /// <param name="token">The admitted Shared job's cancellation token.</param>
    private static void Preflight(AudioConverterTabConversionBatch batch, CancellationToken token)
    {
        var midiOutputs = batch.Entries.Select((entry, index) => (entry, index))
            .Where(item => item.entry.AudioFormat == "MIDI")
            .SelectMany(item => new[]
            {
                Path.Combine(batch.OutputDir, batch.OutputStems[item.index] + ".wav"),
                Path.Combine(batch.OutputDir, batch.OutputStems[item.index] + ".json")
            }).ToArray();
        if (midiOutputs.Length > 0)
        {
            MidiAudio.Preflight(batch.SourceCatalog.Select(entry => entry.Source), midiOutputs, batch.MidiOptions, token);
        }
        var smafOutputs = batch.Entries.Select((entry, index) => (entry, index))
            .Where(item => item.entry.AudioFormat == "SMAF")
            .SelectMany(item => new[]
            {
                Path.Combine(batch.OutputDir, batch.OutputStems[item.index] + ".wav"),
                Path.Combine(batch.OutputDir, batch.OutputStems[item.index] + ".json")
            }).ToArray();
        if (smafOutputs.Length > 0)
        {
            SmafAudio.Preflight(batch.SourceCatalog.Select(entry => entry.Source), smafOutputs, token);
        }
        NokiaOtaOutputProtection.Preflight(batch.SourceCatalog.Select(entry => entry.Source),
            batch.Entries.Select((entry, index) => (entry, index))
                .Where(item => item.entry.AudioFormat == "OTA")
                .Select(item => Path.Combine(batch.OutputDir, batch.OutputStems[item.index] + ".wav")), token);

        var nintendoSources = batch.SourceCatalog.Select(static row => row.Source).OfType<NintendoSfxSampleSource>()
            .DistinctBy(static source => source.BankPath, StringComparer.OrdinalIgnoreCase)
            .SelectMany(static source => source.ProtectedPaths).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (nintendoSources.Length == 0)
        {
            return;
        }

        // Only existing output files can alias the physical bank or its companion files.
        var outputs = batch.OutputStems.Select(stem => Path.Combine(batch.OutputDir, stem + ".wav"))
            .Concat(midiOutputs).Concat(smafOutputs).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var output in outputs)
        {
            token.ThrowIfCancellationRequested();
            if (File.Exists(output))
            {
                TransactionalOutputFile.RejectSourceAliases(output, nintendoSources, token);
            }
        }
    }
}
