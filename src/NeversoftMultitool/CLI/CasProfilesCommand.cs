using System.CommandLine;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Script;

namespace NeversoftMultitool.CLI;

/// <summary>Lists a game's skater profiles and inspects the selected appearance.</summary>
internal static class CasProfilesCommand
{
    internal static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var input = new Argument<string>("roster") { Description = CliHelp.Get("CLI.CasProfiles.Input") };
        var skater = new Option<string?>("--skater") { Description = CliHelp.Get("CLI.CasProfiles.Skater") };
        var command = new Command("profiles", CliHelp.Get("CLI.CasProfiles.Help"));
        command.Arguments.Add(input);
        command.Options.Add(skater);
        command.SetAction((parsed, token) =>
        {
            using var localization = CliHelp.Use(catalog);
            return Task.FromResult(Write(parsed.GetValue(input)!, parsed.GetValue(skater),
                parsed.InvocationConfiguration.Output, parsed.InvocationConfiguration.Error, token));
        });
        return command;
    }

    internal static int Write(string path, string? skater, TextWriter output, TextWriter error, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (Thug2XbxSkaterCatalog.Read(path, token) is { } underground)
            {
                return Thug2CasProfiles.Write(underground, skater, output, error, token);
            }
            using var install = Thps3SkaterInstall.TryOpen(path, token);
            var source = install?.Profile ?? new FileSystemAssetSource(path);
            var script = ScriptAssetParser.ParseQb(source, token);
            var profiles = Thps3ProRoster.Read(script, token);
            if (skater is null)
            {
                output.WriteLine(CliHelp.Get("CLI.CasProfiles.Columns"));
                foreach (var profile in profiles)
                {
                    token.ThrowIfCancellationRequested();
                    var role = (profile.IsSecret, profile.IsPro) switch
                    {
                        (true, _) => "Secret",
                        (_, true) => "Pro",
                        _ => "Custom"
                    };
                    output.WriteLine($"{profile.Id}\t{profile.DisplayName}\t{CliHelp.Get("CLI.CasProfiles." + role)}");
                }
                return 0;
            }
            var selected = profiles.FirstOrDefault(p => p.Id.Equals(skater, StringComparison.OrdinalIgnoreCase));
            if (selected is null)
            {
                error.WriteLine(CliHelp.Format("CLI.CasProfiles.Unknown", skater));
                return 1;
            }
            output.WriteLine($"{selected.DisplayName} ({selected.Id})");
            output.WriteLine(CliHelp.Format("CLI.CasProfiles.Body", selected.Body.Type, selected.Stance, selected.Body.Package));
            WriteAppearance(source, selected, output, token);
            return 0;
        }
        catch (Exception failure) when (!MeshExportCliOptions.HasPendingRetirement(failure) &&
            failure is IOException or UnauthorizedAccessException or InvalidDataException or FormatException)
        {
            error.WriteLine(failure.Message);
            return 1;
        }
    }

    private static void WriteAppearance(AssetSource source, Thps3ProProfile profile, TextWriter output,
        CancellationToken token)
    {
        var appearance = Thps3ProParts.ReadBeside(source, token).Resolve(profile, token);
        if (appearance.BaseMesh is { } baseMesh)
        {
            output.WriteLine(CliHelp.Format("CLI.CasProfiles.BaseMesh", baseMesh));
        }
        foreach (var part in appearance.Parts)
        {
            token.ThrowIfCancellationRequested();
            var detail = part.Matched ? part.Mesh : CliHelp.Get("CLI.CasProfiles.Unresolved");
            output.WriteLine(detail is null ? $"{part.Slot}\t{part.Description}" : $"{part.Slot}\t{part.Description}\t{detail}");
            foreach (var swap in part.TextureReplacements)
            {
                output.WriteLine($"  {swap.Replace} → {swap.ImageDirectory}/{swap.With}");
            }
        }
    }
}
