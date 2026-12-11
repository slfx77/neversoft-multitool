// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Qb;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool;

/// <summary>Projects original Downhill Jam Wii course names and their level graph into Levels.</summary>
internal static class DhjWiiCourseRows
{
    private const string Format = "Downhill Jam Wii";

    internal static bool IsCatalogPackage(string path) =>
        Path.GetFileName(path).Equals("qb.pak.ngc", StringComparison.OrdinalIgnoreCase);

    internal static IReadOnlyList<MeshFileEntry> Read(string package, string? folder, CancellationToken token)
    {
        DhjWiiNamedCourseCatalog? catalog;
        try
        {
            catalog = DhjWiiNamedCourseCatalog.TryOpen(package, token);
        }
        catch (Exception error) when (ArchiveFileSystem.IsUnmarkedInputFailure(error) &&
                                      error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            token.ThrowIfCancellationRequested();
            return [];
        }
        if (catalog is null)
        {
            return [];
        }

        var relative = folder is null ? Path.GetFileName(catalog.QbPackage) : Path.GetRelativePath(folder, catalog.QbPackage);
        var artwork = ReadArtwork(catalog, token);
        var rows = new List<MeshFileEntry>(catalog.Courses.Count);
        foreach (var course in catalog.Courses)
        {
            token.ThrowIfCancellationRequested();
            rows.Add(new MeshFileEntry
            {
                BrowserName = course.DisplayName,
                FileName = course.Zone,
                FilePath = course.PackagePath,
                Source = new FileSystemAssetSource(course.PackagePath),
                RelativePath = $"{relative}::{course.Zone}",
                Format = Format,
                ObjectCount = 0,
                MeshCount = 0,
                IsWiiZoneScene = true,
                HasSupportedLevelObjectCompanion = true,
                DhjWiiCourse = new Selection(catalog, course,
                    artwork.TryGetValue(course.LoadScriptChecksum, out var image) ? image : null),
                IsChecked = false
            });
        }
        return rows;
    }

    private static IReadOnlyDictionary<uint, uint> ReadArtwork(DhjWiiNamedCourseCatalog catalog, CancellationToken token)
    {
        try
        {
            return catalog.ReadCourseArtwork(token);
        }
        catch (Exception error) when (ArchiveFileSystem.IsUnmarkedInputFailure(error) &&
                                      error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            token.ThrowIfCancellationRequested();
            return new Dictionary<uint, uint>();
        }
    }

    internal sealed record Selection(DhjWiiNamedCourseCatalog Catalog, DhjWiiGhostCourse Course, uint? ArtworkChecksum)
    {
        internal DecodedImage? MakeThumbnail(int pixels, CancellationToken token) =>
            ArtworkChecksum is { } checksum && DhjWiiCourseArtwork.Read(Catalog.Install, checksum, token) is { } artwork
                ? ImageThumbnailFitter.Fit(artwork, pixels, token) : null;

        internal MeshPreviewResult Prepare(bool includeLevelObjects, bool includeCollisionOverlay,
            bool encodeGlb, CancellationToken token)
        {
            var model = DhjWiiCourseModel.Build(Catalog, Course, token, includeLevelObjects, includeCollisionOverlay);
            if (!encodeGlb)
            {
                return new MeshPreviewResult(null, model.Document.TriangleCount, [], null, Format)
                {
                    SourceDocument = model.Document
                };
            }

            var (glb, count) = ModelExportService.BuildGlbBytes(model.Document);
            token.ThrowIfCancellationRequested();
            return new MeshPreviewResult(glb, count, [], null, $"{Format} | {count:N0} triangles");
        }

        internal MeshExportResult Export(MeshExportRequest request, bool includeLevelObjects, bool includeCollisionOverlay,
            Action<MeshExportResult>? onPublished)
        {
            var model = DhjWiiCourseModel.Build(Catalog, Course, request.CancellationToken,
                includeLevelObjects, includeCollisionOverlay);
            return ModelExportOperations.Execute(model.Document, new MeshExportRequest
            {
                OutputDirectory = request.OutputDirectory,
                OutputStem = string.IsNullOrWhiteSpace(request.OutputStem) ? Course.Zone : request.OutputStem,
                Format = request.Format,
                BlenderHelperPath = request.BlenderHelperPath,
                CancellationToken = request.CancellationToken,
                ProtectedSourcePaths = [.. request.ProtectedSourcePaths, Catalog.QbPackage, Catalog.TextPackage,
                    Catalog.BannerPath, .. model.SourcePackages]
            }, onPublished);
        }
    }
}
