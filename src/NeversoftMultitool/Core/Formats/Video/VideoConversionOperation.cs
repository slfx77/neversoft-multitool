using NeversoftMultitool.Core.Formats.Vid1;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core.Formats.Video;

/// <summary>Adapts the existing video converters to shared execution while preserving game routing and output conventions.</summary>
internal sealed class VideoConversionOperation : IExecutableOperation<VideoConversionRequest, SfdConvertResult>
{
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

    /// <summary>Preserves existing converter routes while streaming archive inputs that already use a staged path.</summary>
    /// <param name="source">Borrowed legacy source; this method does not acquire or dispose its archive backend.</param>
    /// <param name="fileName">The original name, retained for VID1 classification and staging.</param>
    /// <param name="outputDir">The captured destination directory.</param>
    /// <param name="progress">Optional converter progress.</param>
    /// <param name="outputStem">The caller's planned stem or null.</param>
    /// <param name="cancellationToken">Cancels input preparation, bounded staging and conversion.</param>
    /// <returns>The original converter result.</returns>
    /// <remarks>SFD and Bink retain their byte-input converter route. Compressed archives and downstream decoders may still materialize payloads.</remarks>
    internal static SfdConvertResult ConvertFromSource(AssetSource source, string fileName, string outputDir,
        IProgress<double>? progress = null, string? outputStem = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (source.FileSystemPath is { } filePath)
        {
            return ConvertFile(filePath, outputDir, progress, outputStem: outputStem, cancellationToken: cancellationToken);
        }
        var stem = outputStem ?? FfmpegVideoFormats.GetOutputStem(fileName);
        if (OrdinalFileName.HasExtension(fileName, ".sfd") || OrdinalFileName.HasExtension(fileName, ".bik"))
        {
            var data = source.ReadBytes();
            cancellationToken.ThrowIfCancellationRequested();
            return SfdConverter.ConvertToMp4(data, stem, outputDir, progress, cancellationToken: cancellationToken);
        }
        using var input = source.OpenRead(cancellationToken);
        using var staged = ArchiveVideoTempFile.Write("ArchiveVideo", fileName, input, cancellationToken);
        return ConvertFile(staged.Path, outputDir, progress, outputStem: outputStem, cancellationToken: cancellationToken);
    }
}
