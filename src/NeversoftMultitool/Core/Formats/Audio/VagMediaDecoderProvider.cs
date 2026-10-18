using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Admits prepared VAGp content to the existing managed SPU kernel after Windows and optional FFmpeg decline.</summary>
/// <remarks>The chain retains prepared-file and source leases. Each admitted decoder owns only its independent read handle.</remarks>
internal sealed class VagMediaDecoderProvider : IMediaDecoderProvider
{
    /// <summary>The stable managed codec identity, independent of filenames and localized labels.</summary>
    public string Id => "neversoft-vagp";

    /// <summary>Admits only original headered bytes without extension guesses or complete PCM/WAV preparation.</summary>
    /// <param name="input">The immutable prepared file borrowed from the Shared owning provider chain.</param>
    /// <param name="cancellationToken">Cancels opening and admission while all synchronous work drains before return.</param>
    /// <returns>An owned decoder, or null only after unsupported input has fully retired.</returns>
    /// <exception cref="InvalidDataException">A parsed header declares an incomplete payload.</exception>
    /// <exception cref="IOException">Original input or retirement fails.</exception>
    /// <exception cref="OperationCanceledException">The original request was canceled.</exception>
    /// <remarks>A failed partial close remains attached under PartialDecoderDataKey; it never becomes a clean provider decline.</remarks>
    public async ValueTask<IDecodedMediaDecoder?> TryOpenAsync(MediaDecoderInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        cancellationToken.ThrowIfCancellationRequested();
        VagDecodedMediaDecoder? decoder = null;
        try
        {
            decoder = await Task.Run(() => Open(input.PreparedPath, cancellationToken), cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return decoder;
        }
        catch (Exception failure)
        {
            if (decoder is not null)
            {
                try
                {
                    await decoder.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception cleanup)
                {
                    failure.Data[IMediaDecoderProvider.PartialDecoderDataKey] = decoder;
                    failure.Data["VagMediaDecoderProvider.CleanupFailure"] = cleanup;
                }
            }
            throw;
        }
    }

    /// <summary>Transfers one protected input handle on constructor entry and declines only after successful unsupported cleanup.</summary>
    /// <param name="path">The chain-owned immutable prepared file, without an extension admission rule.</param>
    /// <param name="cancellationToken">Cancels opening and bounded header reads.</param>
    /// <returns>The managed decoder, or null for a fully retired unsupported profile.</returns>
    /// <exception cref="Exception">Source, recognized corruption, cancellation and retained retirement errors propagate unchanged.</exception>
    private static VagDecodedMediaDecoder? Open(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.RandomAccess);
        try
        {
            return new VagDecodedMediaDecoder(stream, cancellationToken: cancellationToken);
        }
        catch (NotSupportedException failure) when (failure.Data[IMediaDecoderProvider.PartialDecoderDataKey] is null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }
}
