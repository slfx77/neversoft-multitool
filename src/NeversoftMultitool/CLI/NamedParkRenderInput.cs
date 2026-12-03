// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.CLI;

/// <summary>Resolves a named park capture to the authored main scene listed by mesh level.</summary>
internal static class NamedParkRenderInput
{
    internal static bool IsCandidate(string path, CancellationToken token = default) =>
        FindThps4Manifest(path) != null || Thug2XbxParkCatalog.FindManifest(path) != null
        || Thug2XbxPackedParkCatalog.FindScriptPackage(path) != null || P8Ps3ParkSource.FindPackages(path).Count != 0
        || P8XenParkSource.HasOwnedPark(path, token) || ProvingGroundXenParkSource.FindPackage(path) is not null
        || ProvingGroundPs3ParkSource.FindOwnedPackages(path, token).Any();

    internal static bool IsPspCandidate(string path) => PspRemixParkCatalog.FindLooseSource(path) is not null ||
        PspRemixParkCatalog.FindDisc(path) is not null;

    internal static bool IsNdsFolderCandidate(string path, CancellationToken token) =>
        Directory.Exists(path) && NdsLevelExportCommand.FindCartridges(path, token).Length != 0;

    internal static bool IsScenePackage(string path, CancellationToken token = default) =>
        File.Exists(path) && (P8XenParkSource.HasOwnedPark(path, token) || ProvingGroundXenParkSource.FindPackage(path) is not null ||
        P8Ps3ParkSource.TryGetPark(Path.GetFileName(path), out _, out _) ||
        (ProvingGroundPs3ParkSource.TryGetRegion(Path.GetFileName(path), out _, out _) &&
            ProvingGroundPs3ParkSource.FindOwnedPackages(path, token).Any()) ||
        path.EndsWith("scn.prx", StringComparison.OrdinalIgnoreCase) && Thug2XbxPackedParkCatalog.FindScriptPackage(path) != null);

    internal static bool IsThps4Scene(string path) => path.EndsWith(Thps4PcDatSceneFile.SceneSuffix, StringComparison.OrdinalIgnoreCase)
        && Thps4PcDatSceneFile.IsCandidateFileName(path);

    private static string? FindThps4Manifest(string path)
    {
        if (IsThps4Scene(path) && File.Exists(path))
        {
            var levels = new FileInfo(path).Directory?.Parent;
            return levels?.Parent is { } data && levels.Name.Equals("levels", StringComparison.OrdinalIgnoreCase)
                ? Thps4PcParkCatalog.FindManifest(data.FullName) : null;
        }
        return Thps4PcParkCatalog.FindManifest(path);
    }

    /// <summary>Returns the selected source and its owner to be retained through renderer retirement.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000",
        Justification = "The caller receives the original source owner; failed PRX admission retires or retains it before rethrowing.")]
    internal static (AssetSource Scene, MeshRenderArchiveInput? Archive, MediaInputOwner Inputs, PspRemixParkCatalog.Park? Psp) Open(
        string path, string? name, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Ps3ParkCommand.TryOpenRender(path, name, token) is { } ps3)
        {
            return ps3;
        }
        if (P8XenParkCommand.TryOpenRender(path, name, token) is { } xbox)
        {
            var archive = MeshRenderArchiveInput.Adopt(xbox, token);
            return (xbox, archive, new MediaInputOwner(archive), null);
        }
        if (ProvingGroundXenParkSource.TryOpen(path, token) is { } lounge)
        {
            return OpenXenPark(lounge, ProvingGroundXenParkSource.Name, ProvingGroundXenParkSource.Zone, name, token);
        }
        var parks = LevelMeshCommand.FindXbxParks(FindThps4Manifest(path) ?? path, token) ?? [];
        if (parks.Length == 0 && IsPspCandidate(path))
        {
            return OpenPsp(path, name, token);
        }
        var park = Select(path, name, parks);
        if (park.Package is { } package)
        {
            var archive = MeshRenderArchiveInput.Open(package.ScenePackagePath, package.SceneMemberPath, CliHelp.Catalog, token);
            var inputs = new MediaInputOwner(archive);
            try
            {
                var scene = archive.Source;
                var original = Thug2XbxPackedParkCatalog.FindMain(package, scene.Backend, token);
                if (original == null || !ReferenceEquals(original.Entry, scene.Entry))
                {
                    throw new InvalidDataException(CliHelp.Format("CLI.MeshLevel.MissingGeometry", park.FileName));
                }
                token.ThrowIfCancellationRequested();
                return (scene, archive, inputs, null);
            }
            catch (Exception failure)
            {
                AssetInputRetirement.RetireFailedAdmission(failure, [inputs], nameof(NamedParkRenderInput));
                throw;
            }
        }
        var loose = park.Scene ?? throw new InvalidDataException(CliHelp.Format("CLI.MeshLevel.MissingGeometry", park.FileName));
        return (loose, null, new MediaInputOwner(new ExploreArchiveOwner(loose.OpenRead(token))), null);
    }

    private static (AssetSource Scene, MeshRenderArchiveInput? Archive, MediaInputOwner Inputs, PspRemixParkCatalog.Park? Psp)
        OpenXenPark(ArchiveAssetSource scene, string name, string zone, string? selection, CancellationToken token)
    {
        try
        {
            if (selection is not null)
            {
                LevelMeshCommand.SelectPark([new LevelMeshCommand.Park(name, zone, scene)], selection);
            }
        }
        catch (Exception failure)
        {
            AssetInputRetirement.RetireFailedAdmission(failure, [new ExploreArchiveOwner(scene.Backend.FileSystem)], nameof(NamedParkRenderInput));
            throw;
        }
        var archive = MeshRenderArchiveInput.Adopt(scene, token);
        return (scene, archive, new MediaInputOwner(archive), null);
    }

    private static LevelMeshCommand.Park Select(string path, string? name, LevelMeshCommand.Park[] parks)
    {
        if (File.Exists(path) && (path.EndsWith(".scn.xbx", StringComparison.OrdinalIgnoreCase) || IsThps4Scene(path)))
        {
            // An explicitly selected loose mesh stays bound to that file even if the install has other named scenes.
            var selected = Path.GetFullPath(path);
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            parks = parks.Where(row => string.Equals(row.Scene?.FileSystemPath, selected, comparison)).ToArray();
        }
        if (parks.Length == 0)
        {
            throw new InvalidDataException(CliHelp.Get("CLI.Console.MeshRender.ParkRequiresMain"));
        }
        if (name == null && parks.Length != 1)
        {
            throw new InvalidDataException(CliHelp.Get("CLI.Console.MeshRender.SelectPark"));
        }
        return name == null ? parks[0] : LevelMeshCommand.SelectPark(parks, name);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000",
        Justification = "The returned capture owner retains all opened sources; failed admission transfers pending cleanup.")]
    private static (AssetSource Scene, MeshRenderArchiveInput? Archive, MediaInputOwner Inputs, PspRemixParkCatalog.Park? Psp)
        OpenPsp(string path, string? name, CancellationToken token)
    {
        ArchiveAssetBackend? backend = null;
        try
        {
            var parks = LevelMeshCommand.FindPspParks(path, token, out backend, name);
            var park = Select(path, name, parks).Psp!;
            var main = PspRemixParkCatalog.ResolveMain(park, token);
            if (main is ArchiveAssetSource member)
            {
                // Adopt the compared original occurrence. A second path lookup would be ambiguous on retail HEDs.
                if (!ReferenceEquals(member.Backend, backend))
                {
                    throw new InvalidDataException(CliHelp.Format("CLI.MeshLevel.MissingGeometry", main.EntryName));
                }
                backend = null;
                var archive = MeshRenderArchiveInput.Adopt(member, token);
                return (main, archive, new MediaInputOwner(archive), park);
            }
            var loose = new ExploreArchiveOwner(main.OpenRead(token));
            var inputs = backend is null ? new MediaInputOwner(loose) :
                new MediaInputOwner(loose, new ExploreArchiveOwner(backend.FileSystem));
            return (main, null, inputs, park);
        }
        catch (Exception failure) when (backend is not null)
        {
            if (MeshExportCliOptions.HasPendingRetirement(failure))
            {
                MeshExportCliOptions.RetainSourceBehindPending(failure, backend.FileSystem);
            }
            else
            {
                AssetInputRetirement.RetireFailedAdmission(failure, [new ExploreArchiveOwner(backend.FileSystem)], nameof(NamedParkRenderInput));
            }
            throw;
        }
    }
}
