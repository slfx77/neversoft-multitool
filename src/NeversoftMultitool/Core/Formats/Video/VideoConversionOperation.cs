using System.Runtime.ExceptionServices;
using NeversoftMultitool.Core.Formats.Vid1;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Operations;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.Video;

/// <summary>Adapts the existing video converters to shared execution while preserving game routing and output conventions.</summary>
internal sealed class VideoConversionOperation : IExecutableOperation<VideoConversionRequest, SfdConvertResult>
{
    /// <summary>The existing owner marker for prerequisites whose cleanup must precede source-lease retirement.</summary>
    internal const string InputRetirementDataKey = "SeekableInputSnapshot.InputRetirement";

    /// <summary>The exact private process input retained when its cursor or file cleanup fails.</summary>
    internal const string PreparedInputPathDataKey = "VideoConversionOperation.PreparedInputPath";

    /// <summary>The converter result retained when a later owned-input cleanup failure must be surfaced.</summary>
    internal const string ConversionResultDataKey = "VideoConversionOperation.Result";

    /// <summary>Projects existing failed process and prepared-input markers for source-last explicit retirement.</summary>
    /// <param name="error">The original completed conversion failure before caller cancellation normalization.</param>
    /// <returns>The cached ordered owner, or null when the failure carries no recognized prerequisite.</returns>
    /// <exception cref="ArgumentNullException">The failure is null.</exception>
    internal static IAsyncDisposable? GetRetirement(Exception error)
        => AssetInputRetirement.GetRetirement(error, "VideoConversionOperation.Retirement",
            [[StreamingMediaProcess.RetirementDataKey], [InputRetirementDataKey]], []);

    /// <summary>The borrowed loose-file override; archive inputs still use the production conversion dispatcher.</summary>
    private readonly Func<string, string, CancellationToken, SfdConvertResult>? _convertOverride;

    /// <summary>Retains the CLI's existing synchronous conversion test seam.</summary>
    /// <param name="convertOverride">Optional loose-file converter; production uses the existing native and FFmpeg paths.</param>
    internal VideoConversionOperation(Func<string, string, CancellationToken, SfdConvertResult>? convertOverride = null)
        => _convertOverride = convertOverride;

    /// <summary>Executes synchronously so CLI completion observers retain their existing ordering.</summary>
    /// <param name="request">The immutable plan whose source remains borrowed.</param>
    /// <param name="cancellationToken">The original job token, passed unchanged to the converter.</param>
    /// <returns>The converter's unchanged result; shared batch execution checks cancellation again before publishing it.</returns>
    public Task<SfdConvertResult> ExecuteAsync(VideoConversionRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (_convertOverride is not null)
        {
            var path = request.Source.FileSystemPath
                ?? throw new InvalidOperationException("The conversion override requires a filesystem source.");
            return Task.FromResult(_convertOverride(path, request.OutputDirectory, cancellationToken));
        }
        return Task.FromResult(ConvertFromSource(request.Source, request.FileName, request.OutputDirectory,
            request.Progress, request.OutputStem, cancellationToken));
    }

    /// <summary>Routes loose or staged files through existing STR, VID1 and FFmpeg implementations.</summary>
    /// <param name="path">The original or privately staged input path.</param>
    /// <param name="outputDir">The destination retained by the caller's output plan.</param>
    /// <param name="progress">Optional converter progress.</param>
    /// <param name="previewQuality">The existing FFmpeg preview-quality option.</param>
    /// <param name="outputStem">An explicit planned stem, or null for existing default naming.</param>
    /// <param name="cancellationToken">Cancels decoder and subprocess work.</param>
    /// <returns>The unchanged converter result, including substituted-frame diagnostics.</returns>
    internal static SfdConvertResult ConvertFile(string path, string outputDir, IProgress<double>? progress = null,
        bool previewQuality = false, string? outputStem = null, CancellationToken cancellationToken = default)
    {
        if (OrdinalFileName.HasExtension(path, ".str"))
        {
            return outputStem == null
                ? StrConverter.ConvertToMp4(path, outputDir, progress, cancellationToken)
                : StrConverter.ConvertToMp4WithStem(path, outputDir, outputStem, progress, cancellationToken);
        }
        if (OrdinalFileName.HasExtension(path, ".vid"))
        {
            return outputStem == null
                ? Vid1VideoConverter.ConvertToMp4(path, outputDir, progress, cancellationToken)
                : Vid1VideoConverter.ConvertToMp4WithStem(path, outputDir, outputStem, progress, cancellationToken);
        }
        return outputStem == null
            ? SfdConverter.ConvertToMp4(path, outputDir, progress, previewQuality, cancellationToken)
            : SfdConverter.ConvertToMp4WithStem(path, outputDir, outputStem, progress, previewQuality, cancellationToken);
    }

    /// <summary>Preserves existing converter routes while streaming archived encoded inputs into owned process files.</summary>
    /// <param name="source">Borrowed legacy source; this method does not acquire or dispose its archive backend.</param>
    /// <param name="fileName">The original name, retained for VID1 classification and staging.</param>
    /// <param name="outputDir">The captured destination directory.</param>
    /// <param name="progress">Optional converter progress.</param>
    /// <param name="outputStem">The caller's planned stem or null.</param>
    /// <param name="cancellationToken">Cancels input preparation, bounded staging and conversion.</param>
    /// <returns>The original converter result.</returns>
    /// <remarks>Archived SFD/Bink uses the existing path converter instead of whole-payload stdin staging. Original
    /// output stems and complete audio mapping remain; failed owned-input retirement is surfaced with its owner and
    /// any completed converter result. Filename-preserving stages retire before their original cursors; failed
    /// cleanup retains that same ordered owner for explicit retry. Marked converter or preparation failures retain
    /// both prerequisites behind their unfinished work without retrying it here. Compressed
    /// archives and downstream decoders may still materialize payloads.</remarks>
    internal static SfdConvertResult ConvertFromSource(AssetSource source, string fileName, string outputDir,
        IProgress<double>? progress = null, string? outputStem = null, CancellationToken cancellationToken = default)
    {
        return ConvertFromSource(source, fileName, outputDir, progress, outputStem,
            static (path, output, observer, stem, token) => ConvertFile(path, output, observer,
                outputStem: stem, cancellationToken: token), cancellationToken);
    }

    /// <summary>Runs the original source routes while retaining staged inputs behind failed converter retirement.</summary>
    /// <param name="source">The exact borrowed original asset; the caller keeps its source lease.</param>
    /// <param name="fileName">The original entry leaf/relative identity used for routing and staging.</param>
    /// <param name="outputDir">The captured destination directory.</param>
    /// <param name="progress">The existing progress observer.</param>
    /// <param name="outputStem">The planned output stem or null for the original filename convention.</param>
    /// <param name="convertFile">The existing synchronous file converter, also allowing deterministic ownership checks.</param>
    /// <param name="cancellationToken">The original preparation and conversion cancellation.</param>
    /// <returns>The existing converter result after ordinary input retirement.</returns>
    /// <remarks>A marked converter failure retains its process, stages and original cursor in that order; no stage is
    /// removed while a retained encoder may still read it. Ordinary completion attempts ordered asynchronous cleanup
    /// once; failure preserves its retryable owner and any returned conversion result without releasing the cursor.</remarks>
    internal static SfdConvertResult ConvertFromSource(AssetSource source, string fileName, string outputDir,
        IProgress<double>? progress, string? outputStem,
        Func<string, string, IProgress<double>?, string?, CancellationToken, SfdConvertResult> convertFile,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(convertFile);
        cancellationToken.ThrowIfCancellationRequested();
        if (source.FileSystemPath is { } filePath)
        {
            return convertFile(filePath, outputDir, progress, outputStem, cancellationToken);
        }
        var stem = outputStem ?? FfmpegVideoFormats.GetOutputStem(fileName);
        if (OrdinalFileName.HasExtension(fileName, ".sfd") || OrdinalFileName.HasExtension(fileName, ".bik"))
        {
            return ConvertEncodedSourceAsync(source, fileName, outputDir, progress, stem,
                cancellationToken: cancellationToken).GetAwaiter().GetResult();
        }
        var input = source.OpenRead(cancellationToken);
        ArchiveVideoTempFile? staged = null;
        SfdConvertResult? result = null;
        Exception? failure = null;
        try
        {
            staged = ArchiveVideoTempFile.Write("ArchiveVideo", fileName, input, cancellationToken);
            result = convertFile(staged.Path, outputDir, progress, outputStem, cancellationToken);
        }
        catch (Exception error)
        {
            failure = error;
        }

        var retirement = staged is null ? new MediaInputOwner(input) : new MediaInputOwner(staged, input);
        var retainedInput = failure is not null && RetainConversionInput(failure, retirement, staged?.Path);

        if (!retainedInput)
        {
            try
            {
                AssetInputRetirement.RetireOwner(retirement);
            }
            catch (Exception cleanupFailure)
            {
                failure ??= cleanupFailure;
                RetainInputFailure(failure, cleanupFailure, retirement, staged?.Path, result);
            }
        }
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
        return result ?? throw new InvalidOperationException("Source video conversion returned no result.");
    }

    /// <summary>Appends private staging and cursor owners after every existing failed conversion prerequisite.</summary>
    /// <param name="failure">The original converter or preparation failure whose markers are still being published.</param>
    /// <param name="retirement">The exact private stage followed by its original cursor, neither disposed here.</param>
    /// <param name="preparedPath">The completed filename-preserving stage, or null if preparation failed.</param>
    /// <returns>Whether an existing prerequisite now retains these owners for explicit source-last retry.</returns>
    /// <remarks>Process and input markers keep their required order; one object present in both is retained once.
    /// No completed-failure projection is cached before all prerequisites have been published.</remarks>
    private static bool RetainConversionInput(Exception failure, MediaInputOwner retirement, string? preparedPath)
    {
        if (failure.Data[InputRetirementDataKey] is IAsyncDisposable upstreamInput)
        {
            if (ReferenceEquals(upstreamInput, failure.Data[StreamingMediaProcess.RetirementDataKey]))
            {
                failure.Data[InputRetirementDataKey] = retirement;
            }
            else
            {
                RetainInputFailure(failure, failure, retirement, preparedPath, null);
                return true;
            }
        }
        else if (!AudioProcessRetirement.RetainPrerequisite(failure, retirement))
        {
            return false;
        }
        if (preparedPath is not null)
        {
            failure.Data[PreparedInputPathDataKey] = preparedPath;
        }
        return true;
    }

    /// <summary>Copies one archived SFD/Bink input through Shared's bounded staging before the existing path converter.</summary>
    /// <param name="source">The original borrowed source; its existing owner or lease remains the caller's responsibility.</param>
    /// <param name="fileName">The original entry name used for the default output stem, never the private input basename.</param>
    /// <param name="outputDirectory">The caller's preflighted destination.</param>
    /// <param name="progress">The unchanged converter progress callback.</param>
    /// <param name="outputStem">The complete-batch stem, or null for the original filename-derived default.</param>
    /// <param name="convert">Optional path-converter seam; production calls the existing SFD converter.</param>
    /// <param name="cancellationToken">The original token for source copying and conversion.</param>
    /// <returns>The original converter result after owned input retirement succeeds.</returns>
    /// <exception cref="IOException">Source access, staging, or owned input retirement fails.</exception>
    /// <exception cref="OperationCanceledException">Preparation or a throwing converter observes cancellation.</exception>
    /// <remarks>Forward-only and unknown-length sources are valid. The former byte-array ceiling is retained;
    /// copying uses one Shared 64 KiB buffer. The original cursor closes before probing or launching a process,
    /// and the independently protected prepared input remains owned until the synchronous converter drains.
    /// Failed retirement retains the original exception, independent cleanup diagnostics and an ordered owner
    /// under <see cref="InputRetirementDataKey"/>. A later cleanup failure also retains any normal converter result
    /// under <see cref="ConversionResultDataKey"/> rather than claiming that an already published output failed.
    /// This path-input compatibility change does not alter game codecs or native playback admission.</remarks>
    internal static async Task<SfdConvertResult> ConvertEncodedSourceAsync(AssetSource source, string fileName,
        string outputDirectory, IProgress<double>? progress = null, string? outputStem = null,
        Func<string, string, string, IProgress<double>?, CancellationToken, SfdConvertResult>? convert = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        var stem = outputStem ?? FfmpegVideoFormats.GetOutputStem(fileName);
        var input = source.OpenRead(cancellationToken);
        MediaProcessInputFile? prepared = null;
        SfdConvertResult? result = null;
        Exception? failure = null;
        try
        {
            prepared = await MediaProcessInputFile.CreateAsync(input, Array.MaxLength, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception error)
        {
            failure = error;
        }
        try
        {
            await input.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception cleanupFailure)
        {
            failure ??= cleanupFailure;
            var owner = prepared is null ? new MediaInputOwner(input) : new MediaInputOwner(input, prepared);
            RetainInputFailure(failure, cleanupFailure, owner, prepared?.Path, null);
            prepared = null; // The marked owner retains the failed cursor ahead of its independent prepared input.
        }
        if (failure is null)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var retained = prepared ?? throw new InvalidOperationException("Video preparation returned no input owner.");
                result = convert is null
                    ? SfdConverter.ConvertToMp4WithStem(retained.Path, outputDirectory, stem, progress,
                        cancellationToken: cancellationToken)
                    : convert(retained.Path, outputDirectory, stem, progress, cancellationToken);
            }
            catch (Exception error)
            {
                failure = error;
            }
        }
        if (prepared is not null && failure is not null && AudioProcessRetirement.RetainPrerequisite(failure, prepared))
        {
            failure.Data[PreparedInputPathDataKey] = prepared.Path;
            prepared = null;
        }
        if (prepared is not null)
        {
            try
            {
                await prepared.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception cleanupFailure)
            {
                failure ??= cleanupFailure;
                RetainInputFailure(failure, cleanupFailure, new MediaInputOwner(prepared), prepared.Path, result);
            }
        }
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
        return result ?? throw new InvalidOperationException("Source video conversion returned no result.");
    }

    /// <summary>Retains failed ordered cleanup without replacing an earlier source, cancellation, or converter error.</summary>
    /// <param name="primary">The exact exception to propagate.</param>
    /// <param name="cleanup">The independent retirement failure, or the primary when cleanup is the first failure.</param>
    /// <param name="owner">The failed prerequisite and any later private input resources.</param>
    /// <param name="preparedPath">The private input path when preparation completed.</param>
    /// <param name="result">A normal conversion result whose outputs and diagnostics remain confirmed.</param>
    private static void RetainInputFailure(Exception primary, Exception cleanup, MediaInputOwner owner,
        string? preparedPath, SfdConvertResult? result)
    {
        if (!ReferenceEquals(primary, cleanup))
        {
            const string cleanupKey = "MediaProcessInputFile.CleanupFailure";
            var previous = primary.Data[cleanupKey] as Exception;
            primary.Data[cleanupKey] = previous is null ? cleanup : new AggregateException(previous, cleanup);
        }
        var previousOwner = primary.Data[InputRetirementDataKey] as IAsyncDisposable;
        primary.Data[InputRetirementDataKey] = previousOwner is null ? owner : new MediaInputOwner(previousOwner, owner);
        if (preparedPath is not null)
        {
            primary.Data[PreparedInputPathDataKey] = preparedPath;
        }
        if (result is not null)
        {
            primary.Data[ConversionResultDataKey] = result;
        }
    }
}
