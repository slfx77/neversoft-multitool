// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.CLI;

/// <summary>Resolves a THUG2 native capture to the same authored loose or packed main scene as mesh level.</summary>
internal static class Thug2ParkRenderInput
{
    internal static bool IsCandidate(string path) => Thug2XbxParkCatalog.FindManifest(path) != null
        || Thug2XbxPackedParkCatalog.FindScriptPackage(path) != null;

    internal static bool IsScenePackage(string path) => path.EndsWith("scn.prx", StringComparison.OrdinalIgnoreCase)
        && File.Exists(path) && Thug2XbxPackedParkCatalog.FindScriptPackage(path) != null;

    /// <summary>Returns the selected source and its owner to be retained through renderer retirement.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000",
        Justification = "The caller receives the original source owner; failed PRX admission retires or retains it before rethrowing.")]
    internal static (AssetSource Scene, MeshRenderArchiveInput? Archive, MediaInputOwner Inputs) Open(
        string path, string? name, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var parks = LevelMeshCommand.FindThug2Parks(path, token) ?? [];
        if (path.EndsWith(".scn.xbx", StringComparison.OrdinalIgnoreCase) && File.Exists(path))
        {
            // An explicitly selected loose mesh stays bound to that file even if the install has other named scenes.
            var selected = Path.GetFullPath(path);
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            parks = parks.Where(row => string.Equals(row.Scene?.FileSystemPath, selected, comparison)).ToArray();
        }
        if (parks.Length == 0)
        {
            throw new InvalidDataException(CliHelp.Get("CLI.Console.MeshRender.Thug2RequiresMain"));
        }
        if (name == null && parks.Length != 1)
        {
            throw new InvalidDataException(CliHelp.Get("CLI.Console.MeshRender.Thug2SelectPark"));
        }
        var park = name == null ? parks[0] : LevelMeshCommand.SelectPark(parks, name);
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
                return (scene, archive, inputs);
            }
            catch (Exception failure)
            {
                AssetInputRetirement.RetireFailedAdmission(failure, [inputs], nameof(Thug2ParkRenderInput));
                throw;
            }
        }
        var loose = park.Scene ?? throw new InvalidDataException(CliHelp.Format("CLI.MeshLevel.MissingGeometry", park.FileName));
        return (loose, null, new MediaInputOwner(new ExploreArchiveOwner(loose.OpenRead(token))));
    }
}
