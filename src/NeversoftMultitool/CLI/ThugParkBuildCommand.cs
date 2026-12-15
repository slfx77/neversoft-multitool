// SPDX-License-Identifier: 0BSD

using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.ParkEditor;

namespace NeversoftMultitool.CLI;

/// <summary>Builds parks from the PS2 editors of Underground, Underground 2 and American Wasteland into levels, as glTF files.</summary>
internal static class ThugParkBuildCommand
{
    /// <summary>Builds parks when the folder holds one of these games.</summary>
    /// <param name="source">The unpacked game.</param>
    /// <param name="target">The output directory.</param>
    /// <param name="wanted">A shipped park's number, the path of a park file or a save, or null for every shipped park.</param>
    /// <param name="invocation">Where the results are written.</param>
    /// <param name="token">Cancels the work.</param>
    /// <returns>The exit code, or null when the folder holds none of these games.</returns>
    internal static async Task<int?> TryRunAsync(string source, string target, string? wanted, InvocationConfiguration invocation,
        CancellationToken token)
    {
        ThugParkKit? kit;
        try
        {
            kit = ThugParkKit.TryLoad(Path.GetFullPath(source), token);
        }
        catch (Exception ex) when (IsRefusal(ex))
        {
            await invocation.Error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return 1;
        }

        if (kit is null)
        {
            return null;
        }

        var chosen = Choose(kit, wanted);
        if (chosen.Count == 0)
        {
            await invocation.Error.WriteLineAsync(wanted is null
                ? CliHelp.Format("CLI.BuildPark.NoParks", source)
                : CliHelp.Format("CLI.BuildPark.UnknownPark", wanted)).ConfigureAwait(false);
            return 1;
        }

        var written = 0;
        foreach (var path in chosen)
        {
            token.ThrowIfCancellationRequested();
            var stem = Path.GetFileNameWithoutExtension(path);
            try
            {
                var park = kit.Read(path);
                var built = kit.Compose(park, stem, token);
                ModelExportService.Export(built.Document, new MeshExportRequest
                {
                    OutputDirectory = target,
                    OutputStem = stem,
                    CancellationToken = token
                });
                await invocation.Output.WriteLineAsync(CliHelp.Format("CLI.BuildPark.WroteLevel",
                    park.Map.Name.Length == 0 ? stem : park.Map.Name, stem + ".glb", built.Layout.Count(ThugParkPartKind.Piece),
                    built.Layout.Count(ThugParkPartKind.Floor), built.Layout.Count(ThugParkPartKind.Fence), built.Rails, built.Posts,
                    built.Layout.HiddenInPlay, built.Layout.Unresolved)).ConfigureAwait(false);
                written++;
            }
            catch (Exception ex) when (IsRefusal(ex))
            {
                await invocation.Error.WriteLineAsync(CliHelp.Format("CLI.BuildPark.Refused", stem, ex.Message)).ConfigureAwait(false);
            }
        }

        await invocation.Output.WriteLineAsync(CliHelp.Format("CLI.BuildPark.Summary", written, chosen.Count)).ConfigureAwait(false);
        return written == chosen.Count ? 0 : 1;
    }

    private static List<string> Choose(ThugParkKit kit, string? wanted)
    {
        if (wanted is null)
        {
            return [.. kit.Parks.Select(park => park.Path)];
        }

        if (int.TryParse(wanted, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
        {
            return [.. kit.Parks.Where(park => park.Number == number).Select(park => park.Path)];
        }

        return File.Exists(wanted) ? [Path.GetFullPath(wanted)] : [];
    }

    private static bool IsRefusal(Exception error) => error is InvalidDataException or IOException or UnauthorizedAccessException;
}
