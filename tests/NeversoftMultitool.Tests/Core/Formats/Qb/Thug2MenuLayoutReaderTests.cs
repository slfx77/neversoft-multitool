// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Qb;
using Slfx77.Multitool.Core.Assets;

namespace NeversoftMultitool.Tests.Core.Formats.Qb;

public sealed class Thug2MenuLayoutReaderTests(TestPaths paths)
{
    [Fact]
    public async Task CatalogShowsInstalledPcMenusOnceWhenUnpackedCopiesArePresent()
    {
        const string build = "Tony Hawk's Underground 2 (2004-10-5, PC - Final)";
        var archive = paths.FindSampleFile(build, "AP_scripts.ppd");
        Assert.SkipWhen(archive is null, "Retail THUG2 PC scripts archive is unavailable.");
        var root = Directory.GetParent(Path.GetDirectoryName(archive!)!)!.FullName;
        await using var source = new FolderAssetSource(root);

        var catalog = await Thug2MenuLayoutCatalog.ReadAsync(source, TestContext.Current.CancellationToken);

        Assert.True(catalog.IsPc);
        Assert.Equal(9, catalog.Menus.Count);
        Assert.All(catalog.Menus, layout => Assert.StartsWith("scripts/game/menu/", layout.Source.Path,
            StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Read_RetailThug2PcMenusPreserveAuthoredCommandsAndConditions()
    {
        const string build = "Tony Hawk's Underground 2 (2004-10-5, PC - Final)";
        var pausePath = paths.FindSampleFile(build, "gamemenu_pause.qb");
        var optionsPath = paths.FindSampleFile(build, "gamemenu_options.qb");
        Assert.SkipWhen(pausePath is null || optionsPath is null, "Retail THUG2 PC menu scripts are unavailable.");
        var token = TestContext.Current.CancellationToken;
        var pause = Thug2MenuLayoutReader.Read(QbFile.Parse(pausePath!),
            new AssetReference("pc", "scripts/game/menu/gamemenu_pause.qb"), token);
        var options = Thug2MenuLayoutReader.Read(QbFile.Parse(optionsPath!),
            new AssetReference("pc", "scripts/game/menu/gamemenu_options.qb"), token);
        Assert.Equal(["create_pause_menu", "create_mp_pause_menu"], pause.Select(menu => menu.Script));
        Assert.Contains(pause[0].Headers, header => header is { Position: "(250, 95)", Size: "(250, 480)" });
        Assert.Equal(
            ["create_options_menu", "create_real_cheats_menu", "create_controller_config_menu", "create_gamma_menu",
                "create_split_menu", "create_screen_menu", "create_display_menu"],
            options.Select(menu => menu.Script));
        var menu = options[0];
        Assert.Equal("OPTIONS", menu.DisplayName);
        var header = Assert.Single(menu.Headers);
        Assert.Equal("generic_menu_pad_back", header.BackScript);
        Assert.Equal("create_pause_menu", header.Callback);
        var sound = Assert.Single(menu.Items, item => item.Id == "menu_sound_options");
        Assert.Equal("SOUND OPTIONS", sound.Caption);
        Assert.Equal("launch_sound_options_menu", sound.ChooseScript);
        var save = Assert.Single(menu.Items, item => item.Id == "menu_save_game");
        Assert.Contains(save.Conditions, condition => condition.Contains("is_creategoals", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(save.Conditions, condition => condition.Contains("innetgame", StringComparison.OrdinalIgnoreCase));
    }
}
