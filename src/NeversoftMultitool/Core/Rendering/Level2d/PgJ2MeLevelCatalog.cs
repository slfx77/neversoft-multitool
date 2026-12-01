// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Core.Rendering.Level2d;

/// <summary>Browses audited original Proving Ground handset areas and decodes only the active package.</summary>
internal sealed class PgJ2MeLevelCatalog
{
    private static readonly PgSceneCamera Origin = new(0, 0);
    private readonly Lock _renderGate = new();
    private AssetSource? _activePackage;
    private PgSceneSource? _activeScene;

    internal IReadOnlyList<HandsetLevel2DSource> Read(AssetSource package, CancellationToken token,
        out string? originalPackageHash)
    {
        token.ThrowIfCancellationRequested();
        originalPackageHash = null;
        try
        {
            if (PgSceneSource.ReadOriginalAreaIndex(package, token) is not { } index)
            {
                return [];
            }

            var protectedPath = package is ArchiveAssetSource member ? member.Backend.ArchivePath : package.FileSystemPath!;
            var levels = new HandsetLevel2DSource[index.AreaCount];
            for (var area = 0; area < levels.Length; area++)
            {
                var selectedArea = area;
                var name = FormattableString.Invariant($"Area {area + 1}");
                var key = FormattableString.Invariant($"area_{area:D2}");
                levels[area] = new HandsetLevel2DSource("Proving Ground J2ME Level", name, package, [protectedPath],
                    renderToken => Render(package, index.PackageHash, selectedArea, Origin, renderToken),
                    memberSelection: key,
                    renderAtCamera: (camera, renderToken) =>
                        Render(package, index.PackageHash, selectedArea, camera, renderToken));
            }

            originalPackageHash = index.PackageHash;
            return levels;
        }
        catch (Exception error) when ((error is IOException or InvalidDataException or NotSupportedException
            or UnauthorizedAccessException) && ArchiveFileSystem.IsUnmarkedInputFailure(error))
        {
            return [];
        }
    }

    private Level2DRender Render(AssetSource package, string packageHash, int area, PgSceneCamera camera,
        CancellationToken token)
    {
        lock (_renderGate)
        {
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_activePackage, package) || _activeScene is null)
            {
                var scene = PgSceneSource.Read(package, token);
                if (scene.PackageSha256 != packageHash)
                {
                    throw new InvalidDataException("The original Proving Ground package changed since discovery.");
                }

                _activePackage = package;
                _activeScene = scene;
            }

            var plan = PgSceneRenderer.Prepare(_activeScene, area, camera, token);
            return new Level2DRender(plan.Profile.Width, plan.Profile.Height, PgSceneRenderer.Render(plan, token).Composite);
        }
    }
}
