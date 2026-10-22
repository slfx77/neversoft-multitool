// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.BinaryIO;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Audio;
using XboxImaAdpcm = NeversoftMultitool.Core.Formats.Audio.XboxImaAdpcm;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Admits legacy Neversoft Xbox RIFF ranges after Windows and optional FFmpeg decline.</summary>
/// <remarks>The existing NMT reader owns RIFF-size tolerance and actual data clamping. Shared owns block
/// decoding, seeks, timing and retirement. Opening reads headers only; block headers validate lazily on read.
/// Each decoder owns one independent prepared-file cursor. The chain retains the prepared input and source.</remarks>
internal sealed class XboxPcmMediaDecoderProvider : IMediaDecoderProvider
{
    internal const string CleanupFailureDataKey = "XboxPcmMediaDecoderProvider.CleanupFailure";
    private readonly Func<string, Stream> _open;

    /// <summary>Opens one independent protected prepared-file handle per decoder.</summary>
    internal XboxPcmMediaDecoderProvider() : this(static path => new FileStream(path, FileMode.Open,
        FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous | FileOptions.RandomAccess)) { }

    /// <summary>Retains an opener for deterministic input-fault and ownership checks.</summary>
    internal XboxPcmMediaDecoderProvider(Func<string, Stream> open)
    {
        ArgumentNullException.ThrowIfNull(open);
        _open = open;
    }

    /// <inheritdoc />
    public string Id => "neversoft-xbox-ima-adpcm";

    /// <summary>Admits original Xbox bytes without filename guesses or complete PCM/WAV preparation.</summary>
    /// <param name="input">The immutable prepared file retained by the caller's owning chain.</param>
    /// <param name="cancellationToken">Cancels opening, bounded header reads and final ownership transfer.</param>
    /// <returns>An owned Shared PCM decoder, or null after unsupported input has fully retired.</returns>
    /// <exception cref="InvalidDataException">Recognized RIFF layout or Xbox block geometry is malformed.</exception>
    /// <exception cref="IOException">Original input or cleanup fails, including NMT's retained int extent limit.</exception>
    /// <exception cref="OperationCanceledException">Opening was canceled with the original request token.</exception>
    /// <remarks>Source NotSupportedException is an operational failure, never a codec-decline signal.
    /// Failed cleanup retains the exact current stream/source/decoder under PartialDecoderDataKey.</remarks>
    public async ValueTask<IDecodedMediaDecoder?> TryOpenAsync(MediaDecoderInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        cancellationToken.ThrowIfCancellationRequested();
        IAsyncDisposable? owner = null;
        try
        {
            var stream = await Task.Run(() => _open(input.PreparedPath), cancellationToken).ConfigureAwait(false);
            owner = stream;
            ArgumentNullException.ThrowIfNull(stream);
            cancellationToken.ThrowIfCancellationRequested();
            var metadata = await Task.Run(() => Inspect(stream, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
            if (metadata is not { } info)
            {
                // Detach before the close attempt: a failed decline close must not be retried by this catch.
                var declined = stream;
                owner = null;
                await RetireDeclinedAsync(declined).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                return null;
            }
            owner = new XboxImaAdpcmAudioSource(stream, info.DataOffset, info.DataLength,
                info.Channels, info.SampleRate);
            var decoder = new PcmDecodedMediaDecoder((XboxImaAdpcmAudioSource)owner,
                "audio:xbox:0", "adpcm-ima-xbox");
            owner = decoder;
            cancellationToken.ThrowIfCancellationRequested();
            return decoder;
        }
        catch (Exception failure)
        {
            if (owner is not null)
            {
                try { await owner.DisposeAsync().ConfigureAwait(false); }
                catch (Exception cleanup)
                {
                    failure.Data[IMediaDecoderProvider.PartialDecoderDataKey] = owner;
                    failure.Data[CleanupFailureDataKey] = cleanup;
                }
            }
            throw;
        }
    }

    /// <summary>Uses the existing NMT chunk walker and the converter's ordered legacy geometry admission.</summary>
    /// <param name="stream">Provider-owned independent readable seekable prepared cursor.</param>
    /// <param name="cancellationToken">Checked around bounded reads and legacy metadata admission.</param>
    /// <returns>Admitted Xbox metadata, or null for unrecognized bytes or another readable WAVE codec.</returns>
    private static RiffWaveInfo? Inspect(Stream stream, CancellationToken cancellationToken)
    {
        if (!stream.CanRead || !stream.CanSeek)
        {
            throw new ArgumentException("Xbox playback requires an independent readable seekable cursor.", nameof(stream));
        }
        if (!HasRiffWaveHeader(stream, cancellationToken))
        {
            return null;
        }
        if (!RiffWaveReader.TryRead(stream, out var info, cancellationToken))
        {
            throw new InvalidDataException("The recognized RIFF/WAVE input has malformed fmt/data layout.");
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (info.FormatTag != XboxImaAdpcm.FormatTag)
        {
            return null;
        }
        if (info.Channels is not (1 or 2))
        {
            throw new InvalidDataException($"Unsupported channel count {info.Channels}");
        }
        var expectedAlign = XboxImaAdpcm.BlockAlignPerChannel * info.Channels;
        if (info.BlockAlign != expectedAlign)
        {
            throw new InvalidDataException($"Unexpected nBlockAlign {info.BlockAlign} (expected {expectedAlign})");
        }
        if (info.SampleRate <= 0)
        {
            throw new InvalidDataException($"Invalid sample rate {info.SampleRate}");
        }
        if (info.DataLength - info.DataLength % info.BlockAlign <= 0)
        {
            throw new InvalidDataException("No complete ADPCM blocks");
        }
        // BitsPerSample, SamplesPerBlock and AvgBytesPerSec remain informational, as in XboxPcmDecoder.
        return info;
    }

    /// <summary>Reads only a twelve-byte magic prefix and reuses the existing NMT RIFF/WAVE signature test.</summary>
    /// <param name="stream">The independent input; the legacy walker subsequently seeks to its own absolute headers.</param>
    /// <param name="cancellationToken">Checked before and after every short read.</param>
    /// <returns>Whether actual bytes identify a complete RIFF/WAVE prefix.</returns>
    private static bool HasRiffWaveHeader(Stream stream, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        stream.Position = 0;
        Span<byte> header = stackalloc byte[12];
        var filled = 0;
        while (filled < header.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = stream.Read(header[filled..]);
            cancellationToken.ThrowIfCancellationRequested();
            if (read == 0)
            {
                return false;
            }
            filled += read;
        }
        return RiffWaveReader.IsRiffWave(header);
    }

    /// <summary>Closes an unsupported cursor once and retains it if closure fails before a clean decline.</summary>
    /// <param name="owner">The exact cursor detached from the provider's ordinary failure-cleanup path.</param>
    private static async ValueTask RetireDeclinedAsync(Stream owner)
    {
        try { await owner.DisposeAsync().ConfigureAwait(false); }
        catch (Exception failure)
        {
            failure.Data[IMediaDecoderProvider.PartialDecoderDataKey] = owner;
            throw;
        }
    }
}
