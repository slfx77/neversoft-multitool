using System.Text.Json;
using NeversoftMultitool.Core.BinaryIO;
using Slfx77.Multitool.Core.IO;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Shared bounded SMAF audition for loose files and original archive entries.</summary>
internal static class SmafAudio
{
    public static bool IsCandidate(string path)
    {
        if (Path.GetExtension(path).ToLowerInvariant() is ".mmf" or ".smaf")
        {
            return true;
        }

        if (!MobileAudioFormatSupport.NeedsContentProbe(path))
        {
            return false;
        }

        try
        {
            using var input = File.OpenRead(path);
            Span<byte> magic = stackalloc byte[4];
            return input.ReadAtLeast(magic, 4, false) == 4 && SmafFile.HasMagic(magic);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static TransactionalOutputFile.PreparedSources Preflight(IEnumerable<AssetSource> sources,
        IEnumerable<string> destinations, CancellationToken token = default)
    {
        var originals =
            new HashSet<string>(OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal);
        foreach (var source in sources)
        {
            token.ThrowIfCancellationRequested();
            var path = source.FileSystemPath ?? (source as ArchiveAssetSource)?.Backend.ArchivePath;
            if (path != null)
            {
                originals.Add(Path.GetFullPath(path));
            }

            if (originals.Count > 16384)
            {
                throw new InvalidDataException("SMAF original inventory exceeds 16,384 files.");
            }
        }

        foreach (var directory in originals.Select(Path.GetDirectoryName).Distinct().ToArray())
        {
            if (directory == null || !Directory.Exists(directory))
            {
                continue;
            }

            foreach (var path in Directory.EnumerateFiles(directory))
            {
                token.ThrowIfCancellationRequested();
                originals.Add(path);
                if (originals.Count > 16384)
                {
                    throw new InvalidDataException("SMAF original inventory exceeds 16,384 files.");
                }
            }
        }

        if (originals.Sum(path => File.Exists(path) ? new FileInfo(path).Length : 0) > 512L * 1024 * 1024)
        {
            throw new InvalidDataException("SMAF original inventory exceeds 512 MiB.");
        }

        var prepared = TransactionalOutputFile.PrepareSources(originals, token);
        foreach (var path in destinations)
        {
            token.ThrowIfCancellationRequested();
            prepared.RejectAliases(path);
        }

        return prepared;
    }

    /// <summary>Renders the unchanged score into a bounded private PCM snapshot before publishing WAV and JSON.</summary>
    /// <param name="source">The borrowed original score; its caller retains source and archive ownership.</param>
    /// <param name="stem">The original validated output filename stem.</param>
    /// <param name="outputDirectory">The existing alias-protected destination directory.</param>
    /// <param name="token">Cancels existing parsing/rendering/publication and the bounded snapshot writes.</param>
    /// <returns>The existing conversion result after snapshot retirement; WAV publication still precedes JSON.</returns>
    /// <remarks>
    ///     The parser, synthesis, tails, PCM quantization, source protection and JSON schema are unchanged.
    ///     Shared retains generated PCM in a delete-on-close file rather than a complete in-memory soundtrack.
    ///     Encoded score, manifest and renderer allocations remain under their existing limits. Ordinary failures
    ///     retain the existing result policy; a failure with a retryable snapshot owner propagates unchanged so
    ///     the caller can retain AudioSourceInput.GetRetirement before releasing its source lease. Snapshot
    ///     retirement preserves an active failure and records an already completed result in its existing Data keys.
    /// </remarks>
    public static AudioConvertResult ConvertToWav(AssetSource source, string stem, string outputDirectory,
        CancellationToken token = default)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(stem) || stem is "." or ".." || stem.IndexOfAny(['/', '\\', ':']) >= 0 ||
                stem.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                throw new ArgumentException("Output stem must be a filename without path components.", nameof(stem));
            }

            if (source is ArchiveAssetSource { Entry.Size: > SmafFile.MaximumBytes })
            {
                throw new InvalidDataException("SMAF input exceeds one MiB.");
            }

            using var original = source.FileSystemPath is { } sourcePath ? File.OpenRead(sourcePath) : null;
            if (original?.Length > SmafFile.MaximumBytes)
            {
                throw new InvalidDataException("SMAF input exceeds one MiB.");
            }

            byte[] bytes;
            if (original != null)
            {
                bytes = new byte[checked((int)original.Length)];
                original.ReadExactly(bytes);
                if (original.ReadByte() != -1)
                {
                    throw new InvalidDataException("SMAF source changed while reading.");
                }
            }
            else
            {
                bytes = source.ReadBytes();
            }

            var file = SmafFile.Parse(bytes, token);
            var wavPath = Path.Combine(outputDirectory, stem + ".wav");
            var jsonPath = Path.Combine(outputDirectory, stem + ".json");
            var protection = Preflight([source], [wavPath, jsonPath], token);
            // The synchronous producer assigns metadata before Shared admits the completed snapshot.
            SmafPortableFmRenderer.Result render = null!;
            var maximumPcmBytes = new SmafPortableFmRenderer.Limits().MaximumOutputFrames * 2 * sizeof(short);
            var pcm = SeekableInputSnapshot.CreateGenerated((output, cancellationToken) =>
            {
                render = SmafPortableFmRenderer.Render(file, output, token: cancellationToken);
            }, maximumPcmBytes, token);
            Exception? failure = null;
            AudioConvertResult? conversionResult = null;
            try
            {
                var manifest = new SmafAudioManifest(1, source.DisplayName, file.Sha256, bytes, file, render,
                    SmafPortableFmRenderer.Policy, SmafPortableFmRenderer.AttackDurations,
                    SmafPortableFmRenderer.DecayDurations, SmafPortableFmRenderer.ReleaseDurations);
                using var json = new ManifestStream();
                JsonSerializer.Serialize(json, manifest, SmafAudioJsonContext.Default.SmafAudioManifest);
                token.ThrowIfCancellationRequested();
                // Both final names, including byte-identical original copies, are checked before publication.
                protection.RejectAliases(wavPath);
                protection.RejectAliases(jsonPath);
                TransactionalOutputFile.WriteTransactionally(wavPath, protection, temporary =>
                {
                    using var output = File.Create(temporary);
                    WavWriter.WritePcm16Header(output, render.Rate, render.Channels, render.Frames);
                    pcm.Stream.CopyTo(output, 64 * 1024);
                }, token);
                TransactionalOutputFile.WriteTransactionally(jsonPath, protection, temporary =>
                {
                    using var output = File.Create(temporary);
                    json.Position = 0;
                    json.CopyTo(output);
                }, token);
                return conversionResult = new AudioConvertResult
                { Success = true, SamplesWritten = 1, Notice = SmafPortableFmRenderer.Notice };
            }
            catch (Exception error)
            {
                failure = error;
                throw;
            }
            finally
            {
                AudioSourceInput.RetireSnapshot(pcm, failure, conversionResult);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
                                       ArgumentException or NotSupportedException or OverflowException)
        {
            // Never discard a failed snapshot owner behind an ordinary result with only a message.
            if (AudioSourceInput.GetRetirement(ex) is not null)
            {
                throw;
            }
            return new AudioConvertResult { ErrorMessage = ex.Message };
        }
    }

    private sealed class ManifestStream : MemoryStream
    {
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (Length + buffer.Length > 128 * 1024 * 1024)
            {
                throw new InvalidDataException("SMAF manifest exceeds 128 MiB.");
            }

            base.Write(buffer);
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (Length + count > 128 * 1024 * 1024)
            {
                throw new InvalidDataException("SMAF manifest exceeds 128 MiB.");
            }

            base.Write(buffer, offset, count);
        }
    }
}
