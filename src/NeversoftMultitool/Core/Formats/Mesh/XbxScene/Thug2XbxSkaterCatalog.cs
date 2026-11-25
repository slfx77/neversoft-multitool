// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.ArchiveFs;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Locates the two original THUG2 skater scripts within a single loose, extracted or packed owner.</summary>
internal sealed class Thug2XbxSkaterCatalog
{
    private const string Profile = "scripts/game/skater/skater_profile.qb";
    private const string Shop = "scripts/game/menu/skateshop.qb";
    private const string Extracted = "pre/qb_scripts/";
    private const string Package = "qb_scripts.prx";
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    private readonly string? _packagePath;

    internal enum Layout
    {
        Loose,
        ExtractedPre,
        PackedPrx
    }

    internal string DataDirectory { get; }
    internal Layout SourceLayout { get; }
    internal string ProfileSource { get; }
    internal string ShopSource { get; }
    internal string PhysicalSource => _packagePath ?? ProfileSource;
    internal IEnumerable<Thug2XbxSkaterRoster.Profile> FixedSkaters =>
        Menu.Where(profile => !profile.OpensPedMenu && (profile.IsPro || profile.IsSecret));

    internal Thug2XbxSkaterRoster.Profile? FindFixedSkater(string id) =>
        FixedSkaters.FirstOrDefault(profile => Names.Equals(profile.Id, id));
    internal IReadOnlyList<Thug2XbxSkaterRoster.Profile> Profiles { get; }
    internal IReadOnlyList<Thug2XbxSkaterRoster.Profile> Menu { get; }

    private Thug2XbxSkaterCatalog(string dataDirectory, Layout layout, AssetSource profiles, AssetSource shop, CancellationToken token)
    {
        _packagePath = (profiles as ArchiveAssetSource)?.Backend.ArchivePath;
        DataDirectory = dataDirectory;
        SourceLayout = layout;
        ProfileSource = profiles.DisplayName;
        ShopSource = shop.DisplayName;
        Profiles = Thug2XbxSkaterRoster.Read(profiles, shop, token);
        Menu = Profiles.Where(entry => !entry.Hidden).ToArray();
    }

    internal static Thug2XbxSkaterCatalog? Read(string input, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }
        try
        {
            var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
            if (File.Exists(path))
            {
                if (path.EndsWith(".qb", StringComparison.OrdinalIgnoreCase))
                {
                    return ReadSelectedScript(path, token);
                }
                // An explicitly selected package always uses its original members, even beside an extracted copy.
                if (!Names.Equals(Path.GetFileName(path), Package) && !Names.Equals(Path.GetFileName(path), "default.xbe"))
                {
                    return null;
                }
                return Thug2XbxPackedParkCatalog.FindScriptPackage(path) is { } packed ? ReadPackage(packed, token) : null;
            }
            var directory = new DirectoryInfo(path);
            if (!directory.Exists)
            {
                return null;
            }
            if (Names.Equals(directory.Name, "qb_scripts") && directory.Parent is { Parent: { } data } pre
                && Names.Equals(pre.Name, "pre") && Names.Equals(data.Name, "data"))
            {
                return ReadLoose(data.FullName, Extracted, true, token);
            }
            if (Names.Equals(directory.Name, "pre") && directory.Parent is { } parent && Names.Equals(parent.Name, "data"))
            {
                return ReadLoose(parent.FullName, Extracted, true, token)
                    ?? (Thug2XbxPackedParkCatalog.FindScriptPackage(path) is { } package ? ReadPackage(package, token) : null);
            }

            // Installed PC discs include two directory levels above Game. Only examine these known installation roots.
            var prefixes = Names.Equals(directory.Name, "data") ? new[] { "" }
                : new[] { "data/", "Game/data/", "Installed/Tony Hawk's Underground 2/Game/data/" };
            Thug2XbxSkaterCatalog? found = null;
            foreach (var prefix in prefixes)
            {
                token.ThrowIfCancellationRequested();
                var candidate = ReadLoose(path, prefix, false, token) ?? ReadLoose(path, prefix + Extracted, true, token);
                if (candidate is not null)
                {
                    if (found is not null)
                    {
                        return null;
                    }
                    found = candidate;
                }
            }
            return found ?? (Thug2XbxPackedParkCatalog.FindScriptPackage(path) is { } archive ? ReadPackage(archive, token) : null);
        }
        catch (Exception error) when (IsInputFailure(error))
        {
            return null;
        }
    }

    /// <summary>Reads exact, owner-relative QB paths with one physical package open for the duration of the callback.</summary>
    internal T? ReadScripts<T>(Func<Func<string, byte[]?>, T?> read, CancellationToken token = default) where T : class
    {
        ArgumentNullException.ThrowIfNull(read);
        token.ThrowIfCancellationRequested();
        if (_packagePath is { } package)
        {
            return Thug2XbxPrxPackage.Read(package, backend => read(relative =>
                ScriptPath(relative, token) is { } member ? Thug2XbxPackedParkCatalog.Unique(backend, member, token)?.ReadBytes() : null), token);
        }
        var prefix = SourceLayout == Layout.ExtractedPre ? Extracted : "";
        var result = read(relative => ScriptPath(relative, token) is { } member
            && FileSystemAssetSource.FindRelativeFile(DataDirectory, prefix + member) is { } path ? File.ReadAllBytes(path) : null);
        token.ThrowIfCancellationRequested();
        return result;
    }

    private static string? ScriptPath(string relative, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return AssetSource.NormalizeRelativeCompanionPath(relative) is { } member
            && member.StartsWith("scripts/", StringComparison.OrdinalIgnoreCase)
            && member.EndsWith(".qb", StringComparison.OrdinalIgnoreCase) ? member : null;
    }

    private static Thug2XbxSkaterCatalog? ReadSelectedScript(string path, CancellationToken token)
    {
        var file = new FileInfo(path);
        string relative;
        if (Names.Equals(file.Name, Path.GetFileName(Profile)))
        {
            relative = Profile;
        }
        else if (Names.Equals(file.Name, Path.GetFileName(Shop)))
        {
            relative = Shop;
        }
        else
        {
            return null;
        }
        var owner = file.Directory?.Parent?.Parent?.Parent;
        if (owner is null)
        {
            return null;
        }
        var data = owner;
        var extracted = Names.Equals(owner.Name, "qb_scripts") && owner.Parent is { } pre && Names.Equals(pre.Name, "pre");
        if (extracted)
        {
            data = owner.Parent!.Parent;
        }
        if (data is null || !Names.Equals(data.Name, "data"))
        {
            return null;
        }
        var prefix = extracted ? Extracted : "";
        var original = FileSystemAssetSource.FindRelativeFile(data.FullName, prefix + relative);
        return string.Equals(path, original, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
            ? ReadLoose(data.FullName, prefix, extracted, token) : null;
    }

    private static Thug2XbxSkaterCatalog? ReadLoose(string root, string prefix, bool extracted, CancellationToken token)
    {
        if (FileSystemAssetSource.FindRelativeFile(root, prefix + Profile) is not { } profile
            || FileSystemAssetSource.FindRelativeFile(root, prefix + Shop) is not { } shop)
        {
            return null;
        }
        // Compute the actual-cased Data directory from the admitted profile, preserving its selected generation.
        var owner = new FileInfo(profile).Directory!.Parent!.Parent!.Parent!;
        var data = extracted ? owner.Parent!.Parent! : owner;
        return new Thug2XbxSkaterCatalog(data.FullName, extracted ? Layout.ExtractedPre : Layout.Loose,
            new FileSystemAssetSource(profile), new FileSystemAssetSource(shop), token);
    }

    private static Thug2XbxSkaterCatalog? ReadPackage(string path, CancellationToken token) =>
        Thug2XbxPrxPackage.Read(path, backend => ReadArchive(backend, token, out _), token);

    internal static Thug2XbxSkaterCatalog? ReadArchive(ArchiveAssetBackend backend, CancellationToken token,
        out ArchiveAssetSource? profile)
    {
        token.ThrowIfCancellationRequested();
        profile = null;
        if (!Thug2XbxPrxPackage.IsPhysical(backend) || !Names.Equals(Path.GetFileName(backend.ArchivePath), Package) ||
            Thug2XbxPackedParkCatalog.FindScriptPackage(backend.ArchivePath) is not { } package ||
            !Thug2XbxPrxPackage.Matches(backend, package))
        {
            return null;
        }

        try
        {
            profile = Thug2XbxPackedParkCatalog.Unique(backend, Profile, token);
            var shop = Thug2XbxPackedParkCatalog.Unique(backend, Shop, token);
            return profile is not null && shop is not null
                ? new Thug2XbxSkaterCatalog(new FileInfo(package).Directory!.Parent!.FullName, Layout.PackedPrx, profile, shop, token)
                : null;
        }
        catch (Exception error) when (IsInputFailure(error))
        {
            profile = null;
            return null;
        }
    }

    private static bool IsInputFailure(Exception error) =>
        (error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException
            or NotSupportedException or OverflowException or IndexOutOfRangeException) && ArchiveFileSystem.IsUnmarkedInputFailure(error);
}

internal sealed record Thug2XbxSkaterSelection(Thug2XbxSkaterCatalog Catalog, Thug2XbxSkaterRoster.Profile Profile);
