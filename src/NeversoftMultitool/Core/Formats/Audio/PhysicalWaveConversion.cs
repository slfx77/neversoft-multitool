// SPDX-License-Identifier: 0BSD

using System.Runtime.ExceptionServices;
using Slfx77.Multitool.Core.IO;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Preserves complete physical input admission for legacy direct WAV conversion without an encoded array.</summary>
/// <remarks>Shared owns the bounded delete-on-close capture. AudioSourceInput closes the original cursor before
/// decoding, preserving conversions whose output replaces that same input path. This adapter selects no output
/// transaction or decoder policy and adds no source owner or lease implementation.</remarks>
internal static class PhysicalWaveConversion
{
    /// <summary>Captures the complete physical input, runs its existing direct converter and retires the snapshot.</summary>
    /// <param name="inputPath">The original physical file, fully read and closed before conversion begins.</param>
    /// <param name="convert">The synchronous codec operation borrowing the completed zero-based snapshot.</param>
    /// <returns>The unchanged ordinary error result or completed WAV result after snapshot retirement.</returns>
    /// <exception cref="Exception">Failed input or snapshot retirement retains retryable prerequisites.</exception>
    /// <remarks>Ordinary input, codec and output failures retain their ErrorMessage result. A failure carrying
    /// pending retirement propagates with its original diagnostics so the existing audio retirement collector
    /// can retain it. Capture adds temporary disk and hashing proportional to the complete encoded input, bounded
    /// by the former array limit; working capture memory is Shared's fixed 64 KiB buffer. No output is created
    /// until full capture and original-cursor retirement complete.</remarks>
    internal static AudioConvertResult Execute(string inputPath, Func<Stream, AudioConvertResult> convert)
        => Execute(inputPath, convert, static _ => true);

    /// <summary>Retains a physical caller's existing ordinary input-failure policy around the same owning capture.</summary>
    /// <param name="inputPath">The complete original input, closed before conversion begins.</param>
    /// <param name="convert">The synchronous converter borrowing the completed snapshot.</param>
    /// <param name="normalizeFailure">Selects only failures the compatibility caller previously returned as an error result.</param>
    /// <returns>The converter's result or an ordinary error selected by the caller.</returns>
    /// <exception cref="Exception">An unselected failure or a failure carrying pending retirement propagates unchanged.</exception>
    /// <remarks>Pending retirement always propagates before ordinary error normalization. The predicate must not
    /// throw or mutate ownership; each existing caller supplies a fixed exception-type policy.</remarks>
    internal static AudioConvertResult Execute(string inputPath, Func<Stream, AudioConvertResult> convert,
        Predicate<Exception> normalizeFailure)
    {
        SeekableInputSnapshot? snapshot = null;
        AudioConvertResult? result = null;
        Exception? failure = null;
        try
        {
#pragma warning disable CA2000 // The finally block calls RetireSnapshot, which disposes the snapshot or retains it behind pending upstream retirement.
            snapshot = AudioSourceInput.PrepareSnapshot(new FileSystemAssetSource(inputPath), Array.MaxLength);
#pragma warning restore CA2000
            result = convert(snapshot.Stream);
        }
        catch (Exception error)
        {
            failure = error;
        }
        finally
        {
            if (snapshot is not null)
            {
                AudioSourceInput.RetireSnapshot(snapshot, failure, result);
            }
        }
        if (failure is not null)
        {
            if (AudioSourceInput.GetRetirement(failure) is not null || !normalizeFailure(failure))
            {
                ExceptionDispatchInfo.Capture(failure).Throw();
            }
            return new AudioConvertResult { ErrorMessage = failure.Message };
        }
        return result!;
    }
}
