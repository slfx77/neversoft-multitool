using System.Collections;
using System.Runtime.ExceptionServices;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Media.IO;

namespace NeversoftMultitool.Core.Formats.Rle;

/// <summary>Runs the common GUI and CLI bitmap conversion against an already captured original input.</summary>
/// <remarks>Callers retain source and nested-archive ownership through completion. PNG, JPEG and GIF decode a completed
/// Shared snapshot; compatibility codecs retain their complete arrays. Codecs remain synchronous.</remarks>
internal static class BitmapConversion
{
    /// <summary>Identifies the cached owner of marked failed bitmap inputs and snapshots.</summary>
    internal const string RetirementDataKey = "BitmapConversion.Retirement";

    private static readonly string[] CleanupDataKeys =
        ["SeekableInputSnapshot.InputCleanupFailure", "SeekableInputSnapshot.InputRetirement"];
    private static readonly IReadOnlyList<IReadOnlyList<string>> _retirementOwnerStages =
        [["SeekableInputSnapshot.InputRetirement"]];
    private static readonly string[] _preparationKeys = ["BitmapConversion.InputPreparationFailure"];

    /// <summary>Projects known snapshot markers into one cached retryable owner without releasing any input.</summary>
    /// <param name="error">The original failure after its input-preparation and cleanup markers have been published.</param>
    /// <returns>The same projected owner on later lookup, or null when no marked input requires retirement.</returns>
    /// <remarks>The caller retires this owner before its borrowed source lease. Preparation links and aggregate
    /// children are visited by the existing asset-retirement helper, preserving identity and dependency order.</remarks>
    internal static IAsyncDisposable? GetRetirement(Exception error)
        => AssetInputRetirement.GetRetirement(error, RetirementDataKey, _retirementOwnerStages, _preparationKeys);

    /// <summary>Preserves original failure details when the GUI adapts legacy cancellation to its admitted job token.</summary>
    /// <param name="error">The original input failure or legacy cancellation, including retryable input markers.</param>
    /// <param name="cancellationToken">The actual admitted job token whose cancellation policy applies.</param>
    /// <returns>The same cancellation when its token already matches; otherwise a cancellation retaining the original
    /// failure as its inner exception and copying its unchanged diagnostic and ownership markers.</returns>
    internal static OperationCanceledException PreserveCancellation(Exception error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(error);
        if (error is OperationCanceledException cancellation && cancellation.CancellationToken == cancellationToken)
        {
            return cancellation;
        }
        var adapted = new OperationCanceledException(error.Message, error, cancellationToken);
        foreach (DictionaryEntry entry in error.Data)
        {
            adapted.Data[entry.Key] = entry.Value;
        }
        return adapted;
    }

    /// <summary>Reads and decodes once, then writes the planned PNG and stored TIFF mip levels.</summary>
    /// <param name="source">The exact original input, independently retained by the caller.</param>
    /// <param name="width">Optional RLE/BMR width; self-described formats ignore this value.</param>
    /// <param name="outputPath">An output allocated by the caller's complete bitmap batch plan.</param>
    /// <param name="cancellationToken">Cancels reads and checks between synchronous decode and output steps.</param>
    /// <returns>The decoded result and number of image levels written; in-place PNG inputs count as one unchanged level.</returns>
    internal static BitmapConversionResult Execute(AssetSource source, int? width, string outputPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        byte[] data;
        RleConversionResult decoded;
        if (BitmapFile.IsStreamedStandardExtension(source.EntryName))
        {
            data = [];
            decoded = Decode(source, source.EntryName, width, cancellationToken);
        }
        else
        {
            data = ReadBytes(source, cancellationToken);
            decoded = BitmapFile.Convert(data, source.EntryName, width);
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (!decoded.Success)
        {
            return new BitmapConversionResult(decoded, 0);
        }
        if (BitmapOutputPathPlanner.IsInPlaceFileSystemOutput(source, outputPath))
        {
            return new BitmapConversionResult(decoded, 1);
        }
        var directory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        cancellationToken.ThrowIfCancellationRequested();
        var levelsWritten = BitmapFile.SavePngWithMipLevels(decoded, data, source.EntryName, outputPath,
            cancellationToken);
        return new BitmapConversionResult(decoded, levelsWritten);
    }

    /// <summary>Shares captured-source decoding between the existing conversion operation and ordinary preview.</summary>
    /// <param name="source">Original input whose caller retains its existing source or archive lease.</param>
    /// <param name="name">The captured decoder-selecting filename, without reclassification by byte signature.</param>
    /// <param name="width">Existing width override, ignored by self-described image formats.</param>
    /// <param name="cancellationToken">Cancels bounded preparation, decoder reads and pixel copies.</param>
    /// <returns>The original bitmap result after every owned input has closed.</returns>
    internal static RleConversionResult Decode(AssetSource source, string name, int? width,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        return BitmapFile.IsStreamedStandardExtension(name)
            ? ReadStandardInput(source, input => BitmapFile.ConvertStandard(input, name, cancellationToken),
                cancellationToken)
            : BitmapFile.Convert(ReadBytes(source, cancellationToken), name, width);
    }

    /// <summary>Freezes one complete original input and closes its cursor before borrowing stable bytes for image work.</summary>
    /// <typeparam name="TResult">Independent pixels or metadata returned by the synchronous image callback.</typeparam>
    /// <param name="source">Borrowed original source whose existing owner outlives the entire request.</param>
    /// <param name="operation">Image work borrowing the completed seekable snapshot; it cannot retain that cursor.</param>
    /// <param name="cancellationToken">Cancels source copying, image work and publication of the completed result.</param>
    /// <returns>The callback result only after snapshot retirement succeeds.</returns>
    /// <exception cref="IOException">The original extent, source I/O, source close or temporary storage fails.</exception>
    /// <exception cref="NotSupportedException">The complete encoded input exceeds Array.MaxLength.</exception>
    /// <exception cref="OperationCanceledException">The request is canceled.</exception>
    /// <remarks>
    /// The existing seekable captured-length, truncation and one-byte EOF checks are retained before decoding.
    /// Preliminary readability and current-extent admission precede temporary creation; SourceFileRead.CopyToEnd
    /// captures the extent again when copying begins and that capture defines its exact read and EOF checks.
    /// The admission probe does not freeze a mutable cursor. The caller serializes access throughout preparation.
    /// Forward-only input remains bounded by Array.MaxLength and one excess byte. Shared's existing snapshot
    /// uses a 64 KiB copy buffer and owns its private delete-on-close file; no encoded payload array is retained.
    /// The original source's using-disposal precedence is unchanged. Later snapshot retirement cannot replace
    /// an earlier failure; its cleanup failure and retryable owner remain in the exception's Data.
    /// </remarks>
    internal static TResult ReadStandardInput<TResult>(AssetSource source, Func<Stream, TResult> operation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(operation);
        cancellationToken.ThrowIfCancellationRequested();
        SeekableInputSnapshot? snapshot = null;
        Exception? failure = null;
        TResult result = default!;
        try
        {
            var input = source.OpenRead(cancellationToken);
            Exception? preparationFailure = null;
            try
            {
                using (input)
                {
                    try
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        ValidateStandardInput(input);
                        snapshot = SeekableInputSnapshot.CreateGenerated((output, token) =>
                        {
                            SourceFileRead.CopyToEnd(input, output, Array.MaxLength, token);
                        }, Array.MaxLength, cancellationToken);
                        cancellationToken.ThrowIfCancellationRequested();
                    }
                    catch (Exception error)
                    {
                        preparationFailure = error;
                        throw;
                    }
                }
            }
            catch (Exception closeFailure) when (preparationFailure is not null &&
                                                !ReferenceEquals(preparationFailure, closeFailure))
            {
                closeFailure.Data["BitmapConversion.InputPreparationFailure"] = preparationFailure;
                foreach (var key in CleanupDataKeys
                         .Where(key => !closeFailure.Data.Contains(key) && preparationFailure.Data.Contains(key)))
                {
                    closeFailure.Data[key] = preparationFailure.Data[key];
                }
                throw;
            }

            cancellationToken.ThrowIfCancellationRequested();
            result = operation(snapshot.Stream);
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (Exception error)
        {
            failure = error;
        }
        finally
        {
            try
            {
                snapshot?.Dispose();
            }
            catch (Exception cleanupFailure)
            {
                if (failure is null)
                {
                    failure = cleanupFailure;
                }
                else if (!ReferenceEquals(failure, cleanupFailure))
                {
                    failure.Data["SeekableInputSnapshot.InputCleanupFailure"] =
                        failure.Data["SeekableInputSnapshot.InputCleanupFailure"] is Exception previous
                            ? new AggregateException(previous, cleanupFailure)
                            : cleanupFailure;
                }
                failure.Data["SeekableInputSnapshot.InputRetirement"] = snapshot;
            }
        }

        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
        return result;
    }

    /// <summary>Preserves original readability and extent errors before creating temporary image storage.</summary>
    /// <param name="input">The original encoded cursor; its current extent is checked without reading or closing it.</param>
    /// <exception cref="ArgumentException">The cursor cannot read.</exception>
    /// <exception cref="IOException">The cursor lies outside its reported extent.</exception>
    /// <exception cref="NotSupportedException">The remaining input exceeds the original array-size limit.</exception>
    private static void ValidateStandardInput(Stream input)
    {
        if (!input.CanRead)
        {
            throw new ArgumentException("The source must be readable.", nameof(input));
        }
        if (!input.CanSeek)
        {
            return;
        }
        var end = input.Length;
        var start = input.Position;
        if (start < 0 || end < start)
        {
            throw new IOException("The source cursor is outside its declared extent.");
        }
        if (end - start > Array.MaxLength)
        {
            throw new NotSupportedException("The encoded source exceeds the input byte budget.");
        }
    }

    /// <summary>Reads the original cursor with cancellation between bounded reads before invoking legacy bitmap codecs.</summary>
    /// <param name="source">Original input whose owner outlives this call.</param>
    /// <param name="cancellationToken">Cancels opening and reading.</param>
    /// <returns>The owned complete encoded payload.</returns>
    /// <remarks>Compatibility and compressed archive cursor implementations may materialize bytes before this reader.</remarks>
    internal static byte[] ReadBytes(AssetSource source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        using var input = source.OpenRead(cancellationToken);
        return SourceFileRead.ReadToEndBytes(input, Array.MaxLength, cancellationToken);
    }
}
