using System.Buffers.Binary;
using System.Runtime.ExceptionServices;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Video;

/// <summary>Recognizes original STR bytes and lends an independently owned codec cursor to shared playback.</summary>
/// <remarks>The caller retains the prepared file and its source lease; the returned decoder owns only its read handle.</remarks>
internal sealed class StrMediaDecoderProvider : IMediaDecoderProvider
{
    private readonly Func<string, Stream> _open;

    /// <summary>Opens one independent protected input handle for every playback or analysis decoder.</summary>
    internal StrMediaDecoderProvider() : this(static path =>
        new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.RandomAccess)) { }

    /// <summary>Retains an input opener for deterministic admission-failure and retirement checks.</summary>
    /// <param name="open">Creates the independently owned readable, seekable input cursor.</param>
    internal StrMediaDecoderProvider(Func<string, Stream> open)
    {
        ArgumentNullException.ThrowIfNull(open);
        _open = open;
    }

    /// <summary>The invariant registration identity, independent of filenames and localized labels.</summary>
    public string Id => "neversoft-str";

    /// <summary>Opens standard or RIFF/CDXA STR by content while retaining recognized corruption as an error.</summary>
    /// <param name="input">An immutable caller-retained prepared file and its original source context.</param>
    /// <param name="cancellationToken">Cancels opening/scanning and waits for synchronous codec work to drain.</param>
    /// <returns>An owned decoder, or null only when the byte probe does not recognize STR video.</returns>
    public async ValueTask<IDecodedMediaDecoder?> TryOpenAsync(MediaDecoderInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        cancellationToken.ThrowIfCancellationRequested();
        var decoder = await Task.Run(() => OpenAsync(input.PreparedPath, cancellationToken), cancellationToken).ConfigureAwait(false);
        if (cancellationToken.IsCancellationRequested)
        {
            var failure = new OperationCanceledException(cancellationToken);
            if (decoder is not null)
            {
                try
                {
                    await decoder.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception cleanup)
                {
                    failure.Data[IMediaDecoderProvider.PartialDecoderDataKey] = decoder;
                    failure.Data["StrMediaDecoderProvider.CleanupFailure"] = cleanup;
                }
            }
            throw failure;
        }
        return decoder;
    }

    /// <summary>Transfers one protected file handle to the decoder only after complete successful admission.</summary>
    /// <param name="path">The existing immutable prepared file.</param>
    /// <param name="cancellationToken">Cancels probing and codec preparation.</param>
    /// <returns>The decoder, or null for unrecognized content.</returns>
    private async Task<StrDecodedMediaDecoder?> OpenAsync(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var input = _open(path);
        StrDecodedMediaDecoder? decoder = null;
        Exception? failure = null;
        try
        {
            if (Recognizes(input, cancellationToken))
            {
                var legacyProbe = new StrStreamReader(input, posterProfile: false, cancellationToken);
                if (!legacyProbe.IsStrFile(cancellationToken))
                {
                    throw new InvalidDataException("Recognized STR input has an incomplete or invalid sector layout.");
                }
                decoder = new StrDecodedMediaDecoder(input, cancellationToken: cancellationToken);
            }
        }
        catch (Exception error)
        {
            failure = error;
        }
        if (decoder is null)
        {
            var inputOwner = new MediaInputOwner(input);
            try
            {
                await inputOwner.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception cleanup)
            {
                if (failure is null)
                {
                    failure = cleanup;
                }
                else
                {
                    failure.Data["StrMediaDecoderProvider.CleanupFailure"] = cleanup;
                }
                failure.Data[IMediaDecoderProvider.PartialDecoderDataKey] = inputOwner;
            }
        }
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
        return decoder;
    }

    /// <summary>Looks for the established video marker without treating an incomplete recognized layout as unrelated data.</summary>
    /// <param name="input">The borrowed prepared file.</param>
    /// <param name="cancellationToken">Cancels the bounded prefix reads.</param>
    /// <returns>Whether a video marker occurs in the first sixteen raw or CDXA sectors.</returns>
    private static bool Recognizes(Stream input, CancellationToken cancellationToken)
    {
        Span<byte> header = stackalloc byte[StrSectorReader.HeaderBytes];
        if (input.Length < 12)
        {
            return false;
        }
        input.ReadExactly(header[..12]);
        cancellationToken.ThrowIfCancellationRequested();
        if (header[..4].SequenceEqual("AFS\0"u8))
        {
            return false;
        }
        var cdxa = header[..4].SequenceEqual("RIFF"u8) && header.Slice(8, 4).SequenceEqual("CDXA"u8);
        var origin = cdxa ? 60 : 0;
        var stride = cdxa ? 2352 : StrSectorReader.SectorBytes;
        for (var sector = 0; sector < 16; sector++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var offset = origin + sector * stride;
            if (offset > input.Length - 12)
            {
                break;
            }
            input.Position = offset;
            input.ReadExactly(header[..12]);
            cancellationToken.ThrowIfCancellationRequested();
            if ((header[2] & 0x04) == 0 && BinaryPrimitives.ReadUInt32LittleEndian(header[8..]) == 0x80010160)
            {
                return true;
            }
        }
        return false;
    }
}
