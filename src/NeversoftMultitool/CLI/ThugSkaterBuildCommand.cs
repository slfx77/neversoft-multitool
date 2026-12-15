// SPDX-License-Identifier: 0BSD

using System.CommandLine;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

namespace NeversoftMultitool.CLI;

/// <summary>Builds skaters from the skater editors of Underground, Underground 2 and American Wasteland into models, as glTF files.</summary>
internal static class ThugSkaterBuildCommand
{
    private sealed record Entry(string Name, Func<ThugSkaterAppearance> Read);

    /// <summary>Which skaters to build.</summary>
    /// <param name="Wanted">A skater's name, the path of a save, or null for every ready-made skater.</param>
    /// <param name="Everyone">Whether the game's own and secret skaters come with the ready-made ones.</param>
    internal sealed record Choice(string? Wanted, bool Everyone);

    /// <summary>Builds skaters when the folder holds one of these games.</summary>
    /// <param name="source">The unpacked game.</param>
    /// <param name="target">The output directory.</param>
    /// <param name="choice">Which skaters to build.</param>
    /// <param name="invocation">Where the results are written.</param>
    /// <param name="token">Cancels the work.</param>
    /// <returns>The exit code, or null when the folder holds none of the games.</returns>
    internal static async Task<int?> TryRunAsync(string source, string target, Choice choice, InvocationConfiguration invocation,
        CancellationToken token)
    {
        ThugSkaterKit? kit;
        List<Entry> chosen;
        try
        {
            kit = ThugSkaterKit.TryLoad(Path.GetFullPath(source), token);
            chosen = kit is null ? [] : Choose(kit, choice);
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

        if (chosen.Count == 0)
        {
            await invocation.Error.WriteLineAsync(CliHelp.Format("CLI.CreateSkater.UnknownSkater", choice.Wanted ?? source)).ConfigureAwait(false);
            return 1;
        }

        var written = 0;
        foreach (var skater in chosen)
        {
            token.ThrowIfCancellationRequested();
            var stem = CreateSkaterCommand.Stem(skater.Name);
            try
            {
                var built = kit.Compose(skater.Read(), stem, token);
                var request = new MeshExportRequest { OutputDirectory = target, OutputStem = stem, CancellationToken = token };
                ModelExportService.Export(built.Document, request);
                await invocation.Output.WriteLineAsync(CliHelp.Format("CLI.CreateSkater.WroteModel", skater.Name, stem + ".glb",
                    built.Parts, built.Document.TriangleCount, built.Hidden)).ConfigureAwait(false);
                written++;
            }
            catch (Exception ex) when (IsRefusal(ex))
            {
                await invocation.Error.WriteLineAsync(CliHelp.Format("CLI.CreateSkater.Refused", skater.Name, ex.Message)).ConfigureAwait(false);
            }
        }

        await invocation.Output.WriteLineAsync(CliHelp.Format("CLI.CreateSkater.Summary", written, chosen.Count)).ConfigureAwait(false);
        return written == chosen.Count ? 0 : 1;
    }

    private static List<Entry> Choose(ThugSkaterKit kit, Choice choice)
    {
        var wanted = choice.Wanted;
        if (wanted is not null && File.Exists(wanted))
        {
            var name = Path.GetFileNameWithoutExtension(wanted);
            return
            [
                .. kit.ReadSave(wanted).Select(saved => new Entry(saved.Mode is { } mode ? $"{name} {mode}" : name, () => saved.Appearance))
            ];
        }

        return
        [
            .. kit.Skaters.Where(skater => wanted is null
                    ? skater.IsReadyMade || choice.Everyone
                    : string.Equals(skater.Name, wanted, StringComparison.OrdinalIgnoreCase))
                // The game lists a few of its skaters twice.
                .DistinctBy(skater => skater.Name, StringComparer.OrdinalIgnoreCase)
                .Select(skater => new Entry(skater.Name, () => ThugSkaterKit.Read(skater)))
        ];
    }

    private static bool IsRefusal(Exception error) => error is InvalidDataException or IOException or UnauthorizedAccessException;
}
