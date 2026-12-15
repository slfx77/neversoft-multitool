// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Saves;

namespace NeversoftMultitool.Tests.Core.Formats.Saves;

/// <summary>What the name and the contents of a save tell about it.</summary>
public sealed class NeversoftSaveNameTests
{
    [Theory]
    [InlineData("BASLUS-20731abcdefga", "SLUS-20731", "Tony Hawk's Underground", "Progress")]
    [InlineData("BASLUS-20965aaaaaaah", "SLUS-20965", "Tony Hawk's Underground 2", "Graphic")]
    [InlineData("BESLES-00001zzzzzzzf", "SLES-00001", null, "Trick")]
    [InlineData("BASLUS-21208abcdefgz", "SLUS-21208", "Tony Hawk's American Wasteland", null)]
    public void AName(string name, string serial, string? game, string? kind)
    {
        var read = NeversoftSaveName.TryRead(name);

        Assert.NotNull(read);
        Assert.Equal((serial, game, kind), (read.Serial, read.Game, read.Kind?.ToString()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("custom1.prk")]
    [InlineData("BASLUS-20731ABCDEFGA")]
    [InlineData("BASLUS-20731abcdefg")]
    [InlineData("BASLUS_20731abcdefga")]
    [InlineData("XASLUS-20731abcdefga")]
    public void AnotherName(string name) => Assert.Null(NeversoftSaveName.TryRead(name));

    /// <summary>A save of the whole game also holds a skater and a graphic, which are kinds of their own when they stand alone.</summary>
    [Theory]
    [InlineData("layer_infos = 1 customskater = 1 globalinfo = 1", "Progress")]
    [InlineData("custom = 1", "Skater")]
    [InlineData("park_editor_goals = 1 park_editor_map = 1", "Park")]
    [InlineData("other_params = 1 animation_info = 1", "Trick")]
    [InlineData("goals = 1", "Goals")]
    [InlineData("layer_infos = 1", "Graphic")]
    [InlineData("something = 1", null)]
    public void TheContents(string data, string? kind)
    {
        IReadOnlyList<QbStructBuffer.Component> fields = InventedGame.Fields(data);

        Assert.Equal(kind, NeversoftSaveKinds.Of(fields)?.ToString());
    }
}
