// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.Nds;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Nds;

public sealed class NdsProvingGroundPaletteBankTests
{
    [Fact]
    public void AppliesSkinBeforeClothingWithFirstMatchAndOriginalAlpha()
    {
        ushort[] installedPalette = [0x8001, 0x0002, 0x1234, 0x8004];
        var remap = new NdsProvingGroundPaletteBank.Remap(
            [0x0001, 0x0001, 0x0002], [0x0003, 0x0005, 0x0004],
            [0x0003, 0x0004, 0x0004], [0x0007, 0x0008, 0x0009]);

        var palette = remap.Apply(installedPalette);

        Assert.Equal<ushort>([0x8007, 0x0008, 0x1234, 0x8008], palette);
        Assert.Equal<ushort>([0x8001, 0x0002, 0x1234, 0x8004], installedPalette);
    }
}
