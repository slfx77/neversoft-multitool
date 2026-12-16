// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Townspeople;
using NeversoftMultitool.Tests.Core.Formats.Qb;
using static NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene.Townspeople;

/// <summary>Which parts townspeople wear where their profile leaves it to chance.</summary>
public sealed class TownWardrobeTests
{
    private static readonly string[] Names =
        ["bald", "cap", "judge", "palehead", "darkhead", "plain", "palearms", "darkarms", "sandals", "boots", "clogs"];

    private const string Script = """
        master_editable_list = [ { part = hat } { part = head } { part = torso } { part = shoes } ]
        master_scaling_list = [ ]
        hat = [
        { desc_id = bald }
        { desc_id = cap }
        { desc_id = judge no_random }
        ]
        head = [
        { desc_id = palehead random_set = pale }
        { desc_id = darkhead random_set = dark }
        ]
        torso = [
        { desc_id = plain }
        { desc_id = palearms random_set = pale }
        { desc_id = darkarms random_set = dark }
        ]
        shoes = [
        { desc_id = sandals level_specific = { load_hi } }
        { desc_id = boots exclude_from_levels = { load_hi } }
        { desc_id = clogs }
        ]
        anyone = { hat = { randomized_desc_id } head = { randomized_desc_id } torso = { randomized_desc_id } }
        walker = { shoes = { randomized_desc_id } }
        counted = { hat = { random_index = 3 } }
        chosen = { hat = { desc_id = judge } }
        """;

    [Fact]
    public void EverythingComesOnceBeforeAnythingComesAgain()
    {
        var wardrobe = Wardrobe("nj");

        var hats = Enumerable.Range(0, 4).Select(_ => Dress(wardrobe, "anyone", 0).Hat).ToArray();

        Assert.Equal(["bald", "cap", "bald", "cap"], hats);
    }

    [Theory]
    [InlineData(0, "palehead", "plain")]
    [InlineData(0.999f, "darkhead", "darkarms")]
    public void TheBodyTakesTheColourOfTheHead(float lot, string head, string torso)
    {
        var dressed = Dress(Wardrobe("nj"), "anyone", lot);

        Assert.Equal((head, torso), (dressed.Head, dressed.Torso));
    }

    [Theory]
    [InlineData("hi", "sandals", "clogs")]
    [InlineData("nj", "boots", "clogs")]
    public void ALevelCanHaveItsOwnParts(string level, params string[] expected)
    {
        var wardrobe = Wardrobe(level);

        Assert.Equal(expected, Enumerable.Range(0, 2).Select(_ => Dress(wardrobe, "walker", 0).Shoes));
    }

    [Fact]
    public void ANumberCountsTheOptionsAndAChosenPartStays()
    {
        var wardrobe = Wardrobe("nj");

        Assert.Equal("cap", Dress(wardrobe, "counted", 0).Hat);
        Assert.Equal("judge", Dress(wardrobe, "chosen", 0).Hat);
    }

    private static TownWardrobe Wardrobe(string level) => new(new ThugSkaterScripts([QbSource.Read(Script)]), HashLower("load_" + level));

    private static (string? Hat, string? Head, string? Torso, string? Shoes) Dress(TownWardrobe wardrobe, string profile, float lot)
    {
        var dressed = wardrobe.Dress(QbSource.Read(Script).RequireGlobal(profile), () => lot);
        return (Part("hat"), Part("head"), Part("torso"), Part("shoes"));

        string? Part(string slot) =>
            dressed.Slot(HashLower(slot))?.Value("desc_id") is uint part ? Names.Single(name => HashLower(name) == part) : null;
    }
}
