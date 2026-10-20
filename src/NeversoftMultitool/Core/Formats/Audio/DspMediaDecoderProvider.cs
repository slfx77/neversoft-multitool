using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Audio;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Supplies managed DSP PCM after Windows and optional FFmpeg decline the retained original encoded file.</summary>
internal sealed class DspMediaDecoderProvider : IMediaDecoderProvider
{
    private readonly Func<string, Stream> _open;

    /// <summary>Uses an independent protected file handle for every playback or analysis decoder.</summary>
    internal DspMediaDecoderProvider() : this(static path =>
        new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.RandomAccess)) { }

    /// <summary>Retains a caller-supplied input opener for deterministic source-fault and retirement checks.</summary>
    internal DspMediaDecoderProvider(Func<string, Stream> open)
    {
        ArgumentNullException.ThrowIfNull(open);
        _open = open;
    }

    /// <summary>The invariant implemented codec identity, independent of the original filename.</summary>
    public string Id => "neversoft-dsp-adpcm";

    /// <summary>Fully validates content, then transfers the PCM source to the existing Shared timing/track owner.</summary>
    public async ValueTask<IDecodedMediaDecoder?> TryOpenAsync(MediaDecoderInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        cancellationToken.ThrowIfCancellationRequested();
        DspAudioSource? source = null;
        PcmDecodedMediaDecoder? decoder = null;
        try
        {
            source = await Task.Run(() => new DspAudioSource(_open(input.PreparedPath),
                cancellationToken: cancellationToken), cancellationToken).ConfigureAwait(false);
            decoder = new PcmDecodedMediaDecoder(source, "audio:dsp:0", "nintendo-dsp-adpcm");
            cancellationToken.ThrowIfCancellationRequested();
            return decoder;
        }
        catch (Exception failure)
        {
            IAsyncDisposable? owner = (IAsyncDisposable?)decoder ?? source;
            if (owner is not null)
            {
                try { await owner.DisposeAsync().ConfigureAwait(false); }
                catch (Exception cleanup)
                {
                    failure.Data[IMediaDecoderProvider.PartialDecoderDataKey] = owner;
                    failure.Data["DspMediaDecoderProvider.CleanupFailure"] = cleanup;
                }
            }
            if (DspAudioSource.IsUnrecognizedInput(failure) && failure.Data[IMediaDecoderProvider.PartialDecoderDataKey] is null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return null;
            }
            throw;
        }
    }
}
