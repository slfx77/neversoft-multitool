using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Security;

namespace NeversoftMultitool.Core;

/// <summary>
///     Resolves a tool without launching where/which and waiting on another
///     process or inherited pipe. Filesystem checks are cooperative between
///     candidates; this does not make an individual OS path lookup interruptible.
/// </summary>
internal static class ExecutablePathLocator
{
    // POSIX access(X_OK) asks the OS to evaluate owner/group precedence and
    // additional access controls using the caller's real credentials, as a
    // which-style lookup does. An arbitrary set execute bit is insufficient.
    // This is discovery, not an authorization or hostile path-race guarantee.
    // Processes running with different real/effective IDs are not modeled here.
    // GNU libc and Darwin both expose access through libc, with X_OK = 1.
    private const int ExecuteAccess = 1;

    internal static string? Find(string name, CancellationToken cancellationToken = default)
    {
        return Find(name, Environment.GetEnvironmentVariable("PATH"), Environment.GetEnvironmentVariable("PATHEXT"),
            Directory.GetCurrentDirectory(), cancellationToken);
    }

    internal static string? Find(
        string name, string? searchPath, string? pathExtensions, string currentDirectory,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name is "." or ".." || name.IndexOfAny(['/', '\\']) >= 0
                                || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new ArgumentException("Executable name must be a filename without a path.", nameof(name));
        }

        var windows = OperatingSystem.IsWindows();
        var configuredExtensions = string.IsNullOrWhiteSpace(pathExtensions) ? ".COM;.EXE;.BAT;.CMD" : pathExtensions;
        var extensions = windows && !Path.HasExtension(name)
            ? configuredExtensions.Split(';', StringSplitOptions.RemoveEmptyEntries)
                    .Select(extension => extension.Trim())
                    .Where(extension => extension.StartsWith('.') && extension.Length > 1
                                                                  && extension.IndexOfAny(
                                                                      Path.GetInvalidFileNameChars()) < 0)
                .Prepend("")
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
            : [""];
        var pathDirectories = (searchPath ?? "").Split(Path.PathSeparator);
        var directories = windows ? new[] { currentDirectory }.Concat(pathDirectories) : pathDirectories;
        foreach (var entry in directories)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = windows ? entry.Trim().Trim('"') : entry;
            if (directory.Length == 0)
            {
                directory = currentDirectory;
            }

            foreach (var extension in extensions)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var candidate = Path.GetFullPath(Path.Combine(directory, name + extension), currentDirectory);
                    if (!File.Exists(candidate))
                    {
                        continue;
                    }

                    if (!windows && UnixAccess(candidate, ExecuteAccess) != 0)
                    {
                        continue;
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    return candidate;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                               or ArgumentException or NotSupportedException or SecurityException)
                {
                    // Invalid/inaccessible PATH elements must not hide a later valid tool.
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return null;
    }

    // CA2101 asks for a CharSet so that ANSI marshalling cannot silently best-fit
    // an unmappable character. That risk does not exist here: the argument declares
    // LPUTF8Str explicitly, which is both lossless and what libc's access() wants.
    // The source-generated LibraryImport alternative would require AllowUnsafeBlocks
    // for the whole project, which is a much larger concession than this one call.
    [SuppressMessage("Globalization", "CA2101",
        Justification = "Argument marshalling is stated explicitly as LPUTF8Str, which is lossless.")]
    [DllImport("libc", EntryPoint = "access", ExactSpelling = true)]
    private static extern int UnixAccess([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int mode);
}
