using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Opens prepared XA audio after native and earlier codec providers decline its original encoded bytes.</summary>
/// <remarks>A prepared or original .xa extension admits the legacy raw interpretation without claiming arbitrary aligned files.
/// Each open owns an independent read handle; prepared-file and source ownership stay with the Shared chain.</remarks>
internal sealed class XaMediaDecoderProvider : IMediaDecoderProvider
{
    /// <summary>The invariant application-codec registration identity.</summary>
    public string Id => "neversoft-xa";

    /// <summary>Admits a fixed prepared channel or raw XA stream without preparing complete PCM.</summary>
    /// <param name="input">The immutable prepared encoded file and unchanged original basename.</param>
    /// <param name="cancellationToken">Cancels opening and admission; decoder work drains before returning.</param>
    /// <returns>An independently owned decoder, or null for unrelated context or clean unsupported admission.</returns>
    /// <exception cref="InvalidDataException">Recognized sectored input is malformed and has no legacy raw fallback.</exception>
    /// <exception cref="IOException">Original file access or cleanup fails.</exception>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    /// <remarks>Any partially opened decoder whose cleanup fails remains attached under PartialDecoderDataKey.
    /// Such failures propagate instead of becoming provider declines or releasing the caller's prepared input.</remarks>
    public async ValueTask<IDecodedMediaDecoder?> TryOpenAsync(MediaDecoderInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        cancellationToken.ThrowIfCancellationRequested();
        if (!Path.GetExtension(input.PreparedPath).Equals(".xa", StringComparison.OrdinalIgnoreCase) &&
            !Path.GetExtension(input.OriginalFileName).Equals(".xa", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        XaDecodedMediaDecoder? decoder = null;
        try
        {
            decoder = await Task.Run(() => Open(input.PreparedPath, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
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
                    failure.Data["XaMediaDecoderProvider.CleanupFailure"] = cleanup;
                }
            }
            throw;
        }
    }

    /// <summary>Transfers the file handle on constructor entry and retains failed cleanup as a provider failure.</summary>
    /// <param name="path">The caller-owned immutable prepared path.</param>
    /// <param name="cancellationToken">Cancels opening and complete codec admission.</param>
    /// <returns>The owning decoder, or null only after unsupported input has fully retired.</returns>
    /// <exception cref="Exception">Source, malformed-input or retained cleanup failure propagates unchanged.</exception>
    private static XaDecodedMediaDecoder? Open(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096,
            FileOptions.RandomAccess);
        try
        {
            return new XaDecodedMediaDecoder(stream, cancellationToken: cancellationToken);
        }
        catch (NotSupportedException failure) when (failure.Data[IMediaDecoderProvider.PartialDecoderDataKey] is null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }
}
