using System.Buffers.Binary;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Core.Formats.Video;

/// <summary>Preserves the unused raw-XA scratch WAV for malformed STR subheaders with fixed decoder buffers.</summary>
internal static class StrRawAudioFallback
{
    /// <summary>Reads the complete borrowed audio first, then streams the original raw interpretation into owned scratch.</summary>
    /// <param name="reader">The conversion reader whose video cursor and input ownership remain unchanged.</param>
    /// <param name="sectorCount">The complete audio-sector count from the existing header census.</param>
    /// <param name="path">The original flat scratch WAV destination, never selected for muxing.</param>
    /// <param name="cancellationToken">Cancels bounded reads, group decoding, output and publication.</param>
    /// <exception cref="IOException">Original audio cannot be read or changes after its header census.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled with its original token.</exception>
    /// <remarks>Ordinary codec/output failures retain the existing video-only result. A preflight preserves the
    /// original read-before-output error order; aligned input is read twice without retaining its complete bytes.
    /// Interrupted staged output cannot replace an existing scratch file. The synchronous file writer is closed
    /// before publication or cleanup; this path introduces no asynchronous writer or decoder work.</remarks>
    internal static void Prepare(StrStreamReader reader, long sectorCount, string path,
        CancellationToken cancellationToken)
    {
        long visited = 0;
        reader.VisitAudioSectors(_ => visited++, cancellationToken: cancellationToken);
        if (visited != sectorCount)
        {
            throw new IOException("STR audio changed after its header census.");
        }

        var length = checked(sectorCount * XaDecoder.SectorSize);
        if (length < XaDecoder.SoundGroupSize || length % XaDecoder.SoundGroupSize != 0)
        {
            return;
        }

        var sampleCount = checked(length / XaDecoder.SoundGroupSize * XaDecoder.SamplesPerSoundGroup);
        if (sampleCount > Array.MaxLength / sizeof(short))
        {
            // Preserve the byte writer's PCM payload cap before creating its output.
            return;
        }

        Exception? sourceFailure = null;
        try
        {
            TransactionalOutputFile.WriteTransactionally(path, [], stage =>
            {
                // Match STR's synchronous scratch lifecycle: no pending writer can outlive this callback.
                using var output = File.Create(stage);
                WavWriter.WritePcm16Header(output, 37800, 2, sampleCount / 2);
                WriteGroups(reader, sectorCount, output,
                    failure => sourceFailure = failure, cancellationToken);
            }, cancellationToken);
        }
        catch (Exception failure) when (!cancellationToken.IsCancellationRequested
                                        && !ReferenceEquals(failure, sourceFailure))
        {
            // Like the original byte decoder, an ordinary codec or output failure supplies no muxed audio.
        }
    }

    /// <summary>Carries complete 128-byte raw groups across sector headers, payloads and padding with one stereo history.</summary>
    /// <param name="reader">The borrowed reader supplying complete normalized audio sectors in original order.</param>
    /// <param name="sectorCount">The admitted sector count used to detect a changed source.</param>
    /// <param name="output">The borrowed staged PCM16 stream, immediately after its WAV header.</param>
    /// <param name="onSourceFailure">Retains the original source exception outside codec/output normalization.</param>
    /// <param name="cancellationToken">Cancels source access and each bounded decode/write.</param>
    /// <exception cref="Exception">Source, decoder, cancellation or output fails; the caller retires its stage.</exception>
    private static void WriteGroups(StrStreamReader reader, long sectorCount, Stream output,
        Action<Exception> onSourceFailure, CancellationToken cancellationToken)
    {
        var group = new byte[XaDecoder.SoundGroupSize];
        var pcm = new byte[XaDecoder.SamplesPerSoundGroup * sizeof(short)];
        var samples = new List<short>(XaDecoder.SamplesPerSoundGroup);
        var history = new double[2, 2];
        var filled = 0;
        long visited = 0;
        Exception? outputFailure = null;
        try
        {
            reader.VisitAudioSectors(sector =>
            {
                try
                {
                    var remaining = sector.Span;
                    while (!remaining.IsEmpty)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var count = Math.Min(group.Length - filled, remaining.Length);
                        remaining[..count].CopyTo(group.AsSpan(filled));
                        remaining = remaining[count..];
                        filled += count;
                        if (filled != group.Length)
                        {
                            continue;
                        }

                        samples.Clear();
                        XaDecoder.DecodeSoundGroup(group, 0, history, true, samples);
                        for (var index = 0; index < samples.Count; index++)
                        {
                            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(index * sizeof(short)), samples[index]);
                        }
                        cancellationToken.ThrowIfCancellationRequested();
                        output.Write(pcm.AsSpan(0, samples.Count * sizeof(short)));
                        filled = 0;
                    }
                    visited++;
                }
                catch (Exception failure)
                {
                    outputFailure = failure;
                    throw;
                }
            }, cancellationToken: cancellationToken);
            if (visited != sectorCount || filled != 0)
            {
                throw new IOException("STR audio changed while preparing raw scratch output.");
            }
        }
        catch (Exception failure) when (!ReferenceEquals(failure, outputFailure))
        {
            onSourceFailure(failure);
            throw;
        }
    }
}
