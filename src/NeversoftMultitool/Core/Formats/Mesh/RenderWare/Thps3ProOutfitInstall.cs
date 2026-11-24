using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>Bounds outfit asset lookups to the gameplay packages beside the selected roster.</summary>
internal sealed class Thps3ProOutfitInstall : IDisposable
{
    private const string ProfilePath = "scripts/skater_profile.qb";
    private readonly string? _dataDirectory;
    private readonly string? _packageDirectory;
    private readonly ArchiveAssetBackend? _wad;
    private readonly Dictionary<string, ArchiveAssetBackend?> _packages = new(StringComparer.OrdinalIgnoreCase);

    private Thps3ProOutfitInstall(string? dataDirectory, string? packageDirectory, ArchiveAssetBackend? wad = null)
        => (_dataDirectory, _packageDirectory, _wad) = (dataDirectory, packageDirectory, wad);

    internal static Thps3ProOutfitInstall Open(AssetSource profile)
    {
        if (profile is FileSystemAssetSource file && SamePath(file.EntryName, "skater_profile.qb") &&
            new FileInfo(file.FileSystemPath).Directory is { Parent: { } root } scripts && SamePath(scripts.Name, "scripts"))
        {
            if (SamePath(root.Name, "qb") && root.Parent is { } pre && SamePath(pre.Name, "pre"))
                return new Thps3ProOutfitInstall(pre.Parent?.FullName, pre.FullName);
            return new Thps3ProOutfitInstall(root.FullName, null);
        }
        if (profile is ArchiveAssetSource archived && SamePath(archived.Entry.FullName, ProfilePath))
        {
            var backend = archived.Backend;
            if (backend.Type == ArchiveAssetType.Wad && backend.FileSystem.Parent is null)
                return new Thps3ProOutfitInstall(null, null, backend);
            if (IsPre(backend) && backend.FileSystem.Parent is { Type: ArchiveAssetType.Wad } parent &&
                backend.DisplayPath.StartsWith(parent.DisplayPath + "::", StringComparison.Ordinal) &&
                SamePath(backend.DisplayPath[(parent.DisplayPath.Length + 2)..], "pre/qb.pre"))
                return new Thps3ProOutfitInstall(null, null, ArchiveAssetBackend.TryBorrowLegacy(parent));
            if (IsPre(backend) && backend.FileSystem.Parent is null && SamePath(Path.GetFileName(backend.ArchivePath), "qb.pre") &&
                new FileInfo(backend.ArchivePath).Directory is { } directory)
                return new Thps3ProOutfitInstall(SamePath(directory.Name, "pre") ? directory.Parent?.FullName : null,
                    directory.FullName);
        }
        throw new InvalidDataException($"Cannot locate the owning THPS3 PS2 installation for '{profile.DisplayName}'.");
    }

    internal byte[]? ReadPackage(string name, string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!_packages.TryGetValue(name, out var archive))
        {
            archive = OpenPackage(name, token);
            _packages.Add(name, archive);
        }
        if (archive is not null)
            return ReadMember(archive, path, token);
        var loose = FindPackageFile(Path.GetFileNameWithoutExtension(name) + "/" + path);
        return loose is null ? null : File.ReadAllBytes(loose);
    }

    internal byte[]? ReadLoose(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_wad is not null)
            return ReadMember(_wad, path, token);
        return _dataDirectory is not null && FileSystemAssetSource.FindRelativeFile(_dataDirectory, path) is { } loose
            ? File.ReadAllBytes(loose) : null;
    }

    private string? FindPackageFile(string path)
    {
        if (_packageDirectory is not null)
            return FileSystemAssetSource.FindRelativeFile(_packageDirectory, path);
        return _dataDirectory is null ? null : FileSystemAssetSource.FindRelativeFile(_dataDirectory, "pre/" + path);
    }

    private ArchiveAssetBackend? OpenPackage(string name, CancellationToken token)
    {
        ArchiveAssetBackend? package;
        if (_wad is not null)
        {
            var matches = Members(_wad, "pre/" + name);
            if (matches.Length == 0) return null;
            if (matches.Length != 1)
                throw new InvalidDataException($"Duplicate '{name}' packages in '{_wad.DisplayPath}'.");
            package = _wad.TryOpenNested(matches[0], token);
        }
        else
        {
            if (FindPackageFile(name) is not { } disk) return null;
            package = ArchiveAssetBackend.TryOpen(disk);
        }
        if (package is not null && IsPre(package)) return package;
        package?.FileSystem.Dispose();
        throw new InvalidDataException($"Could not read gameplay package '{name}' as a THPS3 PRE.");
    }

    private static byte[]? ReadMember(ArchiveAssetBackend archive, string path, CancellationToken token)
    {
        byte[]? found = null;
        foreach (var match in Members(archive, path))
        {
            token.ThrowIfCancellationRequested();
            var bytes = archive.ReadEntryBytes(match);
            // Retail cas_male.pre repeats some logo paths. Their content, not the table order, disambiguates them.
            if (found is not null && !bytes.AsSpan().SequenceEqual(found))
                throw new InvalidDataException($"Different assets named '{path}' in '{archive.DisplayPath}'.");
            found = bytes;
        }
        return found;
    }

    private static ArchiveEntry[] Members(ArchiveAssetBackend archive, string path)
        => archive.FindAllByName(path[(path.LastIndexOf('/') + 1)..])
            .Where(entry => SamePath(entry.FullName, path)).ToArray();

    private static bool SamePath(string path, string wanted)
        => path.Replace('\\', '/').TrimStart('/').Equals(wanted, StringComparison.OrdinalIgnoreCase);

    private static bool IsPre(ArchiveAssetBackend backend)
        => backend.Type is ArchiveAssetType.Pre or ArchiveAssetType.CompressedPre;

    public void Dispose()
    {
        foreach (var package in _packages.Values)
            package?.FileSystem.Dispose();
        _packages.Clear();
    }
}
