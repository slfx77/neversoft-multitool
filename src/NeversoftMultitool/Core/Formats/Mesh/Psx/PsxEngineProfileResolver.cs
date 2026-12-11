// SPDX-License-Identifier: 0BSD

using System.Collections.Concurrent;
using System.Text;

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>
///     Finds the executable of the PlayStation disc, or of the console port, a model source comes from and reads its
///     engine profile.
/// </summary>
/// <remarks>
///     <para>
///         The executable is the one <see cref="PsxLevelNameInstall.FindExecutable" /> names for the folder holding
///         the file, or the folder holding the archive the file is a member of, and failing that for each parent
///         folder up to four levels up. The first executable found decides. Its name cannot identify a build (several
///         builds boot PSX.EXE), so only its content is read.
///     </para>
///     <para>
///         A game can sit in its own folder on another program's disc: Spider-Man in SPIDEY on the 2000-2-4 demo
///         disc, the BMX demo in BMX on THPS2 final. That folder holds its own *.HED/*.WAD pair below the folder
///         where the boot executable is found, and the boot executable is the disc's launcher, not the game's
///         engine. When the search passes such a folder, the executable is instead the PS-X EXE whose image names the
///         folder's archive (<c>\SPIDEY\CD.WAD</c>). It is looked for in that folder first, then in each parent up to
///         the boot executable's folder. The nearest folder with a match decides; two matches there, or none at all,
///         give <see cref="PsxEngineProfile.Unknown" />. A normal disc keeps its CD.HED/CD.WAD beside the
///         executable, so this rule does not apply to it.
///     </para>
///     <para>
///         When none of those folders holds a PlayStation executable, the same folders are searched again, nearest
///         first, for the main executable of a console port whose image carries the default item light: 1ST_READ.BIN
///         (Dreamcast) or default.xbe (Xbox). Only that light is read from it
///         (<see cref="PsxEngineProfile.ReadPort" />). The nearest folder holding one decides; a folder holding two
///         gives <see cref="PsxEngineProfile.Unknown" />. No other executable name is looked for here: Spider-Man for
///         Windows (SpideyPC.exe) and THPS for N-Gage do not carry the light. <see cref="FindExecutableKind" />, which
///         tells PlayStation files from the ports' for the clip frame rule, also knows SpideyPC.exe.
///     </para>
///     <para>
///         Profiles, and each file's answer to whether it names an archive, are kept in memory per path and read
///         again when the file's length or last write time changes. A source with no folder on disk, or no
///         executable, has <see cref="PsxEngineProfile.Unknown" />.
///     </para>
/// </remarks>
internal static class PsxEngineProfileResolver
{
    /// <summary>How many parent folders above the starting folder are searched.</summary>
    private const int MaximumParentLevels = 4;

    /// <summary>
    ///     Larger than any PlayStation or port executable read here (the largest, the Spider-Man Dreamcast
    ///     prototype's 1ST_READ.BIN, is 3,797,700 bytes); a bigger file is not read.
    /// </summary>
    private const long MaximumExecutableBytes = 4 * 1024 * 1024;

    /// <summary>The header of a game data archive; a folder holding one beside a same-named archive is a data folder.</summary>
    private const string ArchiveHeaderPattern = "*.HED";

    /// <summary>The extension of the archive a header describes.</summary>
    private const string ArchiveExtension = ".WAD";

    /// <summary>The main executables of the console ports read for the default item light: Dreamcast, then Xbox.</summary>
    private static readonly string[] PortExecutableNames = ["1ST_READ.BIN", "default.xbe"];

    /// <summary>The main executables of the console ports whose clip playback was not read: Dreamcast, Xbox, Windows.</summary>
    private static readonly string[] PortPlaybackExecutableNames = [.. PortExecutableNames, "SpideyPC.exe"];

    /// <summary>Profiles per executable path, and whether the file was read as a port's executable.</summary>
    private static readonly ConcurrentDictionary<(string Path, bool Port), CachedProfile> Profiles = new();

    private static readonly ConcurrentDictionary<string, CachedMatch> ArchiveNames = new(StringComparer.Ordinal);

    /// <summary>Lists archive headers whatever the case of their names.</summary>
    private static readonly EnumerationOptions AnyCase = new()
    {
        MatchCasing = MatchCasing.CaseInsensitive,
        AttributesToSkip = 0
    };

    /// <summary>Resolves the engine profile for a model source.</summary>
    /// <param name="source">A loose file, or a member of an archive on disk.</param>
    /// <param name="token">Cancels between folders and before the executable is read.</param>
    /// <returns>The profile of the disc's executable, or <see cref="PsxEngineProfile.Unknown" />.</returns>
    internal static PsxEngineProfile Resolve(AssetSource source, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(source);
        token.ThrowIfCancellationRequested();
        return FindStartFolder(source) is { } folder ? ResolveFromFolder(folder, token) : PsxEngineProfile.Unknown;
    }

    /// <summary>
    ///     Resolves the profile of the first executable found in a folder or one of its first four parents, or of
    ///     the nested game's own executable when the search passed a folder with its own archive pair. When none of
    ///     those folders holds a PlayStation executable, the nearest port executable gives the default light alone.
    /// </summary>
    /// <param name="folder">The folder that holds the model file or its archive.</param>
    /// <param name="token">Cancels between folders and before an executable is read.</param>
    /// <returns>The profile, or <see cref="PsxEngineProfile.Unknown" /> when no executable is found.</returns>
    internal static PsxEngineProfile ResolveFromFolder(string folder, CancellationToken token)
    {
        var executable = FindPlayStationExecutable(folder, token, out var passed, out var foundBootExecutable);
        if (foundBootExecutable)
        {
            return executable is null ? PsxEngineProfile.Unknown : ReadCached(executable, port: false, token);
        }

        // No PlayStation executable in any folder searched: a console port's executable gives the light alone.
        return FindPortExecutable(passed, token) is { } portExecutable
            ? ReadCached(portExecutable, port: true, token)
            : PsxEngineProfile.Unknown;
    }

    /// <summary>Finds the PlayStation executable that owns a source in the disc layout.</summary>
    internal static string? FindPlayStationExecutable(string folder, CancellationToken token) =>
        FindPlayStationExecutable(folder, token, out _, out _);

    private static string? FindPlayStationExecutable(string folder, CancellationToken token,
        out List<DirectoryInfo> passed, out bool foundBootExecutable)
    {
        passed = [];
        foundBootExecutable = false;
        var current = TryOpenFolder(folder);
        for (var level = 0; level <= MaximumParentLevels && current is not null; level++)
        {
            token.ThrowIfCancellationRequested();
            if (TryFindExecutable(current.FullName) is { } executable)
            {
                foundBootExecutable = true;
                var game = passed.FindIndex(static passedFolder => ArchivePairs(passedFolder).Length > 0);
                // The boot executable launches a game nested in its own folder; read that game's executable.
                return game < 0 ? executable : FindGameExecutable(passed[game], passed.Skip(game).Append(current), token);
            }

            passed.Add(current);
            current = current.Parent;
        }

        return null;
    }

    /// <summary>
    ///     Tells which kind of executable plays a model source, searching the folders <see cref="Resolve" /> searches
    ///     in the same order: a PlayStation executable in any of them first, then a console port's main executable.
    /// </summary>
    /// <param name="source">A loose file, or a member of an archive on disk.</param>
    /// <param name="token">Cancels between folders.</param>
    /// <returns>
    ///     The kind found, or <see cref="PsxEngineExecutable.None" /> when the source has no folder on disk or no
    ///     folder searched holds either kind.
    /// </returns>
    /// <remarks>
    ///     Unlike the profile search this also knows Spider-Man for Windows (SpideyPC.exe): it carries no default item
    ///     light, but it is a port whose clip playback was not read.
    /// </remarks>
    internal static PsxEngineExecutable FindExecutableKind(AssetSource source, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(source);
        token.ThrowIfCancellationRequested();
        var passed = new List<DirectoryInfo>();
        var current = FindStartFolder(source) is { } folder ? TryOpenFolder(folder) : null;
        for (var level = 0; level <= MaximumParentLevels && current is not null; level++)
        {
            token.ThrowIfCancellationRequested();
            if (TryFindExecutable(current.FullName) is not null)
            {
                return PsxEngineExecutable.PlayStation;
            }

            passed.Add(current);
            current = current.Parent;
        }

        return passed.Any(static folder => ListFiles(folder).Any(static file =>
                PortPlaybackExecutableNames.Contains(file.Name, StringComparer.OrdinalIgnoreCase)))
            ? PsxEngineExecutable.Port
            : PsxEngineExecutable.None;
    }

    /// <summary>The folder on disk that holds a loose file, or the outermost archive file a member belongs to.</summary>
    /// <param name="source">The model source.</param>
    /// <returns>The folder, or null when the source has no file on disk.</returns>
    private static string? FindStartFolder(AssetSource source)
    {
        var file = source is ArchiveAssetSource archive ? archive.Backend.ArchivePath : source.FileSystemPath;
        if (string.IsNullOrWhiteSpace(file))
        {
            return null;
        }

        try
        {
            return Path.GetDirectoryName(Path.GetFullPath(file));
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
        catch (PathTooLongException)
        {
            return null;
        }
    }

    private static DirectoryInfo? TryOpenFolder(string folder)
    {
        try
        {
            return new DirectoryInfo(folder);
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (PathTooLongException)
        {
            return null;
        }
    }

    private static string? TryFindExecutable(string folder)
    {
        try
        {
            return Directory.Exists(folder) ? PsxLevelNameInstall.FindExecutable(folder) : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The archives of a folder that have a header of the same name beside them, such as CD.WAD and CD.HED.</summary>
    /// <param name="folder">A folder the search passed.</param>
    /// <returns>The archive file names; none when the folder holds no pair or cannot be listed.</returns>
    private static string[] ArchivePairs(DirectoryInfo folder)
    {
        try
        {
            return
            [
                .. Directory.EnumerateFiles(folder.FullName, ArchiveHeaderPattern, AnyCase)
                    .Select(static header => Path.ChangeExtension(Path.GetFileName(header), ArchiveExtension))
                    .Where(archive => FileSystemAssetSource.FindRelativeFile(folder.FullName, archive) is not null)
            ];
        }
        catch (IOException)
        {
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Finds the one PlayStation executable that names a nested game's archive.</summary>
    /// <param name="game">The game's folder, which holds its archive pair.</param>
    /// <param name="folders">The game's folder, then each parent up to the boot executable's folder.</param>
    /// <param name="token">Cancels between folders and before a file is read.</param>
    /// <returns>The executable's path, or null when the nearest folder with a match has two, or no folder has one.</returns>
    private static string? FindGameExecutable(DirectoryInfo game, IEnumerable<DirectoryInfo> folders,
        CancellationToken token)
    {
        string[] references = [.. ArchivePairs(game).Select(archive => $"\\{game.Name}\\{archive}")];
        foreach (var folder in folders)
        {
            token.ThrowIfCancellationRequested();
            var matches = ListFiles(folder).Where(file => NamesArchive(file, references, token)).Take(2).ToArray();
            if (matches.Length > 0)
            {
                return matches.Length == 1 ? matches[0].FullName : null;
            }
        }

        return null;
    }

    /// <summary>Finds the one port executable in the nearest folder that holds any.</summary>
    /// <param name="folders">The folders the search passed, nearest first.</param>
    /// <param name="token">Cancels between folders.</param>
    /// <returns>The executable's path, or null when no folder holds one or the nearest that does holds two.</returns>
    private static string? FindPortExecutable(IEnumerable<DirectoryInfo> folders, CancellationToken token)
    {
        foreach (var folder in folders)
        {
            token.ThrowIfCancellationRequested();
            var matches = ListFiles(folder)
                .Where(static file => PortExecutableNames.Contains(file.Name, StringComparer.OrdinalIgnoreCase))
                .Take(2).ToArray();
            if (matches.Length > 0)
            {
                return matches.Length == 1 ? matches[0].FullName : null;
            }
        }

        return null;
    }

    private static FileInfo[] ListFiles(DirectoryInfo folder)
    {
        try
        {
            return folder.GetFiles();
        }
        catch (IOException)
        {
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Whether a file is a PlayStation executable whose image names one of a game's archives.</summary>
    /// <param name="file">A file in a folder the search passed.</param>
    /// <param name="references">The archives as the disc names them, such as <c>\SPIDEY\CD.WAD</c>.</param>
    /// <param name="token">Cancels before the file is read.</param>
    /// <returns>Whether it names one; false when it is too large, is not an executable or cannot be read.</returns>
    private static bool NamesArchive(FileInfo file, string[] references, CancellationToken token)
    {
        if (file.Length > MaximumExecutableBytes)
        {
            return false;
        }

        var key = file.FullName + "\n" + string.Join('\n', references);
        if (ArchiveNames.TryGetValue(key, out var cached) && cached.Length == file.Length &&
            cached.LastWriteTimeUtc == file.LastWriteTimeUtc)
        {
            return cached.Names;
        }

        token.ThrowIfCancellationRequested();
        if (ReadNamesArchive(file.FullName, references) is not { } names)
        {
            return false;
        }

        ArchiveNames[key] = new CachedMatch(file.Length, file.LastWriteTimeUtc, names);
        return names;
    }

    /// <summary>Reads a file and tests whether it is a PS-X EXE image naming one of the archives, ignoring case.</summary>
    /// <param name="path">The file's path.</param>
    /// <param name="references">The archives as the disc names them.</param>
    /// <returns>The answer, or null when the file cannot be read.</returns>
    private static bool? ReadNamesArchive(string path, string[] references)
    {
        try
        {
            using var input = File.OpenRead(path);
            var magic = new byte[8];
            if (input.ReadAtLeast(magic, magic.Length, throwOnEndOfStream: false) < magic.Length ||
                !PsxEngineProfile.HasMagic(magic))
            {
                return false;
            }

            var image = new byte[input.Length];
            input.Position = 0;
            input.ReadExactly(image);
            return references.Any(reference => ContainsIgnoringCase(image, Encoding.ASCII.GetBytes(reference)));
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Finds ASCII text in an image, ignoring case.</summary>
    /// <param name="image">The image.</param>
    /// <param name="text">The text, at least one byte.</param>
    /// <returns>Whether the image contains it.</returns>
    private static bool ContainsIgnoringCase(ReadOnlySpan<byte> image, ReadOnlySpan<byte> text)
    {
        var start = image.IndexOf(text[0]);
        while (start >= 0 && image.Length - start >= text.Length)
        {
            if (Ascii.EqualsIgnoreCase(image.Slice(start, text.Length), text))
            {
                return true;
            }

            var next = image[(start + 1)..].IndexOf(text[0]);
            start = next < 0 ? -1 : start + 1 + next;
        }

        return false;
    }

    /// <summary>Returns the cached profile of an executable, reading the file when it is new or has changed.</summary>
    /// <param name="executable">The executable's path.</param>
    /// <param name="port">
    ///     Whether it is a console port's executable, read for the default light alone
    ///     (<see cref="PsxEngineProfile.ReadPort" />) rather than as a PS-X EXE (<see cref="PsxEngineProfile.Read" />).
    /// </param>
    /// <param name="token">Cancels before the file is read.</param>
    /// <returns>The profile, or <see cref="PsxEngineProfile.Unknown" /> when the file cannot be read.</returns>
    private static PsxEngineProfile ReadCached(string executable, bool port, CancellationToken token)
    {
        try
        {
            var path = Path.GetFullPath(executable);
            var info = new FileInfo(path);
            var length = info.Length;
            var written = info.LastWriteTimeUtc;
            if (Profiles.TryGetValue((path, port), out var cached) && cached.Length == length &&
                cached.LastWriteTimeUtc == written)
            {
                return cached.Profile;
            }

            token.ThrowIfCancellationRequested();
            PsxEngineProfile profile;
            if (length > MaximumExecutableBytes)
            {
                profile = PsxEngineProfile.Unknown;
            }
            else
            {
                var image = File.ReadAllBytes(path);
                profile = port ? PsxEngineProfile.ReadPort(image) : PsxEngineProfile.Read(image);
            }

            Profiles[(path, port)] = new CachedProfile(length, written, profile);
            return profile;
        }
        catch (IOException)
        {
            return PsxEngineProfile.Unknown;
        }
        catch (UnauthorizedAccessException)
        {
            return PsxEngineProfile.Unknown;
        }
    }

    /// <summary>A profile with the executable's length and last write time when it was read.</summary>
    private readonly record struct CachedProfile(long Length, DateTime LastWriteTimeUtc, PsxEngineProfile Profile);

    /// <summary>Whether a file named an archive, with the file's length and last write time when it was read.</summary>
    private readonly record struct CachedMatch(long Length, DateTime LastWriteTimeUtc, bool Names);
}
