// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.XbxScene;

/// <summary>The table that says where the parts of a car are.</summary>
public sealed class XbxLinkTableTests(TestPaths paths)
{
    /// <summary>A wheel is stored around its own hub. The first two rows are the shadow with the lights, and the body.</summary>
    [Fact]
    public void ACarHasItsWheelsAtItsCorners()
    {
        var path = paths.FindSampleFile("Tony Hawk's American Wasteland (2006-3-1, PC - Final)", "veh_lada.mdl.wpc");
        Assert.SkipWhen(path is null, "The game is not available");

        var car = ThawSceneFile.Parse(File.ReadAllBytes(path));

        Assert.True(XbxLinkTable.PlacesAll(car.Links, car.Sectors));
        var wheels = car.Links[2..].Select(static link => link.Transform.Translation).ToArray();
        Assert.Equal([(true, false), (false, false), (true, true), (false, true)], wheels.Select(static hub => (hub.X > 0, hub.Y > -50)));
        Assert.All(wheels, static hub => Assert.InRange(hub.Z, 13, 14));
    }

    [Theory]
    [InlineData(-1, 0, 1, true)]
    [InlineData(1, 0, 1, false)] // A row whose parent comes after it.
    [InlineData(-1, 1, 1, false)] // Two rows for one part.
    [InlineData(-1, 0, 2, false)] // A part without a row.
    public void OnlyACompleteTablePlacesTheParts(short firstParent, sbyte firstPart, sbyte secondSector, bool expected)
    {
        XbxLink[] links =
        [
            new() { SectorChecksum = 10, ParentIndex = firstParent, BoneIndex = firstPart }, new() { SectorChecksum = 11, ParentIndex = 0, BoneIndex = 1 }
        ];
        XbxSector[] sectors = [new() { Checksum = 10, BoneIndex = 0, Meshes = [] }, new() { Checksum = 11, BoneIndex = secondSector, Meshes = [] }];

        Assert.Equal(expected, XbxLinkTable.PlacesAll(links, sectors));
    }
}
