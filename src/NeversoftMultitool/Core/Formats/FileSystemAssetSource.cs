using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.IO;

namespace NeversoftMultitool.Core.Formats;

/// <summary>
///     <see cref="AssetSource" /> backed by a real file on disk. Companion lookups
///     walk the filesystem via <see cref="CompanionSearch" />.
/// </summary>
public sealed class FileSystemAssetSource(string filePath) : AssetSource
{
    private readonly string _directory = Path.GetDirectoryName(Path.GetFullPath(filePath))
                     ?? Directory.GetCurrentDirectory();

    public override string DisplayName { get; } = filePath;

    public override string EntryName => Path.GetFileName(DisplayName);
    public override string FileSystemPath => DisplayName;

    public override byte[] ReadBytes()
    {
        return File.ReadAllBytes(DisplayName);
    }

    /// <summary>Opens an independent asynchronous file stream without buffering the full input.</summary>
    /// <param name="cancellationToken">Cancels opening; subsequent asynchronous reads accept their own token.</param>
    /// <returns>A caller-owned file stream, opened for read access with read sharing.</returns>
    /// <exception cref="OperationCanceledException">Opening was canceled.</exception>
    /// <remarks>File opening errors propagate. Disposing the returned stream closes only its own handle.</remarks>
    public override Stream OpenRead(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new FileStream(DisplayName, FileMode.Open, FileAccess.Read, FileShare.Read, 4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
    }

    public override bool CompanionExists(string nameWithExtension)
    {
        return ResolveCompanionPath(nameWithExtension) != null;
    }

    public override byte[]? TryReadCompanion(string nameWithExtension)
    {
        var path = ResolveCompanionPath(nameWithExtension);
        return path != null ? File.ReadAllBytes(path) : null;
    }

    /// <inheritdoc />
    public override byte[]? TryReadRelativeCompanion(string relativePath)
        => FindRelativeCompanionPath(relativePath) is { } path ? File.ReadAllBytes(path) : null;

    internal string? FindRelativeCompanionPath(string relativePath)
        => FindRelativeFile(_directory, relativePath);

    internal static string? FindRelativeFile(string directory, string relativePath)
    {
        var normalized = NormalizeRelativeCompanionPath(relativePath);
        if (normalized is null)
        {
            return null;
        }
        var parts = normalized.Split('/');
        for (var index = 0; index < parts.Length; index++)
        {
            if (!Directory.Exists(directory))
            {
                return null;
            }
            var isFile = index == parts.Length - 1;
            var matches = (isFile ? Directory.EnumerateFiles(directory) : Directory.EnumerateDirectories(directory))
                .Where(candidate => Path.GetFileName(candidate).Equals(parts[index], StringComparison.OrdinalIgnoreCase))
                .Take(2).ToArray();
            if (matches.Length != 1)
            {
                return null;
            }
            // An authored child path must not escape its owner through a directory or file link.
            if ((File.GetAttributes(matches[0]) & FileAttributes.ReparsePoint) != 0)
            {
                return null;
            }
            if (isFile)
            {
                return matches[0];
            }
            directory = matches[0];
        }
        return null;
    }

    public override byte[]? TryReadCompanion(
        string stem,
        IReadOnlyList<string> extensions,
        IReadOnlyList<string>? subdirs = null)
    {
        var path = ResolveCompanionPath(stem, extensions, subdirs);
        return path != null ? File.ReadAllBytes(path) : null;
    }

    /// <summary>Opens the same physical companion without allocating its complete encoded payload.</summary>
    /// <param name="nameWithExtension">The existing exact-basename request, including case/ambiguity policy.</param>
    /// <param name="maximumBytes">Maximum captured file extent, checked on the actual opened handle.</param>
    /// <param name="cancellationToken">Cancels before resolution and after handle admission.</param>
    /// <returns>The independently owned original file cursor, or null for the existing missing/ambiguous result.</returns>
    /// <remarks>Failed admission retires the opened cursor through the existing ordered helper; failed close remains marked for retry.</remarks>
    public override Stream? TryOpenCompanion(string nameWithExtension, long maximumBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maximumBytes);
        cancellationToken.ThrowIfCancellationRequested();
        var path = ResolveCompanionPath(nameWithExtension);
        if (path is null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
        var input = File.OpenRead(path);
        try
        {
            if (input.Length > maximumBytes)
            {
                throw new NotSupportedException("Companion input exceeds the requested byte budget.");
            }
            cancellationToken.ThrowIfCancellationRequested();
            return input;
        }
        catch (Exception failure)
        {
            AssetInputRetirement.RetireFailedAdmission(failure,
                [new ExploreArchiveOwner(input)], "FileSystemAssetSource.CompanionInput");
            throw;
        }
    }

    public override string? TryResolveCompanionPath(string nameWithExtension)
    {
        return ResolveCompanionPath(nameWithExtension);
    }

    /// <inheritdoc />
    public override IReadOnlyList<string> ListCompanions(string suffix)
    {
        ArgumentException.ThrowIfNullOrEmpty(suffix);
        if (!Directory.Exists(_directory))
        {
            return [];
        }
        return OrderCompanionNames(new DirectoryInfo(_directory)
            .EnumerateFiles("*" + suffix, new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive })
            .Select(static file => file.Name));
    }

    public override string? TryResolveCompanionPath(
        string stem,
        IReadOnlyList<string> extensions,
        IReadOnlyList<string>? subdirs = null)
    {
        return ResolveCompanionPath(stem, extensions, subdirs);
    }

    private string? ResolveCompanionPath(
        string stem,
        IReadOnlyList<string> extensions,
        IReadOnlyList<string>? subdirs)
    {
        var validExtensions = extensions
            .Where(extension => IsCompanionBasename(stem + extension))
            .ToArray();
        if (validExtensions.Length == 0)
        {
            return null;
        }

        foreach (var ext in validExtensions)
        {
            var path = ResolveCompanionPath(stem + ext);
            if (path != null)
            {
                return path;
            }
        }

        if (subdirs == null || subdirs.Count == 0)
        {
            return null;
        }

        var validSubdirs = subdirs
            .Where(IsCompanionBasename)
            .ToArray();

        return CompanionSearch.FindCompanion(
            _directory,
            stem,
            validExtensions,
            validSubdirs);
    }

    private string? ResolveCompanionPath(string nameWithExtension)
    {
        if (!IsCompanionBasename(nameWithExtension))
        {
            return null;
        }

        var path = Path.Combine(_directory, nameWithExtension);
        if (File.Exists(path))
        {
            return path;
        }

        if (OperatingSystem.IsWindows())
        {
            return null;
        }

        // Disc/archive extraction commonly preserves all-uppercase console
        // names. Companion identity is basename-based and archive lookup is
        // already case-insensitive, so provide the same behavior on
        // case-sensitive filesystems. Multiple case-folded matches are
        // ambiguous and deliberately fail closed.
        if (!Directory.Exists(_directory))
        {
            return null;
        }

        string? match = null;
        try
        {
            foreach (var candidate in Directory.EnumerateFiles(_directory))
            {
                if (!Path.GetFileName(candidate).Equals(
                        nameWithExtension, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (match != null)
                {
                    return null;
                }

                match = candidate;
            }
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }

        return match;
    }

    private static bool IsCompanionBasename(string name)
    {
        return !string.IsNullOrEmpty(name)
               && name is not "." and not ".."
               && !Path.IsPathRooted(name)
               && !name.Contains('/')
               && !name.Contains('\\');
    }
}
