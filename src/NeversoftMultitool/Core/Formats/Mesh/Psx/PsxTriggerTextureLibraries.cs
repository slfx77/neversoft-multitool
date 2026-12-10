// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Texture.Psx;
using NeversoftMultitool.Core.Formats.Trg;

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>
///     Finds the texture libraries a level's trigger script loads ahead of a
///     model region, in the order the engine loads them.
///     <para>
///         The engine keeps ONE texture table for everything loaded. The boot
///         script (<c>Trig_InitialParseTRGFile</c> runs AUTOEXEC, or AUTOEXEC2
///         instead of it for two players) loads files through
///         <c>ExecuteCommandList</c>: <c>0x7E SpoolIn</c> calls
///         <c>Spool_PSX</c> for a regular region, <c>0x80 SpoolEnv</c> for the
///         environment, and <c>0x8E SetObjFile</c> names the object bank. The
///         spool queue is first in, first out, and <c>ProcessNewPSX</c> finishes
///         one file (uploading its textures before <c>M3dInit_ParsePSX</c>
///         bakes them into the faces) before the next starts.
///         <c>Spool_LoadTexturesToVRAM</c> skips a checksum that is already in
///         VRAM, so the first file loaded wins. The engine never derives a
///         library from a file name: Spider-Man's <c>dem4_t.trg</c> loads
///         <c>L5A5_L</c> for <c>DEM4_G</c>, and <c>lfa10_t</c>..<c>lfa18_t</c>
///         each load their own library ahead of the shared <c>LFA1_O</c>.
///     </para>
///     <para>
///         A region belongs to a level when a boot script names it through
///         <c>0x80</c> or <c>0x8E</c>; characters, which are only loaded with
///         <c>0x7E</c>, do not. The libraries are the <c>0x7E</c> files the same
///         script loads before the region, kept only when the file holds
///         textures and no models (the shape every shipped library has: zero
///         objects and zero models in its header). A region shared by several
///         levels takes every owning trigger in the folder, sorted by name;
///         triggers that also own the source being converted come first, so a
///         bank converted with its level takes that level's library first.
///     </para>
///     <para>
///         A bank no boot script names is selected by a later node: a restart,
///         whose commands <c>Trig_ExecuteRestart</c> runs once the boot script
///         is done, or a node the player reaches. Its libraries are the files
///         loaded when that node spools the bank: with a single boot script,
///         the ones the boot script left loaded, then the ones the node loads
///         before the bank, less any the node spools out (<c>0x7F</c>) first.
///         Apocalypse's warehouse boots with <c>INT_LIB</c> and <c>WH_LIB</c>;
///         its restart <c>Re_WH_Start</c> then spools <c>WH_Obj</c>, and the
///         interior's nodes spool out <c>WH_LIB</c> and spool in
///         <c>INT2_LIB</c> and <c>INT3_LIB</c> ahead of <c>INT_Obj</c>. With two
///         boot scripts the player count decides which ran, so only the node's
///         own files count.
///     </para>
///     <para>
///         An extracted late-PS1 tree names a file the HED dictionary did not
///         know by its hash (<see cref="PsxHedNameAlias" />): THPS3's
///         two-player bank <c>aaair2o</c> and library <c>aaair2l</c> are
///         <c>98CAEB0D.dat</c> and <c>E4287272.dat</c>. A region and a library
///         are found under that name when their own is absent.
///     </para>
/// </summary>
internal static class PsxTriggerTextureLibraries
{
    private const string TriggerSuffix = "_t.trg";
    private const string RegionExtension = ".psx";
    private const int LibraryHeaderLength = 16;

    private static readonly ConcurrentDictionary<string, FileSystemIndex> FileSystemIndexes =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly ConditionalWeakTable<ArchiveAssetBackend,
        ConcurrentDictionary<string, Lazy<IReadOnlyList<TriggerSpools>>>> ArchiveIndexes = new();

    /// <summary>
    ///     Returns the companion names (<c>NAME.psx</c>, or a library's hash
    ///     alias) of the texture libraries the owning triggers load ahead of
    ///     <paramref name="fileName" />, first loaded first, or an empty list
    ///     when no trigger owns the region.
    /// </summary>
    /// <param name="source">The source whose folder holds the region and its triggers.</param>
    /// <param name="fileName">The model region being textured (the source itself or a companion of it).</param>
    internal static IReadOnlyList<string> FindLibraryNames(AssetSource source, string fileName)
    {
        var region = Path.GetFileNameWithoutExtension(fileName);
        if (region.Length == 0)
        {
            return [];
        }

        var context = Path.GetFileNameWithoutExtension(source.EntryName);
        var triggers = LoadTriggers(source, region, context);
        region = RegionNamed(triggers, region, Path.GetFileName(fileName));
        var preferContext = context.Length > 0 && !context.Equals(region, StringComparison.OrdinalIgnoreCase);
        var owners = triggers
            .Where(trigger => trigger.SpooledBefore.ContainsKey(region))
            .OrderBy(trigger => preferContext && trigger.SpooledBefore.ContainsKey(context) ? 0 : 1)
            .ToList();
        if (owners.Count == 0)
        {
            return [];
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var libraries = new List<string>();
        foreach (var owner in owners)
        {
            foreach (var spooled in owner.SpooledBefore[region])
            {
                if (seen.Add(spooled) && ResolveLibrary(source, spooled + RegionExtension) is { } libraryName)
                {
                    libraries.Add(libraryName);
                }
            }
        }

        return libraries;
    }

    /// <summary>
    ///     The region a trigger names for the file: its own name, or the region whose hash alias the file is.
    /// </summary>
    /// <param name="triggers">The folder's triggers.</param>
    /// <param name="region">The file's name without its extension.</param>
    /// <param name="fileName">The file's name.</param>
    private static string RegionNamed(IReadOnlyList<TriggerSpools> triggers, string region, string fileName)
    {
        if (!Path.GetExtension(fileName).Equals(".dat", StringComparison.OrdinalIgnoreCase)
            || triggers.Any(trigger => trigger.SpooledBefore.ContainsKey(region)))
        {
            return region;
        }

        return triggers
            .SelectMany(static trigger => trigger.SpooledBefore.Keys)
            .FirstOrDefault(owned => PsxHedNameAlias.For(owned + RegionExtension)
                .Equals(fileName, StringComparison.OrdinalIgnoreCase)) ?? region;
    }

    /// <summary>The name a library is found under: its own, or its hash alias when no file has its own name.</summary>
    /// <param name="source">The source whose folder holds the library.</param>
    /// <param name="libraryName">The library's name as the trigger spells it.</param>
    /// <returns>The companion name to read, or null when the file is not a texture library.</returns>
    private static string? ResolveLibrary(AssetSource source, string libraryName)
    {
        switch (IsTextureLibrary(source, libraryName))
        {
            case true:
                return libraryName;
            case false:
                return null;
        }

        var alias = PsxHedNameAlias.For(libraryName);
        return IsTextureLibrary(source, alias) == true ? alias : null;
    }

    /// <summary>
    ///     Lists the boot-script ownership of every trigger in the source's
    ///     folder. A source that cannot list its folder offers the triggers
    ///     named after the region's and the converted source's level instead.
    /// </summary>
    private static IReadOnlyList<TriggerSpools> LoadTriggers(AssetSource source, string region, string context)
    {
        if (source is ArchiveAssetSource archive)
        {
            return LoadArchiveTriggers(archive);
        }

        if (source.FileSystemPath is { } path)
        {
            return LoadFileSystemTriggers(path);
        }

        // A source that lists its neighbours itself (a tile's observed source) reads the same triggers through it.
        var listed = source.ListCompanions(TriggerSuffix);
        if (listed.Count > 0)
        {
            return ReadAll(listed.Select(name => (name, (Func<byte[]>)(() =>
                source.TryReadCompanion(name) ?? throw new FileNotFoundException("The listed trigger is gone.", name)))));
        }

        var triggers = new List<TriggerSpools>();
        var levelStems = new[] { LevelStem(context), LevelStem(region) }
            .Where(static stem => stem.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var levelStem in levelStems)
        {
            var trigger = PsxLevelObjectPlacementResolver.TryLoadTriggerCompanion(source, levelStem);
            if (trigger != null)
            {
                triggers.Add(new TriggerSpools(levelStem + TriggerSuffix, PsxTriggerSpoolWalk.ReadSpools(trigger)));
            }
        }

        return triggers;
    }

    /// <summary>The level stem a trigger is named after: the region without its <c>_g</c>/<c>_o</c> suffix.</summary>
    private static string LevelStem(string stem)
    {
        return stem.Length > 2
               && (stem.EndsWith("_g", StringComparison.OrdinalIgnoreCase)
                   || stem.EndsWith("_o", StringComparison.OrdinalIgnoreCase))
            ? stem[..^2]
            : stem;
    }

    private static IReadOnlyList<TriggerSpools> LoadFileSystemTriggers(string path)
    {
        string directory;
        FileInfo[] files;
        string fingerprint;
        try
        {
            if (Path.GetDirectoryName(Path.GetFullPath(path)) is not { } found || !Directory.Exists(found))
            {
                return [];
            }

            directory = found;
            files = new DirectoryInfo(directory)
                .EnumerateFiles("*" + TriggerSuffix,
                    new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive })
                .OrderBy(static file => file.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(static file => file.Name, StringComparer.Ordinal)
                .ToArray();
            fingerprint = BuildFingerprint(files);
        }
        catch (Exception ex) when (ex is IOException
                                       or UnauthorizedAccessException
                                       or ArgumentException
                                       or NotSupportedException)
        {
            return [];
        }

        if (files.Length == 0)
        {
            return [];
        }

        // Re-read only when a trigger in the folder was added, removed or
        // rewritten, so batch conversions parse each folder's triggers once.
        return FileSystemIndexes.AddOrUpdate(
            directory,
            _ => CreateFileSystemIndex(files, fingerprint),
            (_, cached) => cached.Fingerprint.Equals(fingerprint, StringComparison.Ordinal)
                ? cached
                : CreateFileSystemIndex(files, fingerprint)).Triggers.Value;
    }

    private static string BuildFingerprint(IEnumerable<FileInfo> files)
    {
        var fingerprint = new StringBuilder();
        foreach (var file in files)
        {
            fingerprint.Append(file.Name.Length)
                .Append(':')
                .Append(file.Name)
                .Append('|')
                .Append(file.Length)
                .Append('|')
                .Append(file.LastWriteTimeUtc.Ticks)
                .Append('\n');
        }

        return fingerprint.ToString();
    }

    private static FileSystemIndex CreateFileSystemIndex(FileInfo[] files, string fingerprint)
    {
        return new FileSystemIndex(
            fingerprint,
            new Lazy<IReadOnlyList<TriggerSpools>>(
                () => ReadAll(files.Select(static file => (file.Name, (Func<byte[]>)(() => File.ReadAllBytes(file.FullName))))),
                LazyThreadSafetyMode.ExecutionAndPublication));
    }

    private static IReadOnlyList<TriggerSpools> LoadArchiveTriggers(ArchiveAssetSource archive)
    {
        var backend = archive.Backend;
        var directories = ArchiveIndexes.GetValue(
            backend,
            static _ => new ConcurrentDictionary<string, Lazy<IReadOnlyList<TriggerSpools>>>(
                StringComparer.OrdinalIgnoreCase));
        return directories.GetOrAdd(
            GetArchiveDirectory(archive.Entry),
            directory => new Lazy<IReadOnlyList<TriggerSpools>>(
                () => ReadAll(backend.Entries
                    .Where(entry => GetArchiveBasename(entry).EndsWith(TriggerSuffix, StringComparison.OrdinalIgnoreCase)
                                    && GetArchiveDirectory(entry).Equals(directory, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(static entry => GetArchiveBasename(entry), StringComparer.OrdinalIgnoreCase)
                    .ThenBy(static entry => GetArchiveBasename(entry), StringComparer.Ordinal)
                    .Select(entry => (GetArchiveBasename(entry), (Func<byte[]>)(() => backend.ReadEntryBytes(entry))))),
                LazyThreadSafetyMode.ExecutionAndPublication)).Value;
    }

    private static List<TriggerSpools> ReadAll(IEnumerable<(string Name, Func<byte[]> Read)> triggers)
    {
        var result = new List<TriggerSpools>();
        foreach (var (name, read) in triggers)
        {
            try
            {
                using var stream = new MemoryStream(read(), false);
                using var reader = new BinaryReader(stream);
                result.Add(new TriggerSpools(name, PsxTriggerSpoolWalk.ReadSpools(TrgFile.Parse(reader, name))));
            }
            catch (Exception ex)
            {
                // A trigger only adds libraries; one that cannot be read
                // leaves its regions to the file-name rule.
                Debug.WriteLine($"Unable to read optional PSX trigger '{name}' for texture libraries: {ex.Message}");
            }
        }

        return result;
    }

    /// <summary>
    ///     A library holds textures and nothing else: its header has zero
    ///     objects and zero models. Only the 16-byte header is read.
    /// </summary>
    /// <returns>Whether the file is a library, or null when the source holds no file of that name.</returns>
    private static bool? IsTextureLibrary(AssetSource source, string libraryName)
    {
        try
        {
            var header = source.TryReadCompanionPrefix(libraryName, LibraryHeaderLength);
            if (header == null)
            {
                return null;
            }

            return header.Length >= LibraryHeaderLength
                   && PsxLibrary.IsValidMagic(header[..4])
                   && BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8)) == 0
                   && BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12)) == 0;
        }
        catch (Exception ex) when (ex is IOException
                                       or InvalidDataException
                                       or UnauthorizedAccessException
                                       or ArgumentException
                                       or NotSupportedException)
        {
            return false;
        }
    }

    private static string GetArchiveDirectory(ArchiveEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(entry.Directory))
        {
            return entry.Directory.Replace('\\', '/').Trim('/');
        }

        var normalized = entry.Name.Replace('\\', '/');
        var separator = normalized.LastIndexOf('/');
        return separator < 0 ? string.Empty : normalized[..separator].Trim('/');
    }

    private static string GetArchiveBasename(ArchiveEntry entry)
    {
        var normalized = entry.Name.Replace('\\', '/');
        var separator = normalized.LastIndexOf('/');
        return separator < 0 ? normalized : normalized[(separator + 1)..];
    }

    /// <summary>One trigger's boot-script ownership: region name to the files loaded before it.</summary>
    private sealed record TriggerSpools(
        string TriggerName,
        IReadOnlyDictionary<string, IReadOnlyList<string>> SpooledBefore);

    private sealed record FileSystemIndex(
        string Fingerprint,
        Lazy<IReadOnlyList<TriggerSpools>> Triggers);
}
