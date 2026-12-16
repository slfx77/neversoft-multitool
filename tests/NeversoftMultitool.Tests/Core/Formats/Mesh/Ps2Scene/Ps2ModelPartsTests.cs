// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene;

public sealed class Ps2ModelPartsTests(TestPaths paths)
{
    private const uint Shadow = 0x92E19120;
    private const uint Body = 0x88C21962;

    [Fact]
    public void Read_PutsAPartIntoTheSpaceOfTheRootThatIsStoredLyingDown()
    {
        var parts = Ps2ModelParts.Read(Table((Shadow, 0, -1, LyingDown()), (Body, Shadow, 0, Matrix4x4.CreateTranslation(1, -40, 30))), 2);

        Assert.NotNull(parts);
        Assert.Equal(new Vector3(1, 30, 40), parts.FindByName(Body)!.Value.Translation);
        Assert.Equal(parts.FindByName(Body), parts.FindByBone(1));
        Assert.Null(parts.FindByBone(2));
        Assert.Null(parts.FindByName(0x12345678));
    }

    [Theory]
    [InlineData(0, 0, "no parts")]
    [InlineData(3, 0, "fewer rows than the count says")]
    [InlineData(2, 1, "a parent that comes later")]
    [InlineData(2, 2, "a parent with another name")]
    public void Read_TakesNothingElseForATable(int count, int fault, string reason)
    {
        var table = Table((Shadow, 0, -1, LyingDown()), (Body, fault == 2 ? Body : Shadow, fault == 1 ? 1 : 0, Matrix4x4.Identity));

        Assert.True(Ps2ModelParts.Read(table, count) is null, reason);
    }

    [Theory]
    [InlineData("Tony Hawk's Pro Skater 4 (2002-9-30, PS2 - Final)", "Veh_AlcTram", 1)]
    [InlineData("Tony Hawk's Underground (2003-10-2, PS2 - Final)", "Veh_PoliceCar_NY", 1)]
    [InlineData("Tony Hawk's Underground 2 (2004-8-22, PS2 - Final)", "veh_policecar_fl", 1)]
    public void BothFilesOfACarStandItOnItsWheels(string build, string car, float tolerance)
    {
        var geomPath = paths.FindSampleFile(build, car + ".geom.ps2");
        var mdlPath = paths.FindSampleFile(build, car + ".mdl.ps2");
        Assert.SkipWhen(geomPath is null || mdlPath is null, "The car is not here.");

        var geom = Bounds(Ps2GeomFile.Parse(File.ReadAllBytes(geomPath)).Leaves.SelectMany(static leaf => leaf.Vertices));
        var mdl = Bounds(Ps2SceneFile.Parse(File.ReadAllBytes(mdlPath)).MeshGroups.SelectMany(static group => group.Meshes)
            .SelectMany(static mesh => mesh.Vertices));

        Assert.True(Vector3.Distance(geom.Low, mdl.Low) < tolerance && Vector3.Distance(geom.High, mdl.High) < tolerance, $"{geom} {mdl}");
        Assert.InRange(geom.Low.Y, -4, 4);
        var size = geom.High - geom.Low;
        Assert.True(size.Z > size.X && size.Z > size.Y, $"The car is {size}.");
    }

    private static (Vector3 Low, Vector3 High) Bounds(IEnumerable<Ps2Vertex> vertices) =>
        vertices.Aggregate((Low: new Vector3(float.MaxValue), High: new Vector3(float.MinValue)),
            static (box, vertex) => (Vector3.Min(box.Low, vertex.Position), Vector3.Max(box.High, vertex.Position)));

    // Z points up in the modelling program and Y in the game.
    private static Matrix4x4 LyingDown() => new(1, 0, 0, 0, 0, 0, -1, 0, 0, 1, 0, 0, 0, 0, 0, 1);

    private static byte[] Table(params (uint Name, uint Parent, int ParentIndex, Matrix4x4 Place)[] rows)
    {
        const int rowSize = 80;
        var table = new byte[rows.Length * rowSize];
        for (var i = 0; i < rows.Length; i++)
        {
            var row = table.AsSpan(i * rowSize, rowSize);
            BinaryPrimitives.WriteUInt32LittleEndian(row, rows[i].Name);
            BinaryPrimitives.WriteUInt32LittleEndian(row[4..], rows[i].Parent);
            BinaryPrimitives.WriteInt16LittleEndian(row[8..], (short)rows[i].ParentIndex);
            row[10] = (byte)i;
            MemoryMarshal.Write(row[16..], rows[i].Place);
        }

        return table;
    }
}
