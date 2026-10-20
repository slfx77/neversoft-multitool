using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.Video;

/// <summary>
///     Stages an archive-backed video under its original leaf name inside a
///     unique directory. Preserving the leaf keeps filename-derived output and
///     VID1 variant behavior deterministic.
/// </summary>
internal sealed class ArchiveVideoTempFile : IDisposable, IAsyncDisposable
{
    private readonly MediaInputOwner _retirement;

    /// <summary>Retains the private staging directory and its original video leaf name.</summary>
    /// <param name="input">The completed Shared input with exact-file, retryable cleanup ownership.</param>
    private ArchiveVideoTempFile(MediaProcessInputFile input)
    {
        _retirement = new MediaInputOwner(input);
        Path = input.Path;
    }

    /// <summary>The completed staged input, valid until this owner is disposed.</summary>
    public string Path { get; }

    /// <summary>Attempts to retire the owned stage once; cleanup failures do not replace a conversion failure.</summary>
    public void Dispose()
    {
        try
        {
            AssetInputRetirement.RetireOwner(_retirement);
        }
        catch (IOException) { /* Preserve legacy best-effort conversion cleanup; the handle remains retryable. */ }
        catch (UnauthorizedAccessException) { /* Preserve legacy best-effort conversion cleanup. */ }
    }

    /// <summary>Retires the private stage after decoder shutdown, retaining its path when cleanup fails.</summary>
    /// <returns>Completion after exact-file and empty-directory retirement; failures propagate for explicit retry.</returns>
    public ValueTask DisposeAsync() => _retirement.DisposeAsync();

    /// <summary>Retains the byte-array staging API while sharing validation and cleanup with streamed input.</summary>
    /// <param name="scope">A single temporary workflow directory name.</param>
    /// <param name="entryFileName">The original archive name; directory prefixes are removed.</param>
    /// <param name="data">The input bytes, which are not copied into another whole-payload buffer.</param>
    /// <returns>The disposable private stage.</returns>
    /// <exception cref="ArgumentException">The scope or leaf name is invalid or Windows-reserved.</exception>
    public static ArchiveVideoTempFile Write(string scope, string entryFileName, byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        using var input = new MemoryStream(data, writable: false);
        return Write(scope, entryFileName, input);
    }

    /// <summary>Stages borrowed input synchronously for existing synchronous conversion callers.</summary>
    /// <param name="scope">A single temporary workflow directory name.</param>
    /// <param name="entryFileName">The original archive name, preserving filename-based video variants.</param>
    /// <param name="input">A readable stream at the desired starting position; it remains open.</param>
    /// <param name="cancellationToken">Cancels copying and publication of the completed stage.</param>
    /// <returns>A completed private stage owned by the caller.</returns>
    /// <exception cref="OperationCanceledException">The operation was canceled; partial output is retired.</exception>
    /// <remarks>Context-bound synchronous callers run preparation on the default scheduler so yielded Shared
    /// cleanup does not require the blocked caller to pump continuations. This does not retry failed cleanup.</remarks>
    public static ArchiveVideoTempFile Write(string scope, string entryFileName, Stream input,
        CancellationToken cancellationToken = default)
    {
        if (SynchronizationContext.Current is null && TaskScheduler.Current == TaskScheduler.Default)
        {
            return WriteAsync(scope, entryFileName, input, cancellationToken).GetAwaiter().GetResult();
        }
        return Task.Run(() => WriteAsync(scope, entryFileName, input, cancellationToken), CancellationToken.None)
            .GetAwaiter().GetResult();
    }

    /// <summary>Copies borrowed input through one 64 KiB buffer, retaining its original leaf name in a private stage.</summary>
    /// <param name="scope">A single temporary workflow directory name.</param>
    /// <param name="entryFileName">The original archive name; directory prefixes are removed.</param>
    /// <param name="input">A readable stream at the desired starting position; it remains open on every outcome.</param>
    /// <param name="cancellationToken">Checked between reads and writes and before returning completed output.</param>
    /// <returns>The completed stage, whose owner removes it on disposal.</returns>
    /// <exception cref="ArgumentException">The source cannot be read, or the scope or leaf name is invalid.</exception>
    /// <exception cref="OperationCanceledException">The operation was canceled; partial output is retired.</exception>
    /// <remarks>The existing streamed route has no encoded-array ceiling; long.MaxValue preserves that admission.
    /// Shared retains failed preparation prerequisites before exact-file cleanup under its existing process marker.
    /// No source lease is acquired here; the caller retains the borrowed cursor and its source through those prerequisites.</remarks>
    public static async Task<ArchiveVideoTempFile> WriteAsync(string scope, string entryFileName, Stream input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        cancellationToken.ThrowIfCancellationRequested();
        if (!input.CanRead)
        {
            throw new ArgumentException("The video source must be readable.", nameof(input));
        }
        var (parent, fileName) = GetStageLocation(scope, entryFileName);
        Directory.CreateDirectory(parent);
        var prepared = await MediaProcessInputFile.CreateWithFileNameAsync(input, long.MaxValue,
            fileName, parent, cancellationToken).ConfigureAwait(false);
        return new ArchiveVideoTempFile(prepared);
    }

    /// <summary>Validates source naming and resolves the workflow parent without touching disk.</summary>
    /// <param name="scope">The single workflow directory name.</param>
    /// <param name="entryFileName">The original archive entry name.</param>
    /// <returns>The existing workflow parent and original leaf; Shared exclusively creates and owns its private child.</returns>
    /// <exception cref="ArgumentException">The scope or leaf name is invalid or Windows-reserved.</exception>
    private static (string Parent, string FileName) GetStageLocation(string scope, string entryFileName)
    {
        if (string.IsNullOrWhiteSpace(scope) ||
            scope is "." or ".." ||
            !string.Equals(scope, System.IO.Path.GetFileName(scope), StringComparison.Ordinal))
        {
            throw new ArgumentException("Temporary video scope must be a single directory name", nameof(scope));
        }

        var normalizedEntryName = entryFileName.Replace('\\', '/');
        var fileName = System.IO.Path.GetFileName(normalizedEntryName);
        if (string.IsNullOrWhiteSpace(fileName) || fileName is "." or "..")
        {
            throw new ArgumentException("Archive video entry must have a file name", nameof(entryFileName));
        }

        if (fileName.Contains(':') ||
            !string.Equals(fileName, fileName.TrimEnd(' ', '.'), StringComparison.Ordinal) ||
            IsWindowsDeviceName(fileName))
        {
            throw new ArgumentException(
                "Archive video entry cannot use a Windows-reserved file name",
                nameof(entryFileName));
        }

        var parent = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "NeversoftMultitool",
            scope);
        return (parent, fileName);
    }

    /// <summary>Checks reserved Windows device stems, including superscript port digits.</summary>
    /// <param name="fileName">The normalized leaf name.</param>
    /// <returns>True when Windows would interpret the name as a device.</returns>
    private static bool IsWindowsDeviceName(string fileName)
    {
        var dotIndex = fileName.IndexOf('.');
        var stem = dotIndex >= 0 ? fileName[..dotIndex] : fileName;
        if (stem.Equals("CON", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("NUL", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("CLOCK$", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("CONIN$", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("CONOUT$", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return stem.Length == 4 &&
               (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) ||
                stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) &&
               stem[3] is >= '1' and <= '9' or '¹' or '²' or '³';
    }
}
