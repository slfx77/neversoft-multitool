// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>The fifteen standard THUG2 Xbox park packages selected by the original packed English menu.</summary>
internal static class Thug2XbxPackedParkCatalog
{
    private const string ScriptPackage = "qb_scripts.prx";
    private const string LevelScript = "scripts/game/Levels.qb";
    private const string MenuScript = "scripts/game/menu/gamemenu_levelselect.qb";
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly StringComparer Paths = OperatingSystem.IsWindows() ? Names : StringComparer.Ordinal;

    internal sealed record Park(string Name, string LevelStem, string StructureName, string SkyStem,
        string ScenePackagePath, string? CollisionPackagePath, string? ArtworkPath, int MenuIndex) : IThug2XbxPark
    {
        public bool IsNetworkVariant => false;
        public string SceneMemberPath => $"levels/{LevelStem}/{LevelStem}.scn.xbx";
        public string SkyMemberPath => $"levels/{SkyStem}/{SkyStem}.scn.xbx";
        internal string LevelTextureMemberPath => $"levels/{LevelStem}/{LevelStem}.tex.xbx";
        internal string SkyTextureMemberPath => $"levels/{SkyStem}/{SkyStem}.tex.xbx";
        public string CollisionMemberPath => $"levels/{LevelStem}/{LevelStem}.col.xbx";
    }

    internal sealed record Resolved(Park Park, ArchiveAssetSource LevelSource, ArchiveAssetSource SkySource,
        ArchiveAssetSource LevelTextureSource, ArchiveAssetSource SkyTextureSource);

    /// <summary>Locates the single original script package under the selected Xbox data/pre directory.</summary>
    internal static string? FindScriptPackage(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }
        try
        {
            var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
            var directory = new DirectoryInfo(path);
            if (File.Exists(path))
            {
                var file = new FileInfo(path);
                if (file.Directory is not { } parent)
                {
                    return null;
                }
                if (Names.Equals(file.Name, "default.xbe"))
                {
                    return IsThug2Executable(path) ? FileSystemAssetSource.FindRelativeFile(parent.FullName, "data/pre/" + ScriptPackage) : null;
                }
                if (!(Names.Equals(file.Name, ScriptPackage) || SceneStem(file.Name) is not null)
                    || !IsPreDirectory(parent))
                {
                    return null;
                }
                directory = parent;
            }
            if (!directory.Exists)
            {
                return null;
            }
            if (IsPreDirectory(directory))
            {
                var match = FileSystemAssetSource.FindRelativeFile(directory.Parent!.Parent!.FullName, "data/pre/" + ScriptPackage);
                return match is not null && Paths.Equals(Path.GetDirectoryName(match), directory.FullName) ? match : null;
            }
            return FileSystemAssetSource.FindRelativeFile(directory.FullName,
                Names.Equals(directory.Name, "data") ? "pre/" + ScriptPackage : "data/pre/" + ScriptPackage);
        }
        catch (Exception error) when (IsSourceFailure(error)) { return null; }
    }

    /// <summary>Lists detached descriptors. Only the current candidate package is open while checking its four members.</summary>
    internal static IReadOnlyList<Park> Read(string input, CancellationToken token = default) => Read(input, null, token);

    /// <summary>Skips a park already represented by an admitted scene from the same installation.</summary>
    internal static IReadOnlyList<Park> Read(string input, IReadOnlySet<string>? represented, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (FindScriptPackage(input) is not { } scripts)
        {
            return [];
        }
        var selected = File.Exists(input) ? SceneStem(Path.GetFileName(input)) : null;
        var parks = new List<Park>();
        foreach (var (index, entry) in ReadMenu(scripts, token).Index())
        {
            token.ThrowIfCancellationRequested();
            if ((selected != null && !Names.Equals(entry.LevelName, selected)) || represented?.Contains(entry.LevelName) == true)
            {
                continue;
            }
            try
            {
                var park = Describe(scripts, entry, index);
                if (park is not null && Thug2XbxPrxPackage.Read(park.ScenePackagePath,
                    backend => Bind(park, backend, token) is not null ? park : null, token) is { } admitted)
                {
                    parks.Add(admitted);
                }
            }
            catch (Exception error) when (IsSourceFailure(error))
            {
                // An inaccessible sibling only removes the park it owns.
            }
        }
        return parks;
    }

    /// <summary>Binds an admitted descriptor to the caller's exact scene package and entry table.</summary>
    internal static ArchiveAssetSource? FindMain(Park park, ArchiveAssetBackend scenePackage, CancellationToken token = default)
        => Bind(park, scenePackage, token)?.LevelSource;

    /// <summary>Looks up the optional collision in its separately owned PRX.</summary>
    internal static ArchiveAssetSource? FindCollision(Park park, ArchiveAssetBackend collisionPackage, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        return park.CollisionPackagePath is { } path && Thug2XbxPrxPackage.Matches(collisionPackage, path)
            ? Unique(collisionPackage, park.CollisionMemberPath, token) : null;
    }

    /// <summary>Recognizes the main and sky namespace even when a selected Xbox installation has a damaged companion.</summary>
    internal static bool IsCanonicalSceneCandidate(ArchiveAssetSource source, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var backend = source.Backend;
        if (!Thug2XbxPrxPackage.IsPhysical(backend) || SceneStem(Path.GetFileName(backend.ArchivePath)) is not { } stem
            || new FileInfo(backend.ArchivePath).Directory is not { } pre || !IsPreDirectory(pre))
        {
            return false;
        }
        var member = source.Entry.FullName.Replace('\\', '/');
        if (!Names.Equals(member, $"levels/{stem}/{stem}.scn.xbx")
            && !Names.Equals(member, $"levels/{stem}_sky/{stem}_sky.scn.xbx"))
        {
            return false;
        }
        try
        {
            if (OptionalFile(pre.Parent!.Parent!.FullName, "default.xbe") is { } executable && IsThug2Executable(executable))
            {
                return true;
            }
            return FindScriptPackage(pre.FullName) is { } scripts && ReadScripts(scripts, token) is not null;
        }
        catch (Exception error) when (IsSourceFailure(error)) { return false; }
    }

    /// <summary>Identifies one borrowed archive member as the menu-selected main without reopening the scene PRX.</summary>
    internal static bool TryResolve(ArchiveAssetSource main, out Resolved? scene, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (SceneStem(Path.GetFileName(main.Backend.ArchivePath)) is { } stem
            && Names.Equals(main.Entry.FullName.Replace('\\', '/'), $"levels/{stem}/{stem}.scn.xbx")
            && TryResolvePackage(main.Backend, out var resolved, token) && resolved is not null
            && ReferenceEquals(resolved.LevelSource.Entry, main.Entry))
        {
            scene = resolved with { LevelSource = main };
            return true;
        }
        scene = null;
        return false;
    }

    /// <summary>Resolves an already-open physical package. All four returned sources borrow the same owner.</summary>
    internal static bool TryResolvePackage(ArchiveAssetBackend scenePackage, out Resolved? scene, CancellationToken token = default)
    {
        scene = null;
        token.ThrowIfCancellationRequested();
        if (!Thug2XbxPrxPackage.IsPhysical(scenePackage) || SceneStem(Path.GetFileName(scenePackage.ArchivePath)) is not { } stem
            || new FileInfo(scenePackage.ArchivePath).Directory is not { } pre || !IsPreDirectory(pre)
            || FindScriptPackage(pre.FullName) is not { } scripts)
        {
            return false;
        }
        try
        {
            foreach (var (index, entry) in ReadMenu(scripts, token).Index())
            {
                token.ThrowIfCancellationRequested();
                if (Names.Equals(entry.LevelName, stem) && Describe(scripts, entry, index, scenePackage.ArchivePath) is { } park)
                {
                    scene = Bind(park, scenePackage, token);
                    return scene != null;
                }
            }
        }
        catch (Exception error) when (IsSourceFailure(error)) { }
        return false;
    }

    private static bool IsPreDirectory(DirectoryInfo directory) => Names.Equals(directory.Name, "pre")
        && directory.Parent is { Parent: not null } data && Names.Equals(data.Name, "data");

    private static bool IsThug2Executable(string path)
    {
        try { return HasThug2TitleId(path); }
        catch (Exception error) when (IsSourceFailure(error)) { return false; }
    }

    private static bool HasThug2TitleId(string path)
    {
        // In the retail XBE, the certificate's title ID is 0x4156003C ("THUG 2").
        using var stream = File.OpenRead(path);
        Span<byte> header = stackalloc byte[0x11c];
        if (stream.Length < header.Length)
        {
            return false;
        }
        stream.ReadExactly(header);
        if (!header[..4].SequenceEqual("XBEH"u8))
        {
            return false;
        }
        var imageBase = BinaryPrimitives.ReadUInt32LittleEndian(header[0x104..]);
        var certificate = BinaryPrimitives.ReadUInt32LittleEndian(header[0x118..]);
        var offset = (long)certificate - imageBase;
        if (offset < 0 || offset > stream.Length - 12)
        {
            return false;
        }
        stream.Position = offset + 8;
        stream.ReadExactly(header[..4]);
        return BinaryPrimitives.ReadUInt32LittleEndian(header) == 0x4156003C;
    }

    private static string? SceneStem(string file)
    {
        const string suffix = "scn.prx";
        if (!file.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        var stem = file[..^suffix.Length];
        return Thug2XbxLevelManifest.IsShippingStem(stem) ? stem : null;
    }

    private static IReadOnlyList<Thug2Ps2LevelManifest.Entry> ReadMenu(string path, CancellationToken token)
    {
        try
        {
            return ReadScripts(path, token)?.ReadMenu(token) ?? [];
        }
        catch (Exception error) when (IsSourceFailure(error)) { return []; }
    }

    private static Thug2XbxLevelScripts? ReadScripts(string path, CancellationToken token) =>
        Thug2XbxPrxPackage.Read(path, backend =>
            Unique(backend, LevelScript, token) is { } levels && Unique(backend, MenuScript, token) is { } menu
                ? Thug2XbxLevelScripts.ReadPacked(levels, menu, token) : null, token);

    private static Park? Describe(string scripts, Thug2Ps2LevelManifest.Entry entry, int index, string? retainedScene = null)
    {
        var pre = Path.GetDirectoryName(scripts)!;
        if (entry.Definition.DisplayName is not { } name)
        {
            return null;
        }
        var file = Path.ChangeExtension(entry.ScenePreName, ".prx");
        var scene = FileSystemAssetSource.FindRelativeFile(pre, file);
        // A retained root stays authoritative after unlink. Ambiguous or linked current children cannot stand in for it.
        if (scene == null && retainedScene != null && !Directory.EnumerateFiles(pre).Any(path => Names.Equals(Path.GetFileName(path), file)))
        {
            var retained = new FileInfo(retainedScene);
            if (Paths.Equals(retained.DirectoryName, pre) && Names.Equals(retained.Name, file))
            {
                scene = retained.FullName;
            }
        }
        if (scene == null)
        {
            return null;
        }
        var collision = OptionalFile(pre, Path.ChangeExtension(entry.CollisionPreName, ".prx"));
        var art = entry.Definition.LoadingScreen is { } image
            ? OptionalFile(Directory.GetParent(pre)!.FullName, $"images/{image}.img.xbx") : null;
        return new(name, entry.LevelName, entry.StructureName, entry.SkyName, scene, collision, art, index);
    }

    private static string? OptionalFile(string directory, string relative)
    {
        try { return FileSystemAssetSource.FindRelativeFile(directory, relative); }
        catch (Exception error) when (IsSourceFailure(error)) { return null; }
    }

    private static Resolved? Bind(Park park, ArchiveAssetBackend backend, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Thug2XbxPrxPackage.Matches(backend, park.ScenePackagePath) && Unique(backend, park.SceneMemberPath, token) is { } main
            && Unique(backend, park.SkyMemberPath, token) is { } sky
            && Unique(backend, park.LevelTextureMemberPath, token) is { } mainTexture
            && Unique(backend, park.SkyTextureMemberPath, token) is { } skyTexture
            ? new(park, main, sky, mainTexture, skyTexture) : null;
    }

    /// <summary>Finds one nonempty member by its full archive-relative path.</summary>
    internal static ArchiveAssetSource? Unique(ArchiveAssetBackend backend, string member, CancellationToken token)
    {
        ArchiveEntry? found = null;
        foreach (var entry in backend.FindAllByName(Path.GetFileName(member)))
        {
            token.ThrowIfCancellationRequested();
            if (!Names.Equals(entry.FullName.Replace('\\', '/'), member))
            {
                continue;
            }
            if (found is not null || entry.Size <= 0)
            {
                return null;
            }
            found = entry;
        }
        return found is null ? null : new ArchiveAssetSource(backend, found);
    }


    private static bool IsSourceFailure(Exception error) =>
        error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException
            or NotSupportedException or OverflowException or IndexOutOfRangeException or KeyNotFoundException
        && ArchiveFileSystem.IsUnmarkedInputFailure(error);
}
