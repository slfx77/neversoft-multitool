// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.CLI;

/// <summary>Lists and exports the original Downhill Jam Wii courses.</summary>
internal static class DhjWiiLevelExportCommand
{
    internal static bool TryRun(string path, string? name, LevelMeshCommand.ExportOptions options,
        InvocationConfiguration invocation, CancellationToken token)
    {
        var catalog = DhjWiiNamedCourseCatalog.TryOpen(path, token);
        if (catalog is null)
        {
            return false;
        }
        if (name is null)
        {
            foreach (var course in catalog.Courses)
            {
                token.ThrowIfCancellationRequested();
                invocation.Output.WriteLine($"{course.DisplayName}\t{course.Zone}\t{Path.GetFileName(course.PackagePath)}");
            }
            return true;
        }

        if (!MeshExportCliOptions.TryParseFormat(options.Format, out var format))
        {
            throw new ArgumentException(CliHelp.Get("CLI.MeshSkater.Format"));
        }
        if (options.IncludeCollisionOverlay && options.IncludeLevelObjects)
        {
            throw new NotSupportedException(CliHelp.Get("CLI.MeshLevel.DhjWiiSceneLayers"));
        }

        var courseToExport = catalog.Select(name);
        var model = DhjWiiCourseModel.Build(catalog, courseToExport, token,
            options.IncludeLevelObjects, options.IncludeCollisionOverlay);
        var request = new MeshExportRequest
        {
            OutputDirectory = options.Directory,
            OutputStem = courseToExport.Zone,
            Format = format,
            BlenderHelperPath = options.BlenderHelper,
            ProtectedSourcePaths = [catalog.QbPackage, catalog.TextPackage, catalog.BannerPath, .. model.SourcePackages],
            CancellationToken = token
        };
        MeshExportCliOptions.ExecuteWithInputRetirement(() => ModelExportOperations.Execute(model.Document, request,
            result =>
            {
                foreach (var file in result.OutputPaths)
                {
                    invocation.Output.WriteLine(file);
                }
                foreach (var warning in result.Warnings)
                {
                    invocation.Error.WriteLine(warning);
                }
            }));
        return true;
    }
}
