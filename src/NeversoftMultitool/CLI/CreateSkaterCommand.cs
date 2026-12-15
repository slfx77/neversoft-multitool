// SPDX-License-Identifier: 0BSD

using System.CommandLine;
using System.Text;
using NeversoftMultitool.Core.Formats.GameData;

namespace NeversoftMultitool.CLI;

/// <summary>Assembles created skaters into model files the way their game's skater builder does.</summary>
public static class CreateSkaterCommand
{
    public static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var build = new Argument<string>("build") { Description = CliHelp.Get("CLI.CreateSkater.Build") };
        var destination = new Option<string>("-o", "--output")
        {
            Required = true,
            Description = CliHelp.Get("CLI.CreateSkater.Output")
        };
        var skater = new Option<string?>("--skater") { Description = CliHelp.Get("CLI.CreateSkater.Skater") };
        var everyone = new Option<bool>("--all") { Description = CliHelp.Get("CLI.CreateSkater.All") };
        var command = new Command("create-skater", CliHelp.Get("CLI.CreateSkater.Description"));
        command.Arguments.Add(build);
        command.Options.Add(destination);
        command.Options.Add(skater);
        command.Options.Add(everyone);
        command.SetAction(async (parsed, token) =>
        {
            using var localization = CliHelp.Use(catalog);
            var output = parsed.InvocationConfiguration.Output;
            var error = parsed.InvocationConfiguration.Error;
            var source = parsed.GetValue(build)!;
            var target = parsed.GetValue(destination)!;
            if (string.IsNullOrWhiteSpace(target) || File.Exists(target))
            {
                await error.WriteLineAsync(CliHelp.Format("CLI.CreateSkater.InvalidOutput", target)).ConfigureAwait(false);
                return 1;
            }

            var choice = new ThugSkaterBuildCommand.Choice(parsed.GetValue(skater), parsed.GetValue(everyone));
            if (await ThugSkaterBuildCommand.TryRunAsync(source, target, choice, parsed.InvocationConfiguration, token)
                    .ConfigureAwait(false) is { } exit)
            {
                return exit;
            }

            ThpsCreateKit kit;
            try
            {
                kit = ThpsCreateKit.Load(Path.GetFullPath(source), token);
            }
            catch (Exception ex) when (ex is ThpsCreateAssemblyException or IOException or UnauthorizedAccessException)
            {
                await error.WriteLineAsync(ex.Message).ConfigureAwait(false);
                return 1;
            }

            var wanted = parsed.GetValue(skater);
            var chosen = kit.Premades.Where(premade =>
                wanted is null || string.Equals(premade.Name, wanted, StringComparison.OrdinalIgnoreCase)).ToList();
            if (chosen.Count == 0)
            {
                await error.WriteLineAsync(wanted is null
                    ? CliHelp.Format("CLI.CreateSkater.NoPremades", source)
                    : CliHelp.Format("CLI.CreateSkater.UnknownSkater", wanted)).ConfigureAwait(false);
                return 1;
            }

            Directory.CreateDirectory(target);
            var written = 0;
            foreach (var premade in chosen)
            {
                token.ThrowIfCancellationRequested();
                var stem = Stem(premade.Name);
                try
                {
                    var assembled = kit.Assemble(premade, stem);
                    await File.WriteAllBytesAsync(Path.Combine(target, stem + ".psx"), assembled.Model, token).ConfigureAwait(false);
                    await File.WriteAllTextAsync(Path.Combine(target, stem + ".psh"), assembled.Header, token).ConfigureAwait(false);
                    await output.WriteLineAsync(CliHelp.Format("CLI.CreateSkater.Wrote", premade.Name, stem + ".psx",
                        assembled.Geometry.WaistStitches, assembled.Geometry.NeckStitches)).ConfigureAwait(false);
                    if (assembled.Scale != ThpsCreateKit.FullScale)
                    {
                        await output.WriteLineAsync(CliHelp.Format("CLI.CreateSkater.Scaled", premade.Name,
                            Math.Round(assembled.Scale * 100.0 / ThpsCreateKit.FullScale))).ConfigureAwait(false);
                    }

                    written++;
                }
                catch (Exception ex) when (ex is ThpsCreateAssemblyException or IOException or UnauthorizedAccessException)
                {
                    await error.WriteLineAsync(CliHelp.Format("CLI.CreateSkater.Refused", premade.Name, ex.Message))
                        .ConfigureAwait(false);
                }
            }

            await output.WriteLineAsync(CliHelp.Format("CLI.CreateSkater.Summary", written, chosen.Count)).ConfigureAwait(false);
            return written == chosen.Count ? 0 : 1;
        });
        return command;
    }

    /// <summary>The file stem for a skater's name: lower-case letters and digits, other runs as one underscore.</summary>
    internal static string Stem(string name)
    {
        var stem = new StringBuilder(name.Length);
        foreach (var c in name.ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                stem.Append(c);
            }
            else if (stem.Length > 0 && stem[^1] != '_')
            {
                stem.Append('_');
            }
        }

        return stem.ToString().TrimEnd('_') is { Length: > 0 } text ? text : "skater";
    }
}
