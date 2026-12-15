// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Tests.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>The rules, colours and pictures of Underground's skater editors, on short scripts in the games' own language.</summary>
public sealed class ThugSkaterRecipeTests
{
    private const string Lists =
        """
        master_editable_list = [
        { part = skater_m_head }
        { part = skater_m_torso }
        { part = skater_m_hair }
        { part = body }
        { part = skater_m_hands }
        { part = shoes }
        { part = back_logo }
        ]
        master_uv_list = [ ]
        master_scaling_list = [ ]
        skater_m_head = [
        { desc_id = tan mesh = "head.skin" default_h = 20 default_s = 40 default_v = 60 }
        ]
        body = [
        { desc_id = malebody mesh = "body.skin" }
        ]
        skater_m_hands = [
        { desc_id = hands mesh = "hands.skin" }
        { desc_id = fingerless bare_hands mesh = "fingerless.skin" }
        { desc_id = gloves mesh = "gloves.skin" default_h = 0 default_s = 0 default_v = 10 }
        ]
        shoes = [
        { desc_id = barefoot bare_feet mesh = "feet.skin" }
        { desc_id = sneaker mesh = "sneaker.skin" }
        ]
        skater_m_hair = [
        { desc_id = long mesh = "long.skin" }
        { desc_id = short mesh = "short.skin" }
        ]
        shared_logo = { logo_texture = "none.png" temp_texture = "size" x_scale = 0.5 y_scale = 1 in = all rotate = 1 }
        back_logo = [
        { desc_id = createdgraphic shared_logo }
        { desc_id = sponsor replace = "none.png" with = "sponsor" in = skater_m_torso }
        ]
        """;

    /// <summary>A hood with a rule: it takes the hair away unless the hair is short.</summary>
    private const string Hood =
        """
        skater_m_torso = [
        { desc_id = hood mesh = "hood.skin" script disqualify_script
        if GotPart part = skater_m_hair
        GetPart part = skater_m_hair
        if NOT ChecksumEquals a = <desc_id b = short
        ClearPart part = skater_m_hair
        endif
        endif
        endscript
        }
        ]
        """;

    [Theory]
    [InlineData("long", new[] { "head.skin", "hood.skin" })]
    [InlineData("short", new[] { "head.skin", "hood.skin", "short.skin" })]
    public void AnOutfitRuleTakesAnotherChoiceAway(string hair, string[] meshes)
    {
        var scripts = Scripts(Lists + "\n" + Hood);
        var skater = Skater("skater_m_head = { desc_id = tan } skater_m_torso = { desc_id = hood } "
                                     + $"skater_m_hair = {{ desc_id = {hair} }}");

        ThugSkaterRules.Apply(scripts, skater);

        Assert.Equal(meshes, ThugSkaterRecipe.Create(scripts, skater).Parts.Select(part => part.Mesh));
    }

    /// <summary>
    ///     The games write the head's colour into the skin that shows, and leave gloves and shoes alone. Underground 2 knows bare
    ///     hands by their name, American Wasteland by a mark that gloves without fingers have too.
    /// </summary>
    [Theory]
    [InlineData("hands", "barefoot", true, true)]
    [InlineData("fingerless", "sneaker", true, false)]
    [InlineData("gloves", "sneaker", false, false)]
    public void TheSkinTakesTheColourOfTheHead(string hands, string shoes, bool handsChange, bool feetChange)
    {
        var scripts = Scripts(Lists);
        var skater = Skater("skater_m_head = { desc_id = tan } body = { desc_id = malebody } "
                                     + $"skater_m_hands = {{ desc_id = {hands} }} shoes = {{ desc_id = {shoes} }}");

        Thug2SkinColour.Apply(scripts, skater);

        Assert.Equal((20, 40, 60), Colour(skater, "body"));
        Assert.Equal(handsChange, Colour(skater, "skater_m_hands") is (20, 40, 60));
        Assert.Equal(feetChange, Colour(skater, "shoes") is (20, 40, 60));
        Assert.Null(Colour(skater, "skater_m_head"));
    }

    [Fact]
    public void AColourThePlayerChoseForTheHeadGoesToTheBody()
    {
        var scripts = Scripts(Lists);
        var skater = Skater("skater_m_head = { desc_id = tan h = 120 s = 50 v = 30 use_default_hsv = 0 } body = { desc_id = malebody }");

        Thug2SkinColour.Apply(scripts, skater);

        Assert.Equal((120, 50, 30), Colour(skater, "body"));
    }

    /// <summary>Only the choice named for it takes the player's graphic; a sponsor's logo is a picture like any other.</summary>
    [Fact]
    public void ThePlayersGraphicGoesWhereTheOptionSays()
    {
        var scripts = Scripts(Lists);
        var own = ThugSkaterRecipe.Create(scripts, Skater("body = { desc_id = malebody } back_logo = { desc_id = createdgraphic }"));
        var sponsor = ThugSkaterRecipe.Create(scripts, Skater("body = { desc_id = malebody } back_logo = { desc_id = sponsor }"));

        var logo = Assert.Single(own.LogosFor(Assert.Single(own.Parts)));
        Assert.Equal(("none.png", "size", null, new Vector2(0.5f, 1), true), (logo.Old, logo.Template, logo.Board, logo.Scale, logo.IsTurned));
        Assert.Empty(own.PicturesFor(own.Parts[0]));
        Assert.Empty(sponsor.LogosFor(sponsor.Parts[0]));
        Assert.Empty(sponsor.PicturesFor(sponsor.Parts[0]));
    }

    /// <summary>The disc writes one skater inside a second pair of brackets.</summary>
    [Fact]
    public void AStructWithoutANameBelongsToTheOneAroundIt()
    {
        var script = QbSource.Read("skater = { { body = { desc_id = malebody } } body_shape = tall }");

        var skater = new ThugSkaterAppearance(QbScriptStruct.Read(script.Global(QbChecksum.HashLower("skater"))!.Value));

        Assert.Equal(QbChecksum.HashLower("malebody"), skater.Slot(QbChecksum.HashLower("body"))?.Name("desc_id"));
        Assert.Equal(QbChecksum.HashLower("tall"), skater.Fields.Name("body_shape"));
    }

    private static ThugSkaterScripts Scripts(string text) => new([QbSource.Read(text)]);

    private static ThugSkaterAppearance Skater(string slots)
    {
        var script = QbSource.Read($"skater = {{ {slots} }}");
        return new ThugSkaterAppearance(QbScriptStruct.Read(script.Global(QbChecksum.HashLower("skater"))!.Value));
    }

    private static (int, int, int)? Colour(ThugSkaterAppearance skater, string slot) =>
        skater.Slot(QbChecksum.HashLower(slot)) is { } choice && choice.Value("use_default_hsv") is 0
            ? ((int)choice.Value("h")!, (int)choice.Value("s")!, (int)choice.Value("v")!)
            : null;
}
