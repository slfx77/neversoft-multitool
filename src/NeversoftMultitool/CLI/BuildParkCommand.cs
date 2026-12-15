// SPDX-License-Identifier: 0BSD

using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.Core.Formats.GameData;

namespace NeversoftMultitool.CLI;

/// <summary>Builds park-editor parks into model files the way the retail editors build them to be played.</summary>
public static class BuildParkCommand
{
    public static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var build = new Argument<string>("build") { Description = CliHelp.Get("CLI.BuildPark.Build") };
        var destination = new Option<string>("-o", "--output")
        {
            Required = true,
            Description = CliHelp.Get("CLI.BuildPark.Output")
        };
        var park = new Option<string?>("--park") { Description = CliHelp.Get("CLI.BuildPark.Park") };
        var command = new Command("build-park", CliHelp.Get("CLI.BuildPark.Description"));
        command.Arguments.Add(build);
        command.Options.Add(destination);
        command.Options.Add(park);
        command.SetAction(async (parsed, token) =>
        {
            using var localization = CliHelp.Use(catalog);
            var output = parsed.InvocationConfiguration.Output;
            var error = parsed.InvocationConfiguration.Error;
            var source = parsed.GetValue(build)!;
            var target = parsed.GetValue(destination)!;
            if (string.IsNullOrWhiteSpace(target) || File.Exists(target))
            {
                await error.WriteLineAsync(CliHelp.Format("CLI.BuildPark.InvalidOutput", target)).ConfigureAwait(false);
                return 1;
            }

            if (await ThugParkBuildCommand.TryRunAsync(source, target, parsed.GetValue(park), parsed.InvocationConfiguration, token)
                    .ConfigureAwait(false) is { } exit)
            {
                return exit;
            }

            ThpsParkKit kit;
            try
            {
                kit = ThpsParkKit.Load(Path.GetFullPath(source), token);
            }
            catch (Exception ex) when (ex is ThpsParkBuildException or IOException or UnauthorizedAccessException)
            {
                await error.WriteLineAsync(ex.Message).ConfigureAwait(false);
                return 1;
            }

            var wanted = parsed.GetValue(park);
            if (Choose(kit, wanted) is not { Count: > 0 } chosen)
            {
                await error.WriteLineAsync(wanted is null
                    ? CliHelp.Format("CLI.BuildPark.NoParks", source)
                    : CliHelp.Format("CLI.BuildPark.UnknownPark", wanted)).ConfigureAwait(false);
                return 1;
            }

            Directory.CreateDirectory(target);
            var written = 0;
            foreach (var shipped in chosen)
            {
                token.ThrowIfCancellationRequested();
                var stem = Path.GetFileNameWithoutExtension(shipped.Path);
                var label = shipped.Name ?? stem;
                try
                {
                    var built = kit.Compose(kit.Read(shipped.Path));
                    await File.WriteAllBytesAsync(Path.Combine(target, stem + ".psx"), built.Model, token).ConfigureAwait(false);
                    await output.WriteLineAsync(CliHelp.Format("CLI.BuildPark.Wrote", label, stem + ".psx", built.Pieces,
                        built.Floor, built.ShellObjects, built.Hidden, built.Unresolved)).ConfigureAwait(false);
                    written++;
                }
                catch (Exception ex) when (ex is ThpsParkBuildException or IOException or UnauthorizedAccessException)
                {
                    await error.WriteLineAsync(CliHelp.Format("CLI.BuildPark.Refused", label, ex.Message)).ConfigureAwait(false);
                }
            }

            await output.WriteLineAsync(CliHelp.Format("CLI.BuildPark.Summary", written, chosen.Count)).ConfigureAwait(false);
            return written == chosen.Count ? 0 : 1;
        });
        return command;
    }

    // Every shipped park; the one with a number; or a park file named by path.
    private static List<ThpsShippedPark>? Choose(ThpsParkKit kit, string? wanted)
    {
        if (wanted is null)
        {
            return [.. kit.Parks];
        }

        if (int.TryParse(wanted, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
        {
            return [.. kit.Parks.Where(shipped => shipped.Number == number)];
        }

        return File.Exists(wanted) ? [new ThpsShippedPark(-1, null, Path.GetFullPath(wanted))] : null;
    }
}
