using NeversoftMultitool.Core.BinaryIO;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     Converts a PSY-Q SEQ song to WAV by rendering it through its VAB bank.
///     The bank is the same-stem <c>.vab</c> sibling — the pairing every
///     Apocalypse song ships with (<c>backwall.seq</c> + <c>backwall.vab</c>).
/// </summary>
public static class SeqExtractor
{
    public static AudioConvertResult ConvertToWav(
        string inputPath, string outputDirectory, string? outputStem = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        byte[] seqData;
        try
        {
            seqData = ReadFile(inputPath, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Failure($"Unable to read SEQ: {ex.Message}");
        }

        // Check the magic before looking for a bank. `.seq` is shared with an unrelated
        // Dreamcast "Sequencer File V1.0" container (22 of the corpus's 35), and those have no
        // .vab sibling — probing for one first reported the missing bank as the fault instead
        // of the real answer, which is that the file is not a PSY-Q song at all.
        if (!SeqFile.IsSeq(seqData))
        {
            return NotThisFormat();
        }

        if (SeqFile.Parse(seqData, cancellationToken) == null)
        {
            return MalformedSequence();
        }

        var vabPath = Path.ChangeExtension(inputPath, ".vab");
        if (!File.Exists(vabPath))
        {
            // Preserve the source spelling (VAB vs vab) when probing.
            var upper = Path.ChangeExtension(inputPath, ".VAB");
            if (File.Exists(upper))
            {
                vabPath = upper;
            }
        }

        if (!File.Exists(vabPath))
        {
            return Failure("No same-stem .vab bank beside the SEQ (required for rendering)");
        }

        byte[] vabData;
        try
        {
            vabData = ReadFile(vabPath, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                                       or ArgumentException)
        {
            return Failure($"Unable to read companion VAB: {ex.Message}");
        }

        return ConvertCore(
            seqData,
            vabData,
            outputStem ?? Path.GetFileNameWithoutExtension(inputPath),
            outputDirectory, [inputPath, vabPath], cancellationToken);
    }

    public static AudioConvertResult ConvertToWav(
        byte[] seqData, byte[] vabData, string outputStem, string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        // Byte-only callers have no implicit filesystem provenance. Protect exact
        // input copies; path/source adapters additionally supply known physical inputs.
        return ConvertCore(seqData, vabData, outputStem, outputDirectory, [], cancellationToken);
    }

    /// <summary>
    ///     Shared GUI adapter for already-read loose or archive bytes. A suffix lookalike
    ///     must be rejected before consulting the source's companion namespace.
    /// </summary>
    internal static AudioConvertResult ConvertToWav(
        AssetSource source, byte[] seqData, string outputStem, string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(seqData);
        if (!SeqFile.IsSeq(seqData))
        {
            return NotThisFormat();
        }

        if (SeqFile.Parse(seqData, cancellationToken) == null)
        {
            return MalformedSequence();
        }

        var stem = Path.GetFileNameWithoutExtension(source.EntryName);
        try
        {
            // Resolve a loose companion once and read that exact path. Archive
            // companions retain the existing scoped lookup/ambiguity policy.
            var vabPath = source.TryResolveCompanionPath(stem + ".vab");
            var vabData = vabPath != null
                ? ReadFile(vabPath, cancellationToken)
                : source.TryReadCompanion(stem + ".vab");
            cancellationToken.ThrowIfCancellationRequested();
            if (vabData == null)
            {
                return Failure("No same-stem .vab bank beside the SEQ");
            }

            var carrierPath = (source as ArchiveAssetSource)?.Backend.ArchivePath;
            return ConvertCore(seqData, vabData, outputStem, outputDirectory,
                [source.FileSystemPath, vabPath, carrierPath], cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                                       or ArgumentException)
        {
            return Failure($"Unable to read companion VAB: {ex.Message}");
        }
    }

    private static AudioConvertResult ConvertCore(
        byte[] seqData, byte[] vabData, string outputStem, string outputDirectory,
        IReadOnlyList<string?> protectedPaths, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(seqData);
        ArgumentNullException.ThrowIfNull(vabData);
        if (!SeqFile.IsSeq(seqData))
        {
            return NotThisFormat();
        }

        var seq = SeqFile.Parse(seqData, cancellationToken);
        if (seq == null)
        {
            return MalformedSequence();
        }

        var vab = VabProgramSet.Parse(vabData);
        if (vab == null)
        {
            return Failure("Companion bank is not a readable VAB (pBAV) file");
        }

        if (string.IsNullOrWhiteSpace(outputStem) || outputStem is "." or ".."
                                                  || outputStem.IndexOfAny([
                                                      '/', '\\', ':', '"', '<', '>', '|', '*', '?'
                                                  ]) >= 0
                                                  || outputStem.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return Failure("SEQ output stem must be a safe filename without a directory.");
        }

        try
        {
            var wavPath = Path.Combine(outputDirectory, outputStem + ".wav");
            RejectInputCopies(wavPath, seqData, vabData, cancellationToken);
            TransactionalOutputFile.WriteTransactionally(wavPath, protectedPaths, stagedPath =>
            {
                using (var stream = new FileStream(stagedPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    if (SeqSynthesizer.WriteWave(stream, seq, vab, cancellationToken: cancellationToken) == null)
                    {
                        throw new InvalidDataException("SEQ produced no audio");
                    }
                }

                RejectInputCopies(wavPath, seqData, vabData, cancellationToken);
            }, cancellationToken);
            return new AudioConvertResult { Success = true, SamplesWritten = 1 };
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                                       or ArgumentException
                                       or NotSupportedException or OverflowException)
        {
            return Failure($"Unable to render SEQ: {ex.Message}");
        }
    }

    private static byte[] ReadFile(string path, CancellationToken cancellationToken)
    {
        return File.ReadAllBytesAsync(path, cancellationToken).GetAwaiter().GetResult();
    }

    private static void RejectInputCopies(
        string outputPath, byte[] seqData, byte[] vabData, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(outputPath))
        {
            return;
        }

        var length = new FileInfo(outputPath).Length;
        if (length != seqData.LongLength && length != vabData.LongLength)
        {
            return;
        }

        var existing = ReadFile(outputPath, cancellationToken);
        if (existing.AsSpan().SequenceEqual(seqData) || existing.AsSpan().SequenceEqual(vabData))
        {
            throw new IOException("SEQ output aliases an input song or companion bank byte copy.");
        }
    }

    private static AudioConvertResult MalformedSequence()
    {
        return Failure("Malformed PSY-Q SEQ (pQES) event stream");
    }

    private static AudioConvertResult Failure(string message)
    {
        return new AudioConvertResult { Success = false, ErrorMessage = message };
    }

    private static AudioConvertResult NotThisFormat()
    {
        return new AudioConvertResult
        {
            Success = false,
            Skipped = true,
            ErrorMessage = "Not a PSY-Q SEQ (pQES) song"
        };
    }
}
