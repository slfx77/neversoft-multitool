// SPDX-License-Identifier: 0BSD

using System.Diagnostics;
using System.Globalization;

namespace NeversoftMultitool.Core.Formats.Video;

/// <summary>
///     One preview transcode: the MP4 a video the native player cannot open is converted to for its preview, in a
///     private folder ("transcode-&lt;process&gt;-&lt;guid&gt;" under the preview's temporary folder) that this owner
///     deletes. It is made for one preview and never reused; the player retains it as an owner of the prepared input,
///     so it is deleted once the native source closes, on the next selection and when the app exits. No preview is
///     kept on disk between selections or sessions.
/// </summary>
/// <remarks>
///     Earlier builds kept every transcode in a "cache" folder for 30 days; <see cref="SweepStale(string)" />
///     deletes that folder, and the folders of processes that no longer run. Shared's own stage folders under the same
///     temporary folder are not touched.
/// </remarks>
internal sealed class PreviewTranscodeFile : IAsyncDisposable
{
    /// <summary>The start of every transcode folder's name.</summary>
    internal const string FolderPrefix = "transcode-";

    /// <summary>The folder earlier builds kept transcodes in.</summary>
    internal const string RetiredCacheFolder = "cache";

    private int _deleted;

    /// <summary>Adopts a completed transcode.</summary>
    /// <param name="folder">The private folder.</param>
    /// <param name="path">The MP4 in it.</param>
    private PreviewTranscodeFile(string folder, string path)
    {
        Folder = folder;
        Path = path;
    }

    /// <summary>The private folder, deleted with everything in it.</summary>
    internal string Folder { get; }

    /// <summary>The transcoded MP4's full path.</summary>
    internal string Path { get; }

    /// <summary>
    ///     Converts a video for its preview with the converters' preview quality
    ///     (<see cref="VideoConversionOperation" />), into a new private folder.
    /// </summary>
    /// <param name="previewPath">The original loose file, or the archive entry's completed stage.</param>
    /// <param name="tempRoot">The preview's temporary folder.</param>
    /// <param name="token">Stops the conversion.</param>
    /// <returns>The transcode, or null when the converter wrote nothing; the folder is then deleted.</returns>
    /// <exception cref="OperationCanceledException">The token was canceled; the folder is deleted.</exception>
    internal static Task<PreviewTranscodeFile?> CreateAsync(string previewPath, string tempRoot,
        CancellationToken token) =>
        CreateAsync(static (path, folder, cancellation) => VideoConversionOperation.ConvertFile(path, folder,
            previewQuality: true, cancellationToken: cancellation), previewPath, tempRoot, token);

    /// <summary>Converts a video into a new private folder with the given converter.</summary>
    /// <param name="convert">Writes the MP4 for a path into a folder and says where.</param>
    /// <param name="previewPath">The input path.</param>
    /// <param name="tempRoot">The preview's temporary folder.</param>
    /// <param name="token">Stops the conversion.</param>
    /// <returns>The transcode, or null when the converter wrote nothing; the folder is then deleted.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="OperationCanceledException">The token was canceled; the folder is deleted.</exception>
    /// <remarks>A failure deletes the folder before it is thrown; a folder that cannot be deleted is traced.</remarks>
    internal static async Task<PreviewTranscodeFile?> CreateAsync(
        Func<string, string, CancellationToken, SfdConvertResult> convert, string previewPath, string tempRoot,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(convert);
        ArgumentNullException.ThrowIfNull(previewPath);
        ArgumentNullException.ThrowIfNull(tempRoot);
        token.ThrowIfCancellationRequested();
        var folder = System.IO.Path.Combine(tempRoot, FolderPrefix +
            Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var result = await Task.Run(() => convert(previewPath, folder, token), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (result is { Success: true, OutputPath: { } output } && File.Exists(output) && IsInside(folder, output))
            {
                return new PreviewTranscodeFile(folder, output);
            }
        }
        catch
        {
            DeleteQuietly(folder);
            throw;
        }

        DeleteQuietly(folder);
        return null;
    }

    /// <summary>
    ///     Deletes what earlier runs left: the retired cache folder, and every transcode folder whose process no longer
    ///     runs. Folders of a running process, this one included, and any other folder stay.
    /// </summary>
    /// <param name="tempRoot">The preview's temporary folder.</param>
    /// <remarks>Best effort: a folder that cannot be deleted now is traced and tried again on the next start.</remarks>
    internal static void SweepStale(string tempRoot) => SweepStale(tempRoot, IsRunning);

    /// <summary>Deletes what earlier runs left, deciding with the given test which processes still run.</summary>
    /// <param name="tempRoot">The preview's temporary folder.</param>
    /// <param name="isRunning">Whether a process id runs now.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    internal static void SweepStale(string tempRoot, Func<int, bool> isRunning)
    {
        ArgumentNullException.ThrowIfNull(tempRoot);
        ArgumentNullException.ThrowIfNull(isRunning);
        if (!Directory.Exists(tempRoot))
        {
            return;
        }

        DeleteQuietly(System.IO.Path.Combine(tempRoot, RetiredCacheFolder));
        try
        {
            foreach (var folder in Directory.EnumerateDirectories(tempRoot, FolderPrefix + "*"))
            {
                if (OwnerOf(folder) is { } owner && owner != Environment.ProcessId && !isRunning(owner))
                {
                    DeleteQuietly(folder);
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Old video preview transcodes could not be listed: {0}", error);
        }
    }

    /// <summary>Deletes the folder and the transcode in it.</summary>
    /// <returns>Completion; a delete that fails throws, so the owner can retry it.</returns>
    /// <exception cref="IOException">The folder could not be deleted.</exception>
    /// <exception cref="UnauthorizedAccessException">The folder could not be deleted.</exception>
    public ValueTask DisposeAsync()
    {
        if (Volatile.Read(ref _deleted) != 0)
        {
            return ValueTask.CompletedTask;
        }

        try
        {
            if (Directory.Exists(Folder))
            {
                Directory.Delete(Folder, recursive: true);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return ValueTask.FromException(error);
        }

        Volatile.Write(ref _deleted, 1);
        return ValueTask.CompletedTask;
    }

    /// <summary>The process id a transcode folder's name gives.</summary>
    /// <param name="folder">A folder whose name starts with <see cref="FolderPrefix" />.</param>
    /// <returns>The id, or null for a name that holds none.</returns>
    private static int? OwnerOf(string folder)
    {
        var name = System.IO.Path.GetFileName(folder);
        var end = name.IndexOf('-', FolderPrefix.Length);
        return end > FolderPrefix.Length && int.TryParse(name.AsSpan(FolderPrefix.Length, end - FolderPrefix.Length),
            NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            ? id
            : null;
    }

    /// <summary>Whether a process with an id runs now.</summary>
    /// <param name="id">The process id.</param>
    /// <returns>True while it runs.</returns>
    private static bool IsRunning(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return !process.HasExited;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException
                                          or System.ComponentModel.Win32Exception)
        {
            // No such process; one this process may not inspect still runs.
            return error is System.ComponentModel.Win32Exception;
        }
    }

    /// <summary>Whether a path lies inside a folder.</summary>
    /// <param name="folder">The folder.</param>
    /// <param name="path">The path.</param>
    /// <returns>True when the path is below the folder.</returns>
    private static bool IsInside(string folder, string path)
    {
        var relative = System.IO.Path.GetRelativePath(folder, path);
        return !relative.StartsWith("..", StringComparison.Ordinal) && !System.IO.Path.IsPathRooted(relative);
    }

    /// <summary>Deletes a folder if it exists; a failure is traced.</summary>
    /// <param name="folder">The folder.</param>
    private static void DeleteQuietly(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("A video preview transcode folder could not be deleted: {0}", error);
        }
    }
}
