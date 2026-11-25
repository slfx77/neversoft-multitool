// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.CLI;

/// <summary>Prints the original Underground 2 menu and the assets selected by a named profile.</summary>
internal static class Thug2CasProfiles
{
    internal static int Write(Thug2XbxSkaterCatalog catalog, string? id, TextWriter output, TextWriter error,
        CancellationToken token)
    {
        if (id is null)
        {
            output.WriteLine(CliHelp.Get("CLI.CasProfiles.Columns"));
            foreach (var profile in catalog.Menu)
            {
                token.ThrowIfCancellationRequested();
                output.WriteLine($"{profile.Id}\t{profile.DisplayName}\t{CliHelp.Get(Role(profile))}");
            }
            return 0;
        }

        var selected = catalog.Profiles.FirstOrDefault(profile => profile.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (selected is null)
        {
            error.WriteLine(CliHelp.Format("CLI.CasProfiles.Unknown", id));
            return 1;
        }

        output.WriteLine($"{selected.DisplayName} ({selected.Id})");
        if (selected.OpensPedMenu)
        {
            output.WriteLine(CliHelp.Get("CLI.CasProfiles.Chooser"));
            return 0;
        }
        output.WriteLine($"{CliHelp.Get("CLI.CasProfiles.Family")}\t{selected.Family.Text}");
        output.WriteLine($"{CliHelp.Get("CLI.CasProfiles.Stance")}\t{selected.Stance.Text}");
        output.WriteLine($"{CliHelp.Get("CLI.CasProfiles.Appearance")}\t{selected.Appearance.Text}");
        WriteAppearance(catalog, selected, output, token);
        return 0;
    }

    private static void WriteAppearance(Thug2XbxSkaterCatalog catalog, Thug2XbxSkaterRoster.Profile profile,
        TextWriter output, CancellationToken token)
    {
        var appearance = Thug2XbxSkaterAppearance.Read(catalog, profile, token);
        if (!appearance.AppearanceResolved)
        {
            output.WriteLine(CliHelp.Get("CLI.CasProfiles.AppearanceUnavailable"));
            return;
        }
        foreach (var part in appearance.Selections)
        {
            var label = part.Slot switch
            {
                "body" or "ped_body" => CliHelp.Get("CLI.CasProfiles.BodyPart"),
                "board" => CliHelp.Get("CLI.CasProfiles.Board"),
                "deck_graphic" => CliHelp.Get("CLI.CasProfiles.DeckGraphic"),
                "griptape" => CliHelp.Get("CLI.CasProfiles.Griptape"),
                "body_shape" => CliHelp.Get("CLI.CasProfiles.BodyShape"),
                _ => part.Slot
            };
            var value = part.Option?.Text ?? CliHelp.Get("CLI.CasProfiles.Unresolved");
            if (part.Option is not null && part.Slot != "body_shape")
            {
                var path = part.AssetPath ?? CliHelp.Get("CLI.CasProfiles.Unresolved");
                output.WriteLine($"{label}\t{value}\t{path}");
            }
            else
            {
                output.WriteLine($"{label}\t{value}");
            }
        }
    }

    private static string Role(Thug2XbxSkaterRoster.Profile profile) => profile switch
    {
        { OpensPedMenu: true } => "CLI.CasProfiles.Chooser",
        { IsSecret: true } => "CLI.CasProfiles.Secret",
        { IsPro: true } => "CLI.CasProfiles.Pro",
        _ => "CLI.CasProfiles.Custom"
    };
}
