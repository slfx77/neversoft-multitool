// SPDX-License-Identifier: 0BSD

using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Tests.Core.Formats.Saves;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>What the savegame command tells about a save, on an invented game and an invented save.</summary>
public sealed class SaveGameListingTests
{
    private const string Summary = "filename = \"Test\"";

    private const string Data =
        """
        globalinfo = { }
        story = { goalmanagerparams = {
        profile = { cash = 5 }
        aa_goal_gaps2 = { hasseen = 1 hasbeaten = 1 islocked = 0 levelnum = 3 timeswon = 2 win_record = 61500 }
        aa_classic_goal_gaps = { classic hasseen = 0 hasbeaten = 0 islocked = 1 win_record = 2147483647 }
        aa_goal_race = { hasseen = 1 hasbeaten = 1 islocked = 0 win_record = 2 }
        aa_goal_combo = { hasseen = 1 hasbeaten = 1 islocked = 0 win_record = 9000 }
        } }
        customskater = { custom = {
        info = { default_trick_mapping = aa_goals }
        appearance = {
        torso = { desc_id = shirt use_default_hsv = 0 h = 120 s = 50 v = 40 }
        head = { desc_id = face }
        logo = { use_default_uv = 0 uv_u = 5 uv_v = -10 uv_rot = 45 uv_scale = 120 }
        head_bone_group = { use_default_scale = 0 x = 110 y = 100 z = 90 }
        torso_bone_group = { use_default_scale = 1 x = 100 y = 100 z = 100 }
        } } }
        """;

    /// <summary>Without the game the name and the header still tell what the save is and how large its parts are.</summary>
    [Fact]
    public void ASaveWithoutItsGameIsStillIdentified()
    {
        using var game = new InventedGame();
        var save = game.Save("BASLUS-20731abcdefgc", Summary, Data);

        using var json = Json(save, null);

        var root = json.RootElement;
        Assert.Equal("SLUS-20731", Text(root, "serial"));
        Assert.Equal("Tony Hawk's Underground", Text(root, "game"));
        Assert.Equal("park", Text(root, "kind"));
        Assert.Equal(31, root.GetProperty("version").GetInt32());
        var sizes = root.GetProperty("sizes").EnumerateObject().ToDictionary(size => size.Name, size => size.Value.GetInt64());
        Assert.Equal(new FileInfo(save).Length, sizes["file"]);
        Assert.Equal(sizes["file"], sizes["header"] + sizes["summary"] + sizes["data"] + sizes["padding"]);
        Assert.Equal(4, sizes["padding"]);
        Assert.False(root.TryGetProperty("data", out _));
        Assert.Contains("--game", Run(save, null, json: false), StringComparison.Ordinal);
    }

    /// <summary>The contents count more than the name.</summary>
    [Fact]
    public void TheContentsTellTheKind()
    {
        using var game = new InventedGame();

        using var json = Json(game.Save("BASLUS-20731abcdefgc", Summary, Data), game.Root);

        Assert.Equal("progress", Text(json.RootElement, "kind"));
    }

    /// <summary>A goal gets its name, its title, its level and the meaning of its record from the game's scripts.</summary>
    [Fact]
    public void GoalsGetTheGamesTexts()
    {
        using var game = new InventedGame();

        using var json = Json(game.Save("save", Summary, Data), game.Root);

        var goals = json.RootElement.GetProperty("goals").EnumerateArray().ToArray();
        Assert.Equal(["aa_goal_gaps2", "aa_classic_goal_gaps", "aa_goal_race", "aa_goal_combo"], goals.Select(goal => Text(goal, "name")));
        Assert.Equal(["Jump the fountain", "Find it", null, "Keep going"], goals.Select(goal => Text(goal, "title")));
        Assert.All(goals, goal => Assert.Equal("Test Town", Text(goal, "level")));
        Assert.Equal([true, false, true, true], goals.Select(goal => goal.GetProperty("beaten").GetBoolean()));
        Assert.Equal([false, true, false, false], goals.Select(goal => goal.GetProperty("locked").GetBoolean()));
        Assert.Equal(["time", null, "place", "score"], goals.Select(goal => Text(goal, "recordType")));
        Assert.Equal(61500, goals[0].GetProperty("record").GetInt32());
        Assert.False(goals[1].TryGetProperty("record", out _));
        Assert.Equal([null, "classic", null, null], goals.Select(goal => Text(goal, "mode")));
    }

    /// <summary>A skater's choices come with the editor's texts and files, and with the colour, place and size the player set.</summary>
    [Fact]
    public void TheSkatersChoicesAreLookedUp()
    {
        using var game = new InventedGame();

        using var json = Json(game.Save("save", Summary, Data), game.Root);

        var skater = json.RootElement.GetProperty("skater");
        var parts = skater.GetProperty("parts").EnumerateArray().ToDictionary(part => Text(part, "part") ?? Text(part, "partKey")!);
        var torso = parts["torso"];
        Assert.Equal("Plain shirt", Text(torso, "description"));
        Assert.Equal("models/shirt.skin", torso.GetProperty("models")[0].GetString());
        Assert.Equal((true, 51, 102, 51), Colour(torso));
        var head = parts["head"];
        Assert.False(head.TryGetProperty("colour", out _));
        Assert.Equal([("old.png", "new", null), ("a", "b", "torso")], head.GetProperty("pictures").EnumerateArray()
            .Select(picture => (Text(picture, "replaces"), Text(picture, "with"), Text(picture, "in"))));
        var placement = parts["logo"].GetProperty("placement");
        Assert.Equal([5, -10, 45, 120], placement.EnumerateObject().Select(number => number.Value.GetSingle()));
        var scale = Assert.Single(skater.GetProperty("scales").EnumerateArray());
        Assert.Equal("head_bone_group", Text(scale, "group"));
        Assert.Equal(90, scale.GetProperty("z").GetSingle(), 3);
    }

    /// <summary>A name the save holds is found where the game defines it, and only when that is asked for.</summary>
    [Fact]
    public void NamesAreFoundWhereTheGameDefinesThem()
    {
        using var game = new InventedGame();
        var save = game.Save("save", Summary, Data);

        using var without = Json(save, game.Root);
        using var with = Json(save, game.Root, definitions: true);

        Assert.False(without.RootElement.TryGetProperty("definitions", out _));
        var definition = Assert.Single(with.RootElement.GetProperty("definitions").EnumerateArray());
        var place = Assert.Single(definition.GetProperty("places").EnumerateArray());
        Assert.Equal("script", Text(place, "type"));
        Assert.Equal("levels/AA/AA_scripts.qb", Text(place, "file"));
    }

    /// <summary>An option that cannot be followed is refused instead of being ignored.</summary>
    [Fact]
    public void DefinitionsNeedTheGamesFolder()
    {
        using var game = new InventedGame();
        using var output = new StringWriter();
        using var error = new StringWriter();
        var request = new SaveGameListing.Request(game.Save("save", Summary, Data), null, true, true, null);

        var exit = SaveGameListing.Write(request, CliHelp.Catalog, output, error, TestContext.Current.CancellationToken);

        Assert.Equal(1, exit);
        Assert.Equal("", output.ToString());
        Assert.Contains("--game", error.ToString(), StringComparison.Ordinal);
    }

    private static (bool, int, int, int) Colour(JsonElement part)
    {
        var colour = part.GetProperty("colour");
        return (colour.GetProperty("setByPlayer").GetBoolean(), colour.GetProperty("red").GetInt32(),
            colour.GetProperty("green").GetInt32(), colour.GetProperty("blue").GetInt32());
    }

    private static string? Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) ? value.GetString() : null;

    private static JsonDocument Json(string save, string? game, bool definitions = false) =>
        JsonDocument.Parse(Run(save, game, json: true, definitions));

    private static string Run(string save, string? game, bool json, bool definitions = false)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = SaveGameListing.Write(new SaveGameListing.Request(save, game, json, definitions, null), CliHelp.Catalog, output,
            error, TestContext.Current.CancellationToken);
        Assert.Equal("", error.ToString());
        Assert.Equal(0, exit);
        return output.ToString();
    }
}
