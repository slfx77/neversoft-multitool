// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>The names that the files of people and models have on each console.</summary>
public sealed class ThugConsoleTests
{
    [Fact]
    public void EachConsoleHasItsExtension() =>
        Assert.Equal(("models/a.skin.ps2", "models/a.skin.xbx", "models/askin.dat"),
            (ThugConsole.Ps2.NameOf("models/a.skin"), ThugConsole.Xbox.NameOf("models/a.skin"), ThugConsole.Thps4Windows.NameOf("models/a.skin")));

    /// <summary>The file names are on the disc of the Windows game.</summary>
    [Theory]
    [InlineData("Veh_CnvBigCoaster_Body.mdl", "Veh_CnvBigCoaster_Bodymdl.dat")]
    [InlineData("Veh_CnvBigCoaster_Body2.mdl", "Veh_CnvBigCoaster_Body2mdl.da")]
    [InlineData("Ped_BP_DribbleJukeToIdle.ska", "Ped_BP_DribbleJukeToIdleska.d")]
    [InlineData("KickFlipOneFootTail_Range.ska", "KickFlipOneFootTail_Range.ska")]
    [InlineData("Ped_Photo_PhotoIdleFromIdle.ska", "Ped_Photo_PhotoIdleFromIdle.sk")]
    [InlineData("Ped_PNT_CrouchStrokeFromCrouch.ska", "Ped_PNT_CrouchStrokeFromCrouch")]
    public void AWindowsNameThatIsTooLongIsCut(string file, string expected) =>
        Assert.All(["", "a.long/folder/of/the/windows/game/", @"a.long\folder\of\the\windows\game\"],
            folder => Assert.Equal(folder + expected, ThugConsole.Thps4Windows.NameOf(folder + file)));
}
